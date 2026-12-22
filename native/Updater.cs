using System.Diagnostics;
using System.Net.Http.Headers;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace HereSprint;

internal sealed class Updater : IDisposable
{
    private const string LatestUrl = "https://api.github.com/repos/ShadowStudios1/HereSprint/releases/latest";
    private const long MaxSetupBytes = 1024L * 1024 * 1024;
    private readonly string _root;
    private readonly Action<string, object> _emit;
    private readonly Action<Exception> _log;
    private readonly CancellationTokenSource _closing = new();
    private readonly HttpClient _client;
    private readonly ParsedVersion _current;
    private readonly SemaphoreSlim _check = new(1, 1);
    private readonly object _sync = new();
    private UpdateState _state = new("idle", null, 0, 0);
    private DateTimeOffset? _lastChecked;
    private string? _setupPath;
    private string? _expectedHash;

    internal sealed record UpdateState(string Status, string? Version, int Progress, long Size, string? Name = null,
        DateTimeOffset? LastChecked = null, string? Error = null);

    public Updater(string root, Action<string, object> emit, Action<Exception> log,
        HttpMessageHandler? transport = null, ParsedVersion? current = null)
    {
        _root = root;
        _emit = emit;
        _log = log;
        _current = current ?? CurrentVersion();
        _client = new HttpClient(transport ?? new SocketsHttpHandler { ConnectTimeout = TimeSpan.FromSeconds(15) })
        {
            Timeout = TimeSpan.FromMinutes(30)
        };
        _client.DefaultRequestHeaders.UserAgent.ParseAdd("HereSprint/" + _current.ToDisplayString());
        _client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
    }

    public UpdateState State
    {
        get { lock (_sync) return _state; }
    }

    public static ParsedVersion CurrentVersion()
    {
        string? info = typeof(Updater).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (TryParseVersion(info, out var parsed)) return parsed;
        var version = typeof(Updater).Assembly.GetName().Version ?? new Version(0, 0, 0, 0);
        return new ParsedVersion(new Version(version.Major, version.Minor, Math.Max(0, version.Build), Math.Max(0, version.Revision)), "");
    }

    public void Start()
    {
        _ = Task.Run(RunAsync);
    }

    public async Task CheckNowAsync()
    {
        UpdateState current = State;
        if (current.Status is "downloading" or "installing") return;
        await CheckAsync(_closing.Token);
    }

    private async Task RunAsync()
    {
        try
        {
            await CheckAsync(_closing.Token);
            using var timer = new PeriodicTimer(TimeSpan.FromHours(1));
            while (await timer.WaitForNextTickAsync(_closing.Token))
                await CheckAsync(_closing.Token);
        }
        catch (OperationCanceledException) when (_closing.IsCancellationRequested) { }
    }

    private void Publish(string status, string? version = null, int progress = 0, long size = 0, string? name = null,
        bool touch = false, string? error = null, DateTimeOffset? lastChecked = null)
    {
        UpdateState state;
        lock (_sync)
        {
            if (touch) _lastChecked = DateTimeOffset.UtcNow;
            if (lastChecked is not null) _lastChecked = lastChecked;
            state = new UpdateState(status, version, progress, size, name, _lastChecked, error);
            _state = state;
        }
        _emit("update.state", state);
    }

    private async Task CheckAsync(CancellationToken cancel)
    {
        if (!await _check.WaitAsync(0, cancel)) return;
        try
        {
            UpdateState current = State;
            if (current.Status is "downloading" or "installing") return;
            lock (_sync)
            {
                if (_setupPath is not null && File.Exists(_setupPath)) return;
            }
            Publish("checking", touch: false);
            using var request = new HttpRequestMessage(HttpMethod.Get, LatestUrl);
            using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel);
            if (!response.IsSuccessStatusCode)
            {
                Publish("error", touch: true, error: "GitHub returned an error.");
                return;
            }
            await using var stream = await response.Content.ReadAsStreamAsync(cancel);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancel);
            var root = document.RootElement;
            string? tag = root.TryGetProperty("tag_name", out var tagValue) && tagValue.ValueKind == JsonValueKind.String
                ? tagValue.GetString() : null;
            if (!TryParseVersion(tag, out var version) || !IsNewer(version, _current))
            {
                Publish("idle", touch: true);
                return;
            }
            if (!root.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
            {
                Publish("error", touch: true, error: "The release has no assets.");
                return;
            }
            string wantedSetup = $"HereSprint-{version.ToDisplayString()}-windows-x64-setup.exe";
            string? setupName = null, setupUrl = null, sumsUrl = null;
            long setupSize = 0;
            foreach (var asset in assets.EnumerateArray())
            {
                string? name = asset.TryGetProperty("name", out var nameValue) ? nameValue.GetString() : null;
                string? url = asset.TryGetProperty("browser_download_url", out var urlValue) ? urlValue.GetString() : null;
                if (name is null || url is null || !IsReleaseAsset(url, tag!, name)) continue;
                if (name.Equals("SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase)) sumsUrl = url;
                if (name.Equals(wantedSetup, StringComparison.OrdinalIgnoreCase))
                {
                    setupName = Path.GetFileName(name);
                    setupUrl = url;
                    setupSize = asset.TryGetProperty("size", out var sizeValue) && sizeValue.TryGetInt64(out long size) ? size : 0;
                }
            }
            if (setupName is null || setupUrl is null || sumsUrl is null || setupSize is <= 0 or > MaxSetupBytes)
            {
                Publish("error", touch: true, error: "The release is missing updater files.");
                return;
            }
            string sums;
            using (var sumRequest = new HttpRequestMessage(HttpMethod.Get, sumsUrl))
            using (var sumResponse = await _client.SendAsync(sumRequest, cancel))
            {
                if (!sumResponse.IsSuccessStatusCode)
                {
                    Publish("error", touch: true, error: "Could not read the release checksum.");
                    return;
                }
                if (sumResponse.Content.Headers.ContentLength is > 65536)
                    throw new IOException("Unexpected checksum file size.");
                using var reader = new StreamReader(await sumResponse.Content.ReadAsStreamAsync(cancel));
                char[] manifest = new char[65537];
                int count = await reader.ReadBlockAsync(manifest, cancel);
                if (count >= manifest.Length) throw new IOException("Unexpected checksum file size.");
                sums = new string(manifest, 0, count);
            }
            string? expected = ChecksumFor(sums, setupName);
            if (expected is null)
            {
                Publish("error", touch: true, error: "The release checksum is missing.");
                return;
            }
            string directory = Path.Combine(_root, "updates");
            Directory.CreateDirectory(directory);
            string destination = Path.Combine(directory, setupName);
            string versionText = version.ToDisplayString();
            if (File.Exists(destination) && await HashMatchesAsync(destination, expected, cancel))
            {
                _expectedHash = expected;
                lock (_sync) _setupPath = destination;
                Publish("ready", versionText, 100, new FileInfo(destination).Length, setupName, touch: true);
                return;
            }
            if (File.Exists(destination)) File.Delete(destination);
            string part = destination + ".part";
            if (File.Exists(part)) File.Delete(part);
            Publish("downloading", versionText, 0, setupSize, setupName);
            using (var download = await _client.GetAsync(setupUrl, HttpCompletionOption.ResponseHeadersRead, cancel))
            {
                if (!download.IsSuccessStatusCode)
                {
                    Publish("error", touch: true, error: "The update download could not start.");
                    return;
                }
                if (download.Content.Headers.ContentLength is { } returnedLength && returnedLength != setupSize)
                    throw new IOException("Unexpected update installer size.");
                long total = setupSize;
                await using var output = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 65536, true);
                await using var input = await download.Content.ReadAsStreamAsync(cancel);
                byte[] buffer = new byte[65536];
                long received = 0, last = 0;
                var watch = Stopwatch.StartNew();
                int read;
                while ((read = await input.ReadAsync(buffer, cancel)) > 0)
                {
                    received += read;
                    if (received > setupSize) throw new IOException("Unexpected update installer size.");
                    await output.WriteAsync(buffer.AsMemory(0, read), cancel);
                    if (watch.ElapsedMilliseconds - last >= 220)
                    {
                        last = watch.ElapsedMilliseconds;
                        int percent = total > 0 ? (int)Math.Clamp(received * 100 / total, 0, 99) : 0;
                        Publish("downloading", versionText, percent, total, setupName);
                    }
                }
                if (received != setupSize) throw new IOException("Incomplete update installer.");
            }
            if (!await HashMatchesAsync(part, expected, cancel))
            {
                File.Delete(part);
                Publish("error", touch: true, error: "The update checksum did not match.");
                return;
            }
            File.Move(part, destination, true);
            _expectedHash = expected;
            lock (_sync) _setupPath = destination;
            Publish("ready", versionText, 100, new FileInfo(destination).Length, setupName, touch: true);
        }
        catch (OperationCanceledException) when (_closing.IsCancellationRequested) { }
        catch (HttpRequestException) { Publish("error", touch: true, error: "The update server could not be reached."); }
        catch (TaskCanceledException) { Publish("error", touch: true, error: "The update check timed out."); }
        catch (IOException) { Publish("error", touch: true, error: "The update check could not finish."); }
        catch (JsonException) { Publish("error", touch: true, error: "GitHub sent an unreadable update response."); }
        catch (Exception error)
        {
            _log(error);
            Publish("error", touch: true, error: "The update check failed.");
        }
        finally
        {
            if (!_closing.IsCancellationRequested) _check.Release();
        }
    }

    public bool Install()
    {
        string? setup;
        string? expected;
        lock (_sync)
        {
            setup = _setupPath;
            expected = _expectedHash;
        }
        if (setup is null || expected is null || !File.Exists(setup) || ComputeHash(setup) != expected)
        {
            lock (_sync) { _setupPath = null; _expectedHash = null; }
            Publish("error", touch: true, error: "Check for updates again to get a verified installer.");
            return false;
        }
        string quoted = setup.Replace("'", "''");
        int pid = Environment.ProcessId;
        string script = "$ErrorActionPreference='SilentlyContinue';" +
            $"$deadline=(Get-Date).AddSeconds(25);" +
            $"while ((Get-Process -Id {pid} -ErrorAction SilentlyContinue) -and ((Get-Date) -lt $deadline)) {{ Start-Sleep -Milliseconds 200 }};" +
            $"if (Get-Process -Id {pid} -ErrorAction SilentlyContinue) {{ exit 1 }};" +
            $"$setup='{quoted}';" +
            "if (Test-Path -LiteralPath $setup) {" +
            " $process=Start-Process -FilePath $setup -PassThru;" +
            " try { $process.WaitForExit() } catch {};" +
            " if ($process -and $process.ExitCode -eq 0) { Remove-Item -LiteralPath $setup -Force -ErrorAction SilentlyContinue }" +
            "}";
        var start = new ProcessStartInfo("powershell.exe")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden
        };
        start.ArgumentList.Add("-NoProfile");
        start.ArgumentList.Add("-EncodedCommand");
        start.ArgumentList.Add(Convert.ToBase64String(Encoding.Unicode.GetBytes(script)));
        try
        {
            Process.Start(start);
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            _log(error);
            return false;
        }
        UpdateState current = State;
        Publish("installing", current.Version, current.Progress, current.Size, current.Name);
        return true;
    }

    internal readonly record struct ParsedVersion(Version Numeric, string Suffix) : IComparable<ParsedVersion>
    {
        public int CompareTo(ParsedVersion other)
        {
            int numeric = Numeric.CompareTo(other.Numeric);
            if (numeric != 0) return numeric;
            return string.Compare(Suffix, other.Suffix, StringComparison.OrdinalIgnoreCase);
        }

        public string ToDisplayString() => Suffix.Length == 0
            ? $"{Numeric.Major}.{Numeric.Minor}.{Math.Max(0, Numeric.Build)}"
            : $"{Numeric.Major}.{Numeric.Minor}.{Math.Max(0, Numeric.Build)}{Suffix}";
    }

    internal static bool TryParseVersion(string? tag, out ParsedVersion version)
    {
        version = new ParsedVersion(new Version(0, 0, 0, 0), "");
        if (string.IsNullOrWhiteSpace(tag)) return false;
        string text = tag.Trim().TrimStart('v', 'V');
        int build = text.IndexOf('+');
        if (build >= 0) text = text[..build];
        string suffix = "";
        int dash = text.IndexOf('-');
        if (dash >= 0)
        {
            string tail = text[(dash + 1)..];
            if (Regex.IsMatch(tail, "^[A-Za-z]+$")) suffix = tail;
            text = text[..dash];
        }
        var match = Regex.Match(text, @"^(\d+(?:\.\d+){0,3})([A-Za-z]*)$");
        if (!match.Success || !Version.TryParse(match.Groups[1].Value, out var parsed)) return false;
        suffix += match.Groups[2].Value;
        version = new ParsedVersion(new Version(parsed.Major, parsed.Minor, Math.Max(0, parsed.Build), Math.Max(0, parsed.Revision)),
            suffix.ToLowerInvariant());
        return true;
    }

    internal static bool IsNewer(ParsedVersion candidate, ParsedVersion current) => candidate.CompareTo(current) > 0;

    internal static bool NeedsUpdate(string? latestTag, ParsedVersion current, out ParsedVersion version) =>
        TryParseVersion(latestTag, out version) && IsNewer(version, current);

    internal static bool IsReleaseAsset(string? url, string tag, string name) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort &&
        uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) && uri.UserInfo.Length == 0 &&
        uri.Query.Length == 0 && uri.Fragment.Length == 0 &&
        uri.AbsolutePath.Equals("/ShadowStudios1/HereSprint/releases/download/" + Uri.EscapeDataString(tag) + "/" +
            Uri.EscapeDataString(name), StringComparison.Ordinal);

    internal static string? ChecksumFor(string sums, string fileName)
    {
        foreach (var raw in sums.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;
            var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2) continue;
            string hash = parts[0].TrimStart('\uFEFF');
            string name = parts[^1];
            if (!name.Equals(fileName, StringComparison.OrdinalIgnoreCase)) continue;
            return Regex.IsMatch(hash, "^[0-9a-fA-F]{64}$") ? hash.ToLowerInvariant() : null;
        }
        return null;
    }

    private static async Task<bool> HashMatchesAsync(string file, string expected, CancellationToken cancel)
    {
        try
        {
            await using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, true);
            byte[] hash = await SHA256.HashDataAsync(stream, cancel);
            return Convert.ToHexString(hash).Equals(expected, StringComparison.OrdinalIgnoreCase);
        }
        catch (IOException) { return false; }
    }

    private static string ComputeHash(string file)
    {
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, false);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    public void Dispose()
    {
        _closing.Cancel();
        _client.Dispose();
    }
}
