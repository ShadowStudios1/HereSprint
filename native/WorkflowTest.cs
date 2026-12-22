using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace HereSprint;

internal static class WorkflowTest
{
    public static async Task RunAsync(string report, string? localModel = null)
    {
        var dir = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(report))!, "checks-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            byte[] input = Enumerable.Range(0, 8192).Select(i => (byte)(i * 31 % 251)).ToArray();
            var part = Path.Combine(dir, "model.part");
            await File.WriteAllBytesAsync(SegmentedTransfer.Piece(part, 0), input[..123]);
            using var handler = new RangeFixture(input);
            using var client = new HttpClient(handler);
            await SegmentedTransfer.DownloadAsync(client, "https://example.invalid/model", part, input.Length, (_, _) => { }, default);
            if (!(await File.ReadAllBytesAsync(part)).SequenceEqual(input) || handler.Peak != 8 || !handler.Resumed)
                throw new InvalidOperationException("Parallel range assembly or resume failed.");
            using var noRanges = new HttpClient(new RangeFixture(input, supportsRanges: false));
            bool fallback = false;
            try { await SegmentedTransfer.DownloadAsync(noRanges, "https://example.invalid/model", part + "2", input.Length, (_, _) => { }, default); }
            catch (SegmentUnavailable) { fallback = true; }
            if (!fallback) throw new InvalidOperationException("A provider ignoring ranges did not trigger fallback.");

            if (WorkspaceAgent.Resolve(dir, "sample.cs", false) != Path.Combine(dir, "sample.cs"))
                throw new InvalidOperationException("Normal project path failed.");
            foreach (string rejected in new[] { "../outside.cs", "C:/other.cs", "file.cs:stream", ".git/config", ".env", "CON.txt", "secrets.json" })
            {
                try { WorkspaceAgent.Resolve(dir, rejected, false); }
                catch (UserError) { continue; }
                throw new InvalidOperationException("Unsafe path was accepted.");
            }
            await CheckToolsAsync(dir);
            await CheckAutomaticEditsAsync(dir);
            CheckAgentHistory(dir);
            CheckContinuationStorage(dir);
            CheckReplyChannels();
            CheckMarkdownContinuation();
            CheckUninstall(dir);
            string thought = "Next I need to list the same examples with the same wording again. ";
            if (!Inference.RepeatingReasoning(thought + thought) || Inference.RepeatingReasoning(thought))
                throw new InvalidOperationException("The reasoning repetition check did not differentiate a loop from one pass.");
            if (Inference.PreferredReasoningEffort(["low", "medium", "high"], "high", false) != "high" ||
                Inference.PreferredReasoningEffort(["low", "medium", "high"], "medium", false) != "medium" ||
                Inference.PreferredReasoningEffort(["low", "medium", "high"], "invalid", false) != "medium" ||
                Inference.PreferredReasoningEffort(["low", "medium", "high"], "high", true) != "low" ||
                Inference.PreferredReasoningEffort([], "medium", false) is not null ||
                Inference.PreferredReasoningEffort([], "medium", true) != "none")
                throw new InvalidOperationException("The reasoning effort selection did not respect the template capabilities.");
            var previous = new Updater.ParsedVersion(new Version(0, 1, 2, 0), "");
            if (!Updater.TryParseVersion("v1.0.2b", out var tagged) || tagged.ToDisplayString() != "1.0.2b" ||
                !Updater.NeedsUpdate("v1.0.2b", previous, out var next) || next.ToDisplayString() != "1.0.2b" ||
                Updater.NeedsUpdate("v1.0.2b", tagged, out _) ||
                !Updater.NeedsUpdate("v1.0.5", tagged, out _) ||
                Updater.NeedsUpdate("v1.0.2", tagged, out _) ||
                Updater.CurrentVersion().ToDisplayString() != "1.1.0" ||
                Updater.ChecksumFor("abc  HereSprint-1.0.2b-windows-x64-setup.exe\n",
                    "HereSprint-1.0.2b-windows-x64-setup.exe") is not null)
                throw new InvalidOperationException("The updater version or checksum parsing failed.");
            string hash = new('a', 64);
            if (Updater.ChecksumFor($"{hash}  HereSprint-1.0.2b-windows-x64-setup.exe\r\n",
                    "HEREsprint-1.0.2b-windows-x64-setup.exe") != hash)
                throw new InvalidOperationException("The updater checksum lookup failed.");
            if (new Preferences().ReasoningEffort != "medium")
                throw new InvalidOperationException("The default reasoning effort is missing.");
            if (!(Inference.ReasoningBudget("high") > Inference.ReasoningBudget("medium") &&
                Inference.ReasoningBudget("medium") > Inference.ReasoningBudget("low")) || Inference.ReasoningBudget("none") != 0)
                throw new InvalidOperationException("Reasoning effort still uses a fixed generation budget.");
            if (Inference.ReasoningBudget("medium", "Compare two designs and explain the trade-offs.") <= Inference.ReasoningBudget("medium", "Hello"))
                throw new InvalidOperationException("The reasoning budget did not adapt to a more involved prompt.");
            await CheckProfileFeaturesAsync(dir);
            CheckAppLock(dir);
            await CheckUpdaterAsync(dir, new Updater.ParsedVersion(new Version(1, 0, 3, 0), ""));
            var (integer, memory) = HardwareProbe.BenchmarkSystem();
            if (!double.IsFinite(integer) || !double.IsFinite(memory) || integer <= 0 || memory <= 0)
                throw new InvalidOperationException("The automatic hardware benchmark produced an invalid sample.");
            var tiny = Catalog.Curated.MinBy(file => file.Bytes)!;
            var large = tiny with { Id = "large", Bytes = 25 * HardwareProbe.GiB };
            var hardware = new Hardware("Test", 4, 2, 8 * HardwareProbe.GiB, 6 * HardwareProbe.GiB, 50 * HardwareProbe.GiB, [], [], []);
            var powerful = hardware with { Total = 64 * HardwareProbe.GiB, Free = 40 * HardwareProbe.GiB };
            var accelerated = powerful with { Logical = 16, Threads = 8,
                Cuda = [new Device("CUDA0", "GeForce", 12 * HardwareProbe.GiB, 10 * HardwareProbe.GiB)] };
            var eco = HardwareProbe.Plans(accelerated, tiny, new Preferences(Performance: "eco", Backend: "cuda"))[0];
            var fast = HardwareProbe.Plans(accelerated, tiny, new Preferences(Performance: "performance", Backend: "cuda", PromptLookup: true))[0];
            if (eco.Threads >= fast.Threads || eco.Batch >= fast.Batch || eco.ReserveMiB <= fast.ReserveMiB ||
                eco.Speculative || !fast.Speculative || HardwareProbe.RecommendProfile(accelerated).Mode != "performance" ||
                HardwareProbe.Plans(hardware, tiny, new Preferences(Backend: "cuda")).Length != 0)
                throw new InvalidOperationException("The profiles, acceleration, or explicit backend did not change the runtime plan.");
            if (HardwareProbe.Plans(powerful, tiny, new Preferences()).Max(plan => plan.Context) <=
                HardwareProbe.Plans(hardware, tiny, new Preferences()).Max(plan => plan.Context) ||
                HardwareProbe.Plans(hardware, tiny, new Preferences(Context: 8192)).Any(plan => plan.Context != 8192))
                throw new InvalidOperationException("Automatic and fixed contexts did not follow the hardware and settings.");
            if (MainWindow.SmallestFit([large], hardware, []) != 0 ||
                MainWindow.SmallestFit([large, tiny], hardware, []) != tiny.Bytes ||
                MainWindow.SmallestFit([tiny], hardware with { DiskFree = 0 }, [tiny.Id]) != tiny.Bytes)
                throw new InvalidOperationException("Compatibility search did not use the eligible GGUF variants.");
            var reportData = new { concurrentRequests = handler.Peak, resumedOffset = 123, assembledBytes = input.Length,
                fallback, restrictedPaths = true, approvedWrite = true, declinedWrite = true, automaticEdits = true,
                readOnly = true, readAndList = true, agentHistory = true, continuation = true, reasoning = true,
                automaticMemory = true, encryptedAvatar = true, webp = true, appLock = true, verifiedUpdate = true,
                reasoningWatchdog = true, profiles = true, uninstallChoices = true,
                malformedToolRetry = true, compatibilityFilter = true, hardwareBenchmark = true, integer, memory,
                realModel = localModel is not null };
            if (localModel is not null)
            {
                await CheckLiveCatalogAsync();
                await CheckRealAgentAsync(dir, localModel);
            }
            await File.WriteAllTextAsync(report, JsonSerializer.Serialize(reportData));
        }
        catch (Exception error)
        {
            await File.WriteAllTextAsync(report, error.ToString());
            Environment.ExitCode = 1;
        }
    }

    private static async Task CheckProfileFeaturesAsync(string fixture)
    {
        var store = new Storage(Path.Combine(fixture, "profiles"));
        var character = new Preset("first", "Quinn", "Outdoor guide.", "character", Gender: "Nonbinary", Age: 29,
            Pronouns: "they/them", SpeakingStyle: "Use short sentences.");
        var separate = new Preset("second", "Morgan", "Language teacher.", "character");
        store.SavePreset(character);
        store.SavePreset(separate);
        store.Put("character.rules", "All characters pause before offering advice.");
        var chat = store.Create(character.Id);
        store.Commit(chat.Id, "local", "My favorite trail is Juniper Ridge.", "I will remember that trail.", rememberCharacter: character.Id);
        store.Commit(chat.Id, "local", "I live in Pine Valley.", "That is near the park.", rememberCharacter: character.Id);
        if (store.CharacterCheckpoints(character.Id).Length != 0) throw new InvalidOperationException("Checkpoint saved too early.");
        store.Commit(chat.Id, "local", "I prefer short hikes.", "We can plan a short hike.", rememberCharacter: character.Id);
        var reopened = new Storage(store.Root);
        var checkpoint = reopened.CharacterCheckpoints(character.Id).Single();
        var later = reopened.Create(character.Id);
        string instructions = CharacterContext.Build(reopened, character, later, "Any ideas for tomorrow?", true);
        if (checkpoint.Excerpts.Length != 6 || checkpoint.Facts.Length != 3 ||
            !instructions.Contains("Juniper Ridge") || !instructions.Contains("Age: 29") ||
            !instructions.Contains("Pronouns: they/them") || !instructions.Contains("All characters pause") ||
            !CharacterContext.Build(reopened, separate, reopened.Create(separate.Id), "Hello", false).Contains("All characters pause") ||
            reopened.CharacterCheckpoints(separate.Id).Length != 0)
            throw new InvalidOperationException("Character facts or history did not persist with the correct scope.");
        var file = Path.Combine(fixture, "avatar-source.webp");
        using (var bitmap = new SkiaSharp.SKBitmap(32, 32))
        using (var imageFixture = SkiaSharp.SKImage.FromBitmap(bitmap))
        using (var webp = imageFixture.Encode(SkiaSharp.SKEncodedImageFormat.Webp, 80))
        using (var stream = File.Create(file)) webp.SaveTo(stream);
        var avatars = new AvatarStore(store.Root);
        var staged = avatars.Stage(file);
        string upload = JsonSerializer.SerializeToElement(staged, Json.Web).GetProperty("key").GetString()!;
        var saved = await avatars.ApplyAsync(character, null, "upload", upload, default);
        reopened.SavePreset(saved);
        File.Delete(file);
        var image = await new AvatarStore(store.Root).ReadAsync(reopened.Preset(character.Id)!, default);
        var encrypted = File.ReadAllBytes(Path.Combine(store.Root, "avatars", saved.AvatarKey + ".image"));
        if (image is null || !image.StartsWith("data:image/png;base64,") || encrypted.AsSpan().StartsWith(new byte[] { 137, 80, 78, 71 }) ||
            AvatarStore.IsPublic(IPAddress.Parse("127.0.0.1")) || AvatarStore.IsPublic(IPAddress.Parse("192.168.0.1")))
            throw new InvalidOperationException("Encrypted avatar fallback or link validation failed.");
    }

    private static void CheckAppLock(string fixture)
    {
        string root = Path.Combine(fixture, "private-profile");
        var db = new Storage(root);
        const string marker = "a personal phrase to protect";
        var chat = db.Create();
        db.Commit(chat.Id, "model", marker, "A private reply");
        string file = Path.Combine(root, "heresprint.db");
        Directory.CreateDirectory(Path.Combine(root, "avatars"));
        string photo = Path.Combine(root, "avatars", Guid.NewGuid().ToString("N") + ".image");
        byte[] oldPhoto = System.Security.Cryptography.ProtectedData.Protect([1, 2, 3], null,
            System.Security.Cryptography.DataProtectionScope.CurrentUser);
        File.WriteAllBytes(photo, oldPhoto);
        File.WriteAllText(Path.Combine(root, "diagnostics.log"), marker);
        const string pass = "a private test password";
        using var lockState = new AppLock(root);
        AppLock.Current = lockState;
        try
        {
            lockState.Enroll(pass, false);
            lockState.EnsureProtected();
            lockState.ClearKey();
            if (File.ReadAllBytes(file).AsSpan().StartsWith("SQLite format 3"u8) ||
                File.ReadAllBytes(photo).SequenceEqual(oldPhoto) || File.ReadAllText(Path.Combine(root, "diagnostics.log")).Contains(marker) ||
                lockState.OpenPassword("incorrect password") || !lockState.OpenPassword(pass))
                throw new InvalidOperationException("App lock did not enforce password or protected storage.");
            var reopened = new Storage(root);
            if (reopened.History(chat.Id).First().Text != marker ||
                !lockState.Unprotect(File.ReadAllBytes(photo), "avatar/" + Path.GetFileName(photo)).SequenceEqual(oldPhoto))
                throw new InvalidOperationException("Existing chats or photos did not survive lock migration.");
            reopened.Commit(chat.Id, "model", "Follow up", "Encrypted follow up");
            string backup = Path.Combine(fixture, "protected-backup.db");
            reopened.Backup(backup);
            if (File.ReadAllBytes(backup).AsSpan().StartsWith("SQLite format 3"u8))
                throw new InvalidOperationException("A protected backup was written unencrypted.");
        }
        finally { AppLock.Current = null; }
    }

    private static async Task CheckUpdaterAsync(string dir, Updater.ParsedVersion previous)
    {
        using var good = new Updater(Path.Combine(dir, "update-good"), (_, _) => { }, _ => { }, new UpdateFixture(false), previous);
        await good.CheckNowAsync();
        using var altered = new Updater(Path.Combine(dir, "update-bad"), (_, _) => { }, _ => { }, new UpdateFixture(true), previous);
        await altered.CheckNowAsync();
        if (good.State is not { Status: "ready", Version: "1.1.0" } ||
            altered.State is not { Status: "error" } ||
            Updater.IsReleaseAsset("https://example.com/HereSprint-1.1.0-windows-x64-setup.exe", "v1.1.0",
                "HereSprint-1.1.0-windows-x64-setup.exe"))
            throw new InvalidOperationException("Update selection did not verify a newer trusted installer and reject tampering.");
    }

    private sealed class UpdateFixture(bool altered) : HttpMessageHandler
    {
        private const string Setup = "HereSprint-1.1.0-windows-x64-setup.exe";
        private const string Prefix = "https://github.com/ShadowStudios1/HereSprint/releases/download/v1.1.0/";
        private static readonly byte[] Payload = [77, 90, 1, 2];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            string path = request.RequestUri!.AbsolutePath;
            HttpContent data = path.EndsWith("latest") ? new StringContent(JsonSerializer.Serialize(new
            {
                tag_name = "v1.1.0", assets = new[]
                {
                    new { name = Setup, browser_download_url = Prefix + Setup, size = Payload.Length },
                    new { name = "SHA256SUMS.txt", browser_download_url = Prefix + "SHA256SUMS.txt", size = 100 }
                }
            })) : path.EndsWith("SHA256SUMS.txt")
                ? new StringContent(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Payload)) + "  " + Setup)
                : new ByteArrayContent(altered ? new byte[] { 77, 90, 9, 9 } : Payload);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = data });
        }
    }

    private static void CheckUninstall(string fixture)
    {
        string root = Path.Combine(fixture, "uninstall");
        var store = new Storage(root);
        var chat = store.Create();
        var selected = Path.Combine(store.Models, "selected.gguf");
        var kept = Path.Combine(store.Models, "kept.gguf");
        var imported = Path.Combine(fixture, "imported.gguf");
        foreach (string path in new[] { selected, kept, imported }) File.WriteAllText(path, "test fixture");
        foreach (var path in new[] { selected, kept, imported }) store.SaveModel(Catalog.Curated[0] with
        {
            Id = Path.GetFileNameWithoutExtension(path),
            Path = path
        });
        UninstallOptions.Clean(root, [], false, false, false);
        if (store.Chat(chat.Id) is null || !File.Exists(selected)) throw new InvalidOperationException("Default uninstall deleted local data.");
        UninstallOptions.Clean(root, [selected], false, false, false);
        if (File.Exists(selected) || !File.Exists(kept) || !File.Exists(imported) || store.Model("selected") is not null)
            throw new InvalidOperationException("Selective uninstall did not preserve other models.");
        UninstallOptions.Clean(root, [], true, true, true);
        var reopened = new Storage(root);
        if (reopened.Chats().Length != 0 || reopened.Model("kept") is null || !File.Exists(imported))
            throw new InvalidOperationException("Deleting local data did not leave the retained model usable.");
    }

    private static void CheckMarkdownContinuation()
    {
        string original = "| Year | Event |\n| --- | --- |\n| 2014 | VGGNet |\n| 2017 | partial";
        var table = new MarkdownContinuation(original);
        const string full = "| Year | Event | Impact |\n| --- | --- | --- |\n| **2017** | Transformer | unfinished";
        var threeColumns = new MarkdownContinuation(full);
        if (table.Prefix != original[..(original.LastIndexOf('\n') + 1)] ||
            table.ValidatedText("We need to continue the table") is not null ||
            table.ValidatedText("| 2018 | BERT |") is not null ||
            table.ValidatedText("| 2017 | Transformer |\n| 2018 | BERT |\nSummary.") !=
            "| 2017 | Transformer |\n| 2018 | BERT |\n\nSummary." ||
            threeColumns.ValidatedText("| 2017 | Wrong event | Language models |") != "| **2017** | Transformer | Language models |" ||
            threeColumns.ValidatedText("| 2017 | Transformer |\nLanguage models |\n| 2018 | BERT | More |") !=
            "| **2017** | Transformer | Language models |\n| 2018 | BERT | More |" ||
            MarkdownContinuation.Decode("""{"text":"A partial reply""", limited: true) != "A partial reply" ||
            MarkdownContinuation.Decode("We need to continue.", limited: true) is not null)
            throw new InvalidOperationException("The continuation failed to preserve the table or reject a non-answer.");
    }

    private static void CheckReplyChannels()
    {
        var answer = new System.Text.StringBuilder();
        var reasoning = new System.Text.StringBuilder();
        var channels = new ReplyChannels(text => answer.Append(text), text => reasoning.Append(text));
        channels.Reasoning("Separate channel. ");
        channels.Content(" \n<th");
        channels.Content("ink>Inline reasoning.</th");
        channels.Content("ink>Visible response with literal `<think>`.");
        channels.Finish();
        if (answer.ToString() != "Visible response with literal `<think>`." ||
            reasoning.ToString() != "Separate channel. Inline reasoning.")
            throw new InvalidOperationException("Reasoning crossed into the answer or literal Markdown changed.");
        answer.Clear();
        reasoning.Clear();
        channels = new ReplyChannels(text => answer.Append(text), text => reasoning.Append(text));
        channels.Content("<think>Cut off during thinking");
        channels.Finish();
        if (answer.Length > 0 || reasoning.ToString() != "Cut off during thinking")
            throw new InvalidOperationException("An unfinished reasoning block leaked into the answer.");
    }

    private static void CheckContinuationStorage(string dir)
    {
        string data = Path.Combine(dir, "continuation");
        var store = new Storage(data);
        var chat = store.Create();
        var legacy = new ReplyStats(10, 12, 512, 100, 1, 50, "cpu", 0, 24, "none");
        store.Commit(chat.Id, "fixture", "Write a table", "| unfinished", legacy, "Plan the table.");
        var original = store.History(chat.Id)[^1];
        if (original.Stats is not { CanContinue: true }) throw new InvalidOperationException("A legacy 512-token reply could not continue.");
        store.ContinueReply(chat.Id, original, " cell |", legacy with { Tokens = 516, FinishReason = "stop" }, "Finish the row.");
        var history = new Storage(data).History(chat.Id);
        if (history.Length != 2 || history[^1].Id != original.Id || history[^1].Text != "| unfinished cell |" ||
            history[^1].Reasoning != "Plan the table.\n\nFinish the row." ||
            history[^1].Stats is not { CanContinue: false, Tokens: 516 })
            throw new InvalidOperationException("Continuation did not update the original message and completion status.");
        try { store.ContinueReply(chat.Id, original, " duplicate", legacy); }
        catch (UserError) { return; }
        throw new InvalidOperationException("A stale continuation was accepted.");
    }

    private static void CheckAgentHistory(string dir)
    {
        string data = Path.Combine(dir, "agent-history");
        var store = new Storage(data);
        var normal = store.Create();
        store.Commit(normal.Id, "local", "Regular chat", "Regular answer");
        var turn = new AgentTurn("Create the page", "Created the page.",
            [new AgentActivity("write index.html", "Saved index.html.", "index.html")],
            ["index.html"], true, 4);
        var chat = store.CommitAgent(null, dir, "local", turn);
        store.CommitAgent(chat, dir, "local", new AgentTurn("Continue", "", [], [], true, 2, Error: "Fixture failure"));
        var reopened = new Storage(data);
        var history = reopened.AgentHistory(chat.Id);
        if (reopened.Chats().Length != 2 || reopened.Chat(normal.Id)?.Workspace is not null ||
            reopened.Chat(chat.Id)?.Workspace != dir || history.Length != 2 ||
            history[0].Items.Single().SavedPath != "index.html" || history[1].Error != "Fixture failure" ||
            reopened.History(chat.Id).Length != 4)
            throw new InvalidOperationException("Agent chat metadata or transcript did not survive opening the database again.");
        reopened.DeleteChat(chat.Id);
        if (reopened.AgentHistory(chat.Id).Length != 0 || reopened.History(normal.Id).Length != 2)
            throw new InvalidOperationException("Deleting the Agent conversation did not preserve ordinary chat history.");
    }

    private static async Task CheckLiveCatalogAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(35));
        var hits = await Catalog.DiscoverAsync("Qwen3.5-0.8B", "downloads", "all", 12, timeout.Token);
        var small = hits.First(hit => hit.Id.Equals("unsloth/Qwen3.5-0.8B-GGUF", StringComparison.OrdinalIgnoreCase));
        var variants = await Catalog.SearchFilesAsync(small, timeout.Token);
        var hardware = new Hardware("Test", 4, 2, 8 * HardwareProbe.GiB, 6 * HardwareProbe.GiB, 50 * HardwareProbe.GiB, [], [], []);
        if (variants.Length < 2 || MainWindow.SmallestFit(variants, hardware, []) <= 0 ||
            MainWindow.SmallestFit(variants, hardware with { DiskFree = 0 }, []) != 0)
            throw new InvalidOperationException("Live model search did not validate the variant sizes against the available resources.");
    }

    private static async Task CheckToolsAsync(string dir)
    {
        var root = Directory.CreateDirectory(Path.Combine(dir, "project")).FullName;
        string path = Path.Combine(root, "src", "note.txt");
        var replies = new Queue<string>([
            "Invalid response",
            """{"tool":"write","path":"src/note.txt","text":"Test contents"}""",
            """{"tool":"list","path":"src"}""",
            """{"tool":"read","path":"src/note.txt"}""",
            """{"tool":"write","path":"reject/no.txt","text":"Decline this"}""",
            """{"answer":"Finished."}"""
        ]);
        var activities = new List<string>();
        WorkspaceAgent? agent = null;
        agent = new WorkspaceAgent((_, _, _, _, _, _) => Task.FromResult(replies.Dequeue()), (name, data) =>
        {
            var payload = JsonSerializer.SerializeToElement(data, Json.Web);
            if (name == "agent.activity") activities.Add(payload.GetProperty("detail").GetString()!);
            if (name != "agent.review") return;
            bool accept = payload.GetProperty("path").GetString() == "src/note.txt";
            if (accept && Directory.Exists(Path.GetDirectoryName(path)))
                throw new InvalidOperationException("The agent created a folder before approval.");
            agent!.Review(payload.GetProperty("id").GetString()!, accept);
        });
        agent.SelectFolder(root);
        var reply = await agent.RunAsync(Catalog.Curated[0], new Preferences(), "Create and read a test file", WorkspaceAccess.ReviewEdits);
        if (reply.Answer != "Finished." || !reply.SavedFiles.SequenceEqual(["src/note.txt"]) ||
            File.ReadAllText(path) != "Test contents" || Directory.Exists(Path.Combine(root, "reject")) ||
            !activities.Contains("Test contents") || !activities.Contains(Path.Combine("src", "note.txt")) ||
            !activities.Contains("The model returned an incomplete or unsupported action."))
            throw new InvalidOperationException("The agent write, read, list, decline, or retry workflow failed.");
    }

    private static async Task CheckAutomaticEditsAsync(string dir)
    {
        var root = Directory.CreateDirectory(Path.Combine(dir, "automatic")).FullName;
        var replies = new Queue<string>([
            """{"tool":"write","path":"nested/test.txt","text":"Initial"}""",
            """{"tool":"write","path":"nested/test.txt","text":"Updated"}""",
            """{"tool":"write","path":"../outside.txt","text":"Denied"}""",
            """{"answer":"Done."}""",
            """{"tool":"write","path":"nested/read-only.txt","text":"Denied"}""",
            """{"answer":"Done."}"""
        ]);
        var agent = new WorkspaceAgent((_, _, _, _, _, _) => Task.FromResult(replies.Dequeue()), (name, _) =>
        {
            if (name == "agent.review") throw new InvalidOperationException("This mode should not ask for approval.");
        });
        agent.SelectFolder(root);
        var result = await agent.RunAsync(Catalog.Curated[0], new Preferences(), "Create and edit a file", WorkspaceAccess.ApplyEdits);
        var readOnly = await agent.RunAsync(Catalog.Curated[0], new Preferences(), "Try writing a file", WorkspaceAccess.ReadOnly);
        if (!result.SavedFiles.SequenceEqual(["nested/test.txt"]) || readOnly.SavedFiles.Length > 0 ||
            File.ReadAllText(Path.Combine(root, "nested", "test.txt")) != "Updated" ||
            File.Exists(Path.Combine(dir, "outside.txt")) || File.Exists(Path.Combine(root, "nested", "read-only.txt")))
            throw new InvalidOperationException("Automatic edits or workspace restrictions failed.");
    }

    private static async Task CheckRealAgentAsync(string dir, string localModel)
    {
        var model = Catalog.Curated.Single(file => file.File == Path.GetFileName(localModel)) with { Path = Path.GetFullPath(localModel) };
        var store = new Storage(Path.Combine(dir, "live-data"));
        var root = Directory.CreateDirectory(Path.Combine(dir, "live-project")).FullName;
        using var engine = new Inference(new HardwareProbe(store.Models), store, (_, _) => { });
        var activities = new List<string>();
        var agent = new WorkspaceAgent(engine, (name, data) =>
        {
            var payload = JsonSerializer.SerializeToElement(data, Json.Web);
            activities.Add(name + " " + payload);
            if (name == "agent.review") throw new InvalidOperationException("Automatic edits requested approval.");
        });
        agent.SelectFolder(root);
        var reply = await agent.RunAsync(model, store.Prefs with { Backend = "cpu", Temperature = 0, Context = 1024 },
            "Create the file notes/check.txt with the exact text HereSprint works (no quotation marks and no trailing newline).",
            WorkspaceAccess.ApplyEdits);
        if (!reply.SavedFiles.Contains("notes/check.txt") || File.ReadAllText(Path.Combine(root, "notes", "check.txt")) != "HereSprint works")
            throw new InvalidOperationException("Real model did not save the requested file. " + reply.Answer + "\n" + string.Join("\n", activities));
        var prefs = store.Prefs with { Backend = "cpu", Temperature = 0, Context = 1024, MaxTokens = 32 };
        const string prompt = "Print integers 1 through 100, in order, separated by comma and space. Only print the list.";
        var partial = await engine.SendAsync(model, prefs, "Follow the request exactly.", [], prompt, _ => { });
        if (partial.FinishReason != "length" || partial.Tokens != 32)
            throw new InvalidOperationException("The engine did not report the generation limit.");
        var continuation = await engine.SendAsync(model, prefs with { MaxTokens = 160 }, "Follow the request exactly.", [], prompt, _ => { },
            partialReply: partial.Text);
        if (string.IsNullOrWhiteSpace(continuation.Text) || continuation.Text == partial.Text)
            throw new InvalidOperationException("The model did not continue the partial reply.");
        var longBudget = await engine.SendAsync(model, prefs with { Context = 10240, MaxTokens = 8196 },
            "Reply with one short word.", [], "Say hello.", _ => { });
        if (longBudget.Context != 10240 || longBudget.TokenBudget != 8196)
            throw new InvalidOperationException("The engine did not use the exact context and reply budget requested.");
    }

    private sealed class RangeFixture(byte[] bytes, bool supportsRanges = true) : HttpMessageHandler
    {
        private int _active;
        public int Peak;
        public bool Resumed;
        private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
        {
            if (!supportsRanges) return new HttpResponseMessage(HttpStatusCode.OK);
            var requested = request.Headers.Range!.Ranges.Single();
            long start = requested.From!.Value, end = requested.To!.Value;
            int active = Interlocked.Increment(ref _active);
            if (active == 8) { Peak = 8; _ready.TrySetResult(); }
            if (start == 123) Resumed = true;
            await _ready.Task.WaitAsync(TimeSpan.FromSeconds(5), cancel);
            Interlocked.Decrement(ref _active);
            var content = new ByteArrayContent(bytes, (int)start, (int)(end - start + 1));
            content.Headers.ContentRange = new ContentRangeHeaderValue(start, end, bytes.Length);
            return new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = content };
        }
    }
}
