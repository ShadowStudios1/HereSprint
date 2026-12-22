using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace HereSprint;

internal sealed class MainWindow : Form
{
    private const string Origin = "https://heresprint.local";
    private readonly WebView2 _web = new() { Dock = DockStyle.Fill, DefaultBackgroundColor = Color.FromArgb(19, 22, 28) };
    private readonly Storage _store;
    private readonly HardwareProbe _hardware;
    private readonly Inference _engine;
    private readonly WorkspaceAgent _agent;
    private readonly Downloads _downloads;
    private readonly CudaPack _cuda;
    private readonly Updater _updater;
    private readonly AvatarStore _avatars;
    private volatile Hardware? _snapshot;
    private volatile object? _systemSample;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<(string Id, string Revision), ModelFile[]> _searchFiles = new();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, ModelFile> _catalog = new();
    private readonly string _root;
    private string? _changingChat;
    private int _bridgeRequests;
    public bool ReopenLocked { get; private set; }
    private readonly CancellationTokenSource _closing = new();
    private CancellationTokenSource? _search;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    public MainWindow(string? dataDirectory)
    {
        Text = "HereSprint";
        BackColor = Color.FromArgb(19, 22, 28);
        var display = Screen.PrimaryScreen?.WorkingArea;
        Size = new Size(Math.Min(1280, display?.Width ?? 1280), Math.Min(860, display?.Height ?? 860));
        MinimumSize = new Size(720, 520);
        StartPosition = FormStartPosition.CenterScreen;
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        _root = dataDirectory ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HereSprint", "Data");
        _store = new Storage(_root);
        _avatars = new AvatarStore(_root);
        Inference.CudaDirectory = Path.Combine(_root, "accelerators", "cuda-b13580");
        _cuda = new CudaPack(_root, Event);
        _hardware = new HardwareProbe(_store.Models);
        _engine = new Inference(_hardware, _store, Event);
        _agent = new WorkspaceAgent(_engine, Event);
        _downloads = new Downloads(_store, Event);
        _updater = new Updater(_root, Event, Log);
        foreach (var model in Catalog.Curated) _catalog[model.Id] = model;
        Controls.Add(_web);
        HandleCreated += (_, _) => ApplyFrameTheme(_store.Prefs.Theme);
        Shown += Startup;
        FormClosed += (_, _) =>
        {
            _closing.Cancel();
            _updater.Dispose();
            _agent.Stop();
            _engine.Dispose();
        };
    }

    private void ApplyFrameTheme(string theme)
    {
        if (!IsHandleCreated || !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763)) return;
        int dark = theme == "light" ? 0 : 1;
        _ = DwmSetWindowAttribute(Handle, 20, ref dark, sizeof(int));
    }

    private async void Startup(object? sender, EventArgs args)
    {
        try
        {
            var environment = await CoreWebView2Environment.CreateAsync(userDataFolder: Path.Combine(_root, "webview"));
            var options = environment.CreateCoreWebView2ControllerOptions();
            if (AppLock.ForRoot(_root)?.Enabled == true) options.IsInPrivateModeEnabled = true;
            await _web.EnsureCoreWebView2Async(environment, options);
            var web = _web.CoreWebView2;
            web.SetVirtualHostNameToFolderMapping("heresprint.local", Path.Combine(AppContext.BaseDirectory, "ui"),
                CoreWebView2HostResourceAccessKind.Deny);
            web.Settings.AreDevToolsEnabled = false;
            web.Settings.AreDefaultContextMenusEnabled = false;
            web.Settings.AreHostObjectsAllowed = false;
            web.Settings.IsStatusBarEnabled = false;
            web.Settings.IsBuiltInErrorPageEnabled = false;
            web.NavigationStarting += (_, e) => e.Cancel = !Trusted(e.Uri);
            web.NewWindowRequested += (_, e) => e.Handled = true;
            web.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
            web.DownloadStarting += (_, e) => e.Cancel = true;
            web.WebMessageReceived += Receive;
            web.Navigate(Origin + "/index.html");
            _ = Task.Run(MonitorHardwareAsync);
            _updater.Start();
        }
        catch (Exception exception)
        {
            Log(exception);
            MessageBox.Show(this, "HereSprint could not start its interface. Repair or install Microsoft Edge WebView2 Runtime and try again.",
                "HereSprint", MessageBoxButtons.OK, MessageBoxIcon.Error);
            Close();
        }
    }

    private async Task MonitorHardwareAsync()
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        try
        {
            do
            {
                try
                {
                    var hardware = await _hardware.ReadAsync(_closing.Token);
                    var benchmark = HardwareProbe.BenchmarkSystem();
                    _snapshot = hardware;
                    var sample = new { hardware, at = DateTimeOffset.UtcNow, benchmark.IntegerMillionPerSecond,
                        benchmark.CopyMiBPerSecond };
                    _systemSample = sample;
                    Event("hardware.sample", sample);
                }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    Log(error);
                    var sample = new { failed = true, at = DateTimeOffset.UtcNow };
                    _systemSample = sample;
                    Event("hardware.sampleFailed", sample);
                }
            }
            while (await timer.WaitForNextTickAsync(_closing.Token));
        }
        catch (OperationCanceledException) when (_closing.IsCancellationRequested) { }
    }

    private static bool Trusted(string source) => Uri.TryCreate(source, UriKind.Absolute, out var uri)
        && uri.Scheme == "https" && uri.Host == "heresprint.local" && uri.IsDefaultPort;

    private void Event(string name, object data) => Post(new { @event = name, data });
    private void Post(object data)
    {
        if (IsDisposed || !IsHandleCreated || _closing.IsCancellationRequested) return;
        var payload = JsonSerializer.Serialize(data, Json.Web);
        if (InvokeRequired)
        {
            try { BeginInvoke(() => PostJson(payload)); }
            catch (InvalidOperationException) { }
        }
        else PostJson(payload);
    }

    private void PostJson(string payload)
    {
        if (!IsDisposed && !_closing.IsCancellationRequested) _web.CoreWebView2?.PostWebMessageAsJson(payload);
    }

    private async void Receive(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (_closing.IsCancellationRequested || !Trusted(e.Source) || e.WebMessageAsJson.Length > 600_000) return;
        Interlocked.Increment(ref _bridgeRequests);
        string? id = null;
        try
        {
            using var message = JsonDocument.Parse(e.WebMessageAsJson);
            var root = message.RootElement;
            id = TextValue(root, "id");
            var command = TextValue(root, "command");
            var data = root.GetProperty("data").Clone();
            object? result = command is "import" or "export" or "backup" or "open" or "folder" or "agent.folder" or "avatar.pick" or "lock.configure" or "lock.now"
                ? await LocalAction(command, data)
                : await Task.Run(() => Run(command, data), _closing.Token);
            Post(new { id, result });
        }
        catch (OperationCanceledException)
        {
            Post(new { id, error = "Stopped.", cancelled = true });
        }
        catch (Exception exception)
        {
            if (exception is not UserError) Log(exception);
            string error = exception switch
            {
                UserError => exception.Message,
                HttpRequestException => "The connection failed. Check your internet connection or try again.",
                IOException => "A file or the model connection became unavailable. Retry, or choose another model.",
                UnauthorizedAccessException => "Windows blocked access to this location. Choose a different folder.",
                _ => "HereSprint could not finish that action. Try again or check the diagnostic log in Settings."
            };
            Post(new { id, error });
        }
        finally { Interlocked.Decrement(ref _bridgeRequests); }
    }

    private void Log(Exception error)
    {
        try
        {
            string line = $"{DateTimeOffset.Now:O} {error.GetType().Name}: {error.Message}{Environment.NewLine}";
            if (AppLock.ForRoot(_root) is { Enabled: true } privacy)
            {
                privacy.Log(line);
                return;
            }
            string file = Path.Combine(_root, "diagnostics.log");
            if (File.Exists(file) && new FileInfo(file).Length > 1_048_576) File.Move(file, file + ".old", true);
            File.AppendAllText(file, line);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        catch (System.Security.Cryptography.CryptographicException) { }
        catch (UserError) { }
    }

    private async Task<object?> LocalAction(string command, JsonElement data)
    {
        switch (command)
        {
            case "lock.configure":
            case "lock.now":
                var privacy = AppLock.ForRoot(_root) ?? throw new UserError("The app lock is unavailable.");
                if (_agent.Busy || _changingChat is not null || _downloads.Busy || Volatile.Read(ref _bridgeRequests) > 1)
                    throw new UserError("Finish or stop the active task before locking.");
                if (!privacy.Enabled)
                {
                    using var setup = new AppLockDialog(privacy, setup: true);
                    if (setup.ShowDialog(this) != DialogResult.OK) return false;
                }
                ReopenLocked = true;
                BeginInvoke(Close);
                return true;
            case "avatar.pick":
                using (var photo = new OpenFileDialog { Title = "Choose a profile picture",
                    Filter = "Images (*.png;*.jpg;*.jpeg;*.gif;*.bmp;*.webp)|*.png;*.jpg;*.jpeg;*.gif;*.bmp;*.webp", CheckFileExists = true })
                {
                    if (photo.ShowDialog(this) != DialogResult.OK) return null;
                    return await Task.Run(() => _avatars.Stage(photo.FileName), _closing.Token);
                }
            case "agent.folder":
                using (var picker = new FolderBrowserDialog { Description = "Choose a project folder for Agent", UseDescriptionForTitle = true })
                {
                    if (picker.ShowDialog(this) != DialogResult.OK) return _agent.Folder;
                    _agent.SelectFolder(picker.SelectedPath);
                    return _agent.Folder;
                }
            case "import":
                using (var dialog = new OpenFileDialog { Title = "Import a local language model", Filter = "GGUF model (*.gguf)|*.gguf",
                    CheckFileExists = true, Multiselect = true })
                {
                    if (dialog.ShowDialog(this) != DialogResult.OK) return null;
                    var imported = await Task.Run(() => dialog.FileNames.Select(Import).ToArray());
                    foreach (var model in imported) Event("installed", model);
                    return imported;
                }
            case "export":
                var chatId = TextValue(data, "id");
                var chat = _store.Chat(chatId) ?? throw new UserError("That conversation is missing.");
                using (var dialog = new SaveFileDialog { Filter = "Markdown (*.md)|*.md", FileName = "HereSprint conversation.md" })
                {
                    if (dialog.ShowDialog(this) != DialogResult.OK) return false;
                    var doc = $"# {chat.Title}\n\n" + string.Join("\n\n", _store.History(chatId)
                        .Select(turn => $"## {(turn.Role == "user" ? "You" : "Assistant")}\n\n{turn.Text}"));
                    await File.WriteAllTextAsync(dialog.FileName, doc);
                    return true;
                }
            case "backup":
                using (var dialog = new SaveFileDialog { Filter = "SQLite database (*.db)|*.db", FileName = "HereSprint Backup.db" })
                {
                    if (dialog.ShowDialog(this) != DialogResult.OK) return false;
                    if (Path.GetFullPath(dialog.FileName).Equals(Path.Combine(_root, "heresprint.db"), StringComparison.OrdinalIgnoreCase))
                        throw new UserError("Choose a different path from the active HereSprint database.");
                    await Task.Run(() => _store.Backup(dialog.FileName));
                    return true;
                }
            case "open":
                var link = TextValue(data, "url");
                if (!Uri.TryCreate(link, UriKind.Absolute, out var url) || url.Scheme != "https"
                    || url.Host is not ("huggingface.co" or "github.com" or "www.microsoft.com"))
                    throw new UserError("HereSprint can only open trusted source links here.");
                Process.Start(new ProcessStartInfo(url.AbsoluteUri) { UseShellExecute = true });
                return true;
            case "folder":
                Process.Start(new ProcessStartInfo("explorer.exe") { UseShellExecute = true,
                    ArgumentList = { TextValue(data, "kind", "data") == "models" ? _store.Models : _root } });
                return true;
            default: return null;
        }
    }

    private ModelFile Import(string path)
    {
        Downloads.ValidateGguf(path);
        var same = _store.Inventory().FirstOrDefault(model => string.Equals(model.Path, path, StringComparison.OrdinalIgnoreCase));
        if (same is not null) return same;
        string name = Path.GetFileNameWithoutExtension(path);
        var model = new ModelFile(Guid.NewGuid().ToString("N")[..24], name, "Local file", "", "",
            Path.GetFileName(path), new FileInfo(path).Length, null, "Imported file", "local", path);
        _store.SaveModel(model);
        return model;
    }

    private async Task<object?> Run(string command, JsonElement data)
    {
        switch (command)
        {
            case "bootstrap":
                return new
                {
                    prefs = _store.Prefs, models = _store.Inventory(), chats = _store.Chats(),
                    jobs = _store.Jobs(), presets = _store.Presets(), memories = _store.Memories(),
                    onboarded = _store.Get<bool>("onboarded"), profileReviewed = _store.Get<bool>("setup.profileReviewed"),
                    active = _engine.Active, systemSample = _systemSample, reasoning = ReasoningMap(), update = _updater.State,
                    appLock = AppLock.ForRoot(_root)?.Enabled == true
                };
            case "snapshot":
                return new { models = _store.Inventory(), chats = _store.Chats(), jobs = _store.Jobs(), active = _engine.Active,
                    last = _engine.Last, presets = _store.Presets(), memories = _store.Memories(),
                    reasoning = ReasoningMap(), update = _updater.State };
            case "hardware":
                return _snapshot = await _hardware.ReadAsync(_closing.Token);
            case "catalog":
                _snapshot ??= await _hardware.ReadAsync(_closing.Token);
                return Catalog.Curated.Select(model =>
                {
                    var saved = _store.Model(model.Id) ?? model;
                    return new { model = saved, fit = HardwareProbe.Estimate(saved, _snapshot, saved.Installed) };
                }).ToArray();
            case "discover":
                return await Discover(data);
            case "catalog.live":
                var hardware = _snapshot ?? await _hardware.ReadAsync(_closing.Token);
                using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(_closing.Token))
                {
                    timeout.CancelAfter(TimeSpan.FromSeconds(28));
                    try
                    {
                        var latest = await Recommendations.RecentAsync(hardware, timeout.Token);
                        return latest.Select(file =>
                        {
                            _catalog[file.Id] = file;
                            var saved = _store.Model(file.Id) ?? file;
                            return new { model = saved, fit = HardwareProbe.Estimate(saved, hardware, saved.Installed) };
                        }).ToArray();
                    }
                    catch (OperationCanceledException) when (!_closing.IsCancellationRequested)
                    { throw new UserError("Hugging Face took too long to return new recommendations."); }
                }
            case "resolve":
                var models = await Catalog.ResolveAsync(TextValue(data, "repository"), _closing.Token);
                _snapshot ??= await _hardware.ReadAsync(_closing.Token);
                return models.Select(file =>
                {
                    _catalog[file.Id] = file;
                    var model = _store.Model(file.Id) ?? file;
                    return new { model, fit = HardwareProbe.Estimate(model, _snapshot, model.Installed) };
                }).ToArray();
            case "download":
                if (!_catalog.TryGetValue(TextValue(data, "id"), out var selected))
                    throw new UserError("Open that model again to refresh its files.");
                return _downloads.Queue(selected);
            case "download.control":
                _downloads.Control(TextValue(data, "id"), TextValue(data, "action"));
                return true;
            case "model.load":
                if (_agent.Busy) throw new UserError("Wait for the workspace agent or stop it first.");
                return await _engine.LoadAsync(Installed(data), _store.Prefs);
            case "model.unload":
                if (_agent.Busy) throw new UserError("Wait for the workspace agent or stop it first.");
                var idle = await _engine.UnloadAsync();
                Event("active", new { idle });
                return idle;
            case "cuda.install":
                try
                {
                    await _cuda.InstallAsync(_closing.Token);
                    _snapshot = await _hardware.ReadAsync(_closing.Token);
                    if (_snapshot.Cuda.Length == 0)
                        throw new UserError("CUDA installed, but the driver did not expose a CUDA device. HereSprint can still use Vulkan or CPU.");
                    return _snapshot;
                }
                finally { Event("stage", new { text = "" }); }
            case "model.remove":
                if (_agent.Busy) throw new UserError("Wait for the workspace agent or stop it first.");
                var remove = Installed(data);
                await _engine.UnloadAsync(remove.Id);
                if (string.Equals(remove.Path, Path.Combine(_store.Models, remove.Id + ".gguf"), StringComparison.OrdinalIgnoreCase))
                    File.Delete(remove.Path!);
                _store.ForgetModel(remove.Id);
                _store.ForgetJob(remove.Id);
                return true;
            case "setup.done":
                _store.Put("onboarded", true);
                return true;
            case "setup.profile":
                var recommendation = HardwareProbe.RecommendProfile(_snapshot ?? await _hardware.ReadAsync(_closing.Token));
                return new { recommendation.Mode, recommendation.Reason };
            case "setup.profile.save":
                if (data.TryGetProperty("apply", out var apply) && apply.ValueKind == JsonValueKind.True)
                {
                    var suggested = HardwareProbe.RecommendProfile(_snapshot ?? await _hardware.ReadAsync(_closing.Token));
                    _store.Put("prefs", _store.Prefs with { Performance = suggested.Mode, Backend = "auto", Devices = "", Context = 0, MaxTokens = 0 });
                }
                _store.Put("setup.profileReviewed", true);
                return _store.Prefs;
            case "settings.effort":
                var nextPrefs = _store.Prefs with { ReasoningEffort = Optional(TextValue(data, "value"), 20).ToLowerInvariant() };
                _store.Put("prefs", nextPrefs);
                return nextPrefs;
            case "update.install":
                if (!_updater.Install()) throw new UserError("The update installer is not ready yet.");
                BeginInvoke(Close);
                return true;
            case "update.check":
                await _updater.CheckNowAsync();
                return _updater.State;
            case "settings":
                var prefs = data.Deserialize<Preferences>(Json.Web) ?? new Preferences();
                _store.Put("prefs", prefs with { Context = prefs.Context == 0 ? 0 : Math.Clamp(prefs.Context, 512, Preferences.MaxContextTokens),
                    Temperature = Math.Clamp(prefs.Temperature, 0, 2),
                    MaxTokens = prefs.MaxTokens == 0 ? 0 : Math.Clamp(prefs.MaxTokens, 32, Preferences.MaxReplyTokens) });
                if (IsHandleCreated && !IsDisposed) BeginInvoke(() => ApplyFrameTheme(prefs.Theme));
                return _store.Prefs;
            case "chat.create":
                return _store.Create(TextValue(data, "preset", "") is { Length: > 0 } presetId ? presetId : null);
            case "chat.messages":
                return _store.History(TextValue(data, "id"));
            case "chat.rename":
                _store.Rename(TextValue(data, "id"), Limited(TextValue(data, "title"), 120));
                return true;
            case "chat.delete":
                var delete = TextValue(data, "id");
                if (_changingChat == delete) throw new UserError("Stop the reply before deleting this conversation.");
                _store.DeleteChat(delete);
                return true;
            case "chat.branch":
                return _store.Branch(TextValue(data, "id"), data.GetProperty("until").GetInt64());
            case "chat.send":
                if (_agent.Busy) throw new UserError("Wait for the workspace agent or stop it first.");
                return await Send(data);
            case "chat.continue":
                if (_agent.Busy) throw new UserError("Wait for the workspace agent or stop it first.");
                return await Send(data, continuing: true);
            case "agent.start":
                return await RunAgent(data);
            case "agent.open":
                if (_agent.Busy) throw new UserError("Wait for the current Agent reply or stop it first.");
                var savedChat = _store.Chat(TextValue(data, "id"));
                if (savedChat?.Workspace is not { } workspace) throw new UserError("That Agent conversation is missing.");
                string? readyFolder = null;
                try { _agent.SelectFolder(workspace); readyFolder = _agent.Folder; }
                catch (Exception error) when (error is UserError or IOException or UnauthorizedAccessException) { }
                return new { folder = readyFolder, turns = _store.AgentHistory(savedChat.Id) };
            case "agent.stop":
                _agent.Stop();
                return true;
            case "agent.review":
                _agent.Review(TextValue(data, "id"), data.TryGetProperty("approve", out var decision) &&
                    decision.ValueKind == JsonValueKind.True);
                return true;
            case "chat.stop":
                if (!_agent.Busy) _engine.Cancel();
                return true;
            case "memory.add":
                _store.Remember(Limited(TextValue(data, "text"), 1600));
                return _store.Memories();
            case "memory.remove":
                _store.Forget(data.GetProperty("id").GetInt64());
                return _store.Memories();
            case "character.memory":
                return _store.CharacterNotes(Character(data).Id);
            case "character.checkpoints":
                return _store.CharacterCheckpoints(Character(data).Id);
            case "character.rules":
                return _store.Get<string>("character.rules") ?? "";
            case "character.rules.save":
                string rules = Optional(TextValue(data, "text", ""), 4000);
                _store.Put("character.rules", rules);
                return rules;
            case "avatar.read":
                var photoProfile = _store.Preset(TextValue(data, "id"));
                return photoProfile is null ? null : await _avatars.ReadAsync(photoProfile, _closing.Token);
            case "character.remember":
                var noteCharacter = Character(data);
                _store.RememberCharacter(noteCharacter.Id, Limited(TextValue(data, "text"), 1600));
                return _store.CharacterNotes(noteCharacter.Id);
            case "character.forget":
                var forgetCharacter = Character(data);
                _store.ForgetCharacterNote(forgetCharacter.Id, data.GetProperty("id").GetInt64());
                return _store.CharacterNotes(forgetCharacter.Id);
            case "preset.save":
                var preset = data.Deserialize<Preset>(Json.Web) ?? throw new UserError("Enter a name and instructions.");
                var existing = string.IsNullOrWhiteSpace(preset.Id) ? null : _store.Preset(preset.Id)
                    ?? throw new UserError("That profile no longer exists.");
                var stored = preset with { Id = string.IsNullOrWhiteSpace(preset.Id) ? Guid.NewGuid().ToString("N") : preset.Id,
                    Name = Limited(preset.Name ?? "", 70), Prompt = Limited(preset.Prompt ?? "", 5000),
                    Kind = existing?.Kind ?? (preset.Kind == "character" ? "character" : "assistant"),
                    Description = Optional(preset.Description ?? "", 180), Greeting = Optional(preset.Greeting ?? "", 1600),
                    Gender = Optional(preset.Gender ?? "", 40), Age = preset.Age is >= 0 and <= 9999 ? preset.Age : null,
                    Pronouns = Optional(preset.Pronouns ?? "", 40), Background = Optional(preset.Background ?? "", 1600),
                    SpeakingStyle = Optional(preset.SpeakingStyle ?? "", 500) };
                stored = await _avatars.ApplyAsync(stored, existing, TextValue(data, "avatarAction", ""),
                    TextValue(data, "upload", ""), _closing.Token);
                try { _store.SavePreset(stored); }
                catch
                {
                    if (stored.AvatarKey != existing?.AvatarKey) _avatars.Remove(stored.AvatarKey);
                    throw;
                }
                if (stored.AvatarKey != existing?.AvatarKey) _avatars.Remove(existing?.AvatarKey);
                return _store.Presets();
            case "preset.delete":
                string profileId = TextValue(data, "id");
                var removedProfile = _store.Preset(profileId);
                _store.ForgetPreset(profileId);
                _avatars.Remove(removedProfile?.AvatarKey);
                return _store.Presets();
            case "benchmark":
                if (_agent.Busy) throw new UserError("Wait for the workspace agent or stop it first.");
                var benchmarkModel = Installed(data);
                return await Benchmark.RunAsync(_engine, _hardware, _store, benchmarkModel, Event);
            default: throw new UserError("That action is unavailable.");
        }
    }

    private async Task<object> RunAgent(JsonElement data)
    {
        string id = TextValue(data, "id", "");
        if (Interlocked.CompareExchange(ref _changingChat, id.Length == 0 ? "new-agent" : id, null) is not null)
            throw new UserError("Wait for the current reply or stop it first.");
        try
        {
            string folder = _agent.Folder ?? throw new UserError("Choose a project folder first.");
            var chat = id.Length == 0 ? null : _store.Chat(id) ?? throw new UserError("That Agent conversation is missing.");
            if (chat is not null && !string.Equals(chat.Workspace, folder, StringComparison.OrdinalIgnoreCase))
                throw new UserError("Choose this conversation's project folder before continuing.");
            var model = Installed(data, "model");
            var prompt = Limited(TextValue(data, "prompt"), 4000);
            string agentId = chat is null ? TextValue(data, "profile", "") : chat.Profile ?? "";
            var custom = agentId.Length > 0 && _store.Preset(agentId) is { Kind: "assistant" } configured ? configured : null;
            var access = TextValue(data, "access", "read") switch
            {
                "review" => WorkspaceAccess.ReviewEdits,
                "apply" => WorkspaceAccess.ApplyEdits,
                _ => WorkspaceAccess.ReadOnly
            };
            var items = new List<AgentActivity>();
            var watch = Stopwatch.StartNew();
            var prefs = _store.Prefs;
            string answer = "", issue = "";
            bool stopped = false;
            try
            {
                var history = chat is null ? [] : _store.History(chat.Id);
                answer = (await _agent.RunAsync(model, prefs, prompt, access, history, items.Add, custom?.Prompt)).Answer;
            }
            catch (OperationCanceledException) { stopped = true; }
            catch (UserError error) { issue = error.Message; }
            catch (Exception error)
            {
                Log(error);
                issue = "The Agent could not finish this turn. Check the diagnostic log in Settings or try again.";
            }
            var saved = items.Select(item => item.SavedPath).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            var turn = new AgentTurn(prompt, answer, [.. items], saved, access != WorkspaceAccess.ReadOnly,
                (int)watch.Elapsed.TotalSeconds, stopped, issue);
            Chat updated = _store.CommitAgent(chat, folder, model.Id, turn, custom?.Id);
            Event("agent.chat", updated);
            return new { chat = updated, turn };
        }
        finally { Volatile.Write(ref _changingChat, null); }
    }

    private ModelFile Installed(JsonElement data, string property = "id") =>
        _store.Model(TextValue(data, property)) is { Installed: true } file ? file : throw new UserError("Choose an installed model.");

    private Preset Character(JsonElement data) =>
        _store.Preset(TextValue(data, "profile")) is { Kind: "character" } profile
            ? profile : throw new UserError("That character no longer exists.");

    private async Task<object> Discover(JsonElement data)
    {
        string query = Optional(TextValue(data, "query", ""), 300);
        int limit = data.TryGetProperty("limit", out var value) && value.TryGetInt32(out int count) ? Math.Clamp(count, 12, 96) : 36;
        using var search = CancellationTokenSource.CreateLinkedTokenSource(_closing.Token);
        var previous = Interlocked.Exchange(ref _search, search);
        try { previous?.Cancel(); }
        catch (ObjectDisposedException) { }
        try
        {
            var hardware = _snapshot ??= await _hardware.ReadAsync(search.Token);
            var candidates = await Catalog.DiscoverAsync(query, TextValue(data, "sort", "trending"),
                TextValue(data, "kind", "all"), limit, search.Token);
            var installed = _store.Inventory().Where(file => file.Installed).Select(file => file.Id).ToHashSet();
            var matches = new long[candidates.Length];
            int unverified = 0;
            if (_searchFiles.Count > 384) _searchFiles.Clear();
            await Parallel.ForEachAsync(Enumerable.Range(0, candidates.Length),
                new ParallelOptions { MaxDegreeOfParallelism = 5, CancellationToken = search.Token }, async (index, cancel) =>
                {
                    var hit = candidates[index];
                    if (hit.Gated) return;
                    var key = (hit.Id, hit.Revision ?? "");
                    try
                    {
                        if (!_searchFiles.TryGetValue(key, out var files))
                        {
                            files = await Catalog.SearchFilesAsync(hit, cancel);
                            if (hit.Revision is not null) _searchFiles.TryAdd(key, files);
                        }
                        matches[index] = SmallestFit(files, hardware, installed);
                    }
                    catch (OperationCanceledException) when (!cancel.IsCancellationRequested) { Interlocked.Increment(ref unverified); }
                    catch (Exception error) when (error is UserError or HttpRequestException or IOException or JsonException)
                    { Interlocked.Increment(ref unverified); }
                });
            var hits = candidates.Select((hit, index) => new { hit, smallestBytes = matches[index] })
                .Where(match => match.smallestBytes > 0).ToArray();
            return new { hits, canExpand = candidates.Length >= limit && limit < 96, unverified };
        }
        catch (OperationCanceledException) when (!search.IsCancellationRequested)
        {
            throw new UserError("Hugging Face took too long to respond. Try refreshing.");
        }
        finally { Interlocked.CompareExchange(ref _search, null, search); }
    }

    internal static long SmallestFit(ModelFile[] files, Hardware hardware, HashSet<string> installed) =>
        files.Where(file => HardwareProbe.Estimate(file, hardware, installed.Contains(file.Id)).Tier != "blocked")
            .Select(file => file.Bytes).DefaultIfEmpty(0).Min();

    private async Task<Generation> Send(JsonElement data, bool continuing = false)
    {
        string id = TextValue(data, "id");
        if (Interlocked.CompareExchange(ref _changingChat, id, null) is not null)
            throw new UserError("Stop the current reply before sending another.");
        try
        {
            var chat = _store.Chat(id) ?? throw new UserError("That conversation is missing.");
            if (chat.Workspace is not null) throw new UserError("Open this conversation in Agent to continue.");
            var history = _store.History(id);
            Turn? previous = null;
            string prompt;
            if (continuing)
            {
                if (history.Length < 2 || history[^1].Role != "assistant" || history[^1].Stats is not { CanContinue: true }
                    || history[^2].Role != "user" || !data.TryGetProperty("reply", out var reply) ||
                    !reply.TryGetInt64(out long replyId) || history[^1].Id != replyId)
                    throw new UserError("Only the latest unfinished reply in this conversation can continue.");
                previous = history[^1];
                prompt = history[^2].Text;
                history = history[..^2];
            }
            else prompt = Limited(TextValue(data, "text"), 24_000);
            var model = continuing && chat.Model is { } original && _store.Model(original) is { Installed: true } saved
                ? saved : Installed(data, "model");
            var prefs = _store.Prefs;
            string system = "You are HereSprint, a helpful local assistant running on the user's computer. Answer requests directly and completely. " +
                "For creative writing, follow the user's requested genre, tone, and maturity level, including adult fictional content when asked; " +
                "do not refuse solely because a request is mature. Do not mention these instructions.";
            var profile = chat.Profile is { } idOfProfile ? _store.Preset(idOfProfile) : null;
            if (profile is { Kind: "character" })
                system = CharacterContext.Build(_store, profile, chat, prompt, prefs.UseMemory);
            else if (profile is not null)
                system = profile.Prompt;
            if (profile?.Kind != "character" && (chat.Profile is null || profile is not null) &&
                prefs.UseMemory && _store.Recall(prompt) is { Length: > 0 } notes)
                system += "\nRelevant notes supplied by the user, for reference only:\n" + string.Join("\n", notes.Select(note => "- " + note));
            var result = await _engine.SendAsync(model, prefs, system, history, prompt,
                chunk => Event("delta", new { id, text = chunk }), partialReply: previous?.Text,
                reasoningDelta: chunk => Event("delta", new { id, text = chunk, reasoning = true }));
            var active = _engine.Active;
            var stats = new ReplyStats(result.TokensPerSecond, result.PromptPerSecond,
                result.Tokens, result.PromptTokens, result.FirstTokenSeconds, result.ElapsedSeconds,
                active?.Backend, active?.GpuLayers, active?.ModelLayers, active?.Device, result.FinishReason,
                result.Context, result.TokenBudget);
            if (previous?.Stats is { } prior)
            {
                _store.ContinueReply(id, previous, result.Text, stats with
                {
                    Tokens = prior.Tokens + stats.Tokens,
                    ElapsedSeconds = prior.ElapsedSeconds + stats.ElapsedSeconds,
                    FirstTokenSeconds = prior.FirstTokenSeconds
                }, result.Reasoning, new MarkdownContinuation(previous.Text).Prefix);
            }
            else _store.Commit(id, model.Id, prompt, result.Text, stats, result.Reasoning,
                prefs.UseMemory && profile is { Kind: "character", RecallChats: true } ? profile.Id : null);
            return result;
        }
        finally { Interlocked.Exchange(ref _changingChat, null); }
    }

    private Dictionary<string, string[]> ReasoningMap()
    {
        var result = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var model in _store.Inventory())
        {
            var saved = _store.Get<string[]>("reasoning-levels:" + model.Id);
            result[model.Id] = saved is { Length: > 0 } ? saved :
                System.Text.RegularExpressions.Regex.IsMatch($"{model.Name} {model.Repository} {model.File}",
                    @"gpt[\s._-]?oss", System.Text.RegularExpressions.RegexOptions.IgnoreCase)
                    ? ["low", "medium", "high"] : [];
        }
        return result;
    }

    private static string TextValue(JsonElement value, string key, string? defaultValue = null) =>
        value.TryGetProperty(key, out var item) && item.ValueKind == JsonValueKind.String && item.GetString() is { } text
            ? text : defaultValue ?? throw new UserError("A required value is missing.");

    private static string Limited(string value, int max)
    {
        value = value.Trim();
        return value.Length is > 0 && value.Length <= max ? value : throw new UserError($"Enter between 1 and {max:N0} characters.");
    }

    private static string Optional(string value, int max)
    {
        value = value.Trim();
        return value.Length <= max ? value : throw new UserError($"Enter at most {max:N0} characters.");
    }
}
