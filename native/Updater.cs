using System.Diagnostics;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace HereSprint;

internal sealed class Updater : IDisposable
{
    private const string LatestUrl = "https://api.github.com/repos/ShadowStudios1/HereSprint/releases/latest";
    private readonly string _root;
    private readonly Action<string, object> _emit;
    private readonly Action<Exception> _log;
    private readonly CancellationTokenSource _closing = new();
    private readonly HttpClient _client = new(new SocketsHttpHandler { ConnectTimeout = TimeSpan.FromSeconds(15) })
    {
        Timeout = TimeSpan.FromMinutes(30)
    };
    private readonly SemaphoreSlim _check = new(1, 1);
    private readonly object _sync = new();
    private UpdateState _state = new("idle", null, 0, 0);
    private string? _setupPath;
    private string? _expectedHash;

    internal sealed record UpdateState(string Status, string? Version, int Progress, long Size, string? Name = null);

    public Updater(string root, Action<string, object> emit, Action<Exception> log)
    {
        _root = root;
        _emit = emit;
        _log = log;
        _client.DefaultRequestHeaders.UserAgent.ParseAdd("HereSprint/" + CurrentVersion());
        _client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
    }

    public UpdateState State
    {
        get { lock (_sync) return _state; }
    }

    public static Version CurrentVersion()
    {
        var version = typeof(Updater).Assembly.GetName().Version ?? new Version(0, 0, 0, 0);
        return new Version(version.Major, version.Minor, Math.Max(0, version.Build), Math.Max(0, version.Revision));
    }

    public void Start()
    {
        _ = Task.Run(RunAsync);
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

    private async Task CheckAsync(CancellationToken cancel)
    {
        if (!await _check.WaitAsync(0, cancel)) return;
        try
        {
            lock (_sync)
            {
                if (_setupPath is not null && File.Exists(_setupPath)) return;
            }
            using var request = new HttpRequestMessage(HttpMethod.Get, LatestUrl);
            using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel);
            if (!response.IsSuccessStatusCode) return;
            await using var stream = await response.Content.ReadAsStreamAsync(cancel);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancel);
            var root = document.RootElement;
            string? tag = root.TryGetProperty("tag_name", out var tagValue) && tagValue.ValueKind == JsonValueKind.String
                ? tagValue.GetString() : null;
            if (!TryParseVersion(tag, out var version) || !IsNewer(version, CurrentVersion())) return;
            if (!root.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array) return;
            string? setupName = null, setupUrl = null, sumsUrl = null;
            long setupSize = 0;
            foreach (var asset in assets.EnumerateArray())
            {
                string? name = asset.TryGetProperty("name", out var nameValue) ? nameValue.GetString() : null;
                string? url = asset.TryGetProperty("browser_download_url", out var urlValue) ? urlValue.GetString() : null;
                if (name is null || url is null) continue;
                if (name.Equals("SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase)) sumsUrl = url;
                if (name.EndsWith("-windows-x64-setup.exe", StringComparison.OrdinalIgnoreCase) &&
                    !name.Contains("-CUDA-", StringComparison.OrdinalIgnoreCase))
                {
                    setupName = Path.GetFileName(name);
                    setupUrl = url;
                    setupSize = asset.TryGetProperty("size", out var sizeValue) && sizeValue.TryGetInt64(out long size) ? size : 0;
                }
            }
            if (setupName is null || setupUrl is null || sumsUrl is null) return;
            string sums;
            using (var sumRequest = new HttpRequestMessage(HttpMethod.Get, sumsUrl))
            using (var sumResponse = await _client.SendAsync(sumRequest, cancel))
            {
                if (!sumResponse.IsSuccessStatusCode) return;
                sums = await sumResponse.Content.ReadAsStringAsync(cancel);
            }
            string? expected = ChecksumFor(sums, setupName);
            if (expected is null) return;
            string directory = Path.Combine(_root, "updates");
            Directory.CreateDirectory(directory);
            string destination = Path.Combine(directory, setupName);
            string versionText = version.ToString(3);
            if (File.Exists(destination) && await HashMatchesAsync(destination, expected, cancel))
            {
                _expectedHash = expected;
                lock (_sync) _setupPath = destination;
                SetState(new UpdateState("ready", versionText, 100, new FileInfo(destination).Length, setupName));
                return;
            }
            if (File.Exists(destination)) File.Delete(destination);
            string part = destination + ".part";
            if (File.Exists(part)) File.Delete(part);
            SetState(new UpdateState("downloading", versionText, 0, setupSize, setupName));
            using (var download = await _client.GetAsync(setupUrl, HttpCompletionOption.ResponseHeadersRead, cancel))
            {
                if (!download.IsSuccessStatusCode)
                {
                    SetState(new UpdateState("idle", null, 0, 0));
                    return;
                }
                long total = download.Content.Headers.ContentLength is { } length and > 0 ? length : setupSize;
                await using var output = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 65536, true);
                await using var input = await download.Content.ReadAsStreamAsync(cancel);
                byte[] buffer = new byte[65536];
                long received = 0, last = 0;
                var watch = Stopwatch.StartNew();
                int read;
                while ((read = await input.ReadAsync(buffer, cancel)) > 0)
                {
                    await output.WriteAsync(buffer.AsMemory(0, read), cancel);
                    received += read;
                    if (watch.ElapsedMilliseconds - last >= 220)
                    {
                        last = watch.ElapsedMilliseconds;
                        int percent = total > 0 ? (int)Math.Clamp(received * 100 / total, 0, 99) : 0;
                        SetState(new UpdateState("downloading", versionText, percent, total, setupName));
                    }
                }
            }
            if (!await HashMatchesAsync(part, expected, cancel))
            {
                File.Delete(part);
                SetState(new UpdateState("idle", null, 0, 0));
                return;
            }
            File.Move(part, destination, true);
            _expectedHash = expected;
            lock (_sync) _setupPath = destination;
            SetState(new UpdateState("ready", versionText, 100, new FileInfo(destination).Length, setupName));
        }
        catch (OperationCanceledException) when (_closing.IsCancellationRequested) { }
        catch (HttpRequestException) { }
        catch (TaskCanceledException) { }
        catch (IOException) { }
        catch (JsonException) { }
        catch (Exception error)
        {
            _log(error);
        }
        finally
        {
            _check.Release();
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
        if (setup is null || expected is null || !File.Exists(setup)) return false;
        if (ComputeHash(setup) != expected) return false;
        string quoted = setup.Replace("'", "''");
        int pid = Environment.ProcessId;
        string script = "$ErrorActionPreference='SilentlyContinue';" +
            $"$deadline=(Get-Date).AddSeconds(25);" +
            $"while ((Get-Process -Id {pid} -ErrorAction SilentlyContinue) -and ((Get-Date) -lt $deadline)) {{ Start-Sleep -Milliseconds 200 }};" +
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
        start.ArgumentList.Add("-ExecutionPolicy");
        start.ArgumentList.Add("Bypass");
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
        var current = State;
        SetState(current with { Status = "installing" });
        return true;
    }

    private void SetState(UpdateState state)
    {
        lock (_sync) _state = state;
        _emit("update.state", state);
    }

    internal static bool TryParseVersion(string? tag, out Version version)
    {
        version = new Version(0, 0, 0, 0);
        if (string.IsNullOrWhiteSpace(tag)) return false;
        string text = tag.Trim().TrimStart('v', 'V');
        int suffix = text.IndexOfAny(['-', '+']);
        if (suffix >= 0) text = text[..suffix];
        if (!Version.TryParse(text, out var parsed)) return false;
        version = new Version(parsed.Major, parsed.Minor, Math.Max(0, parsed.Build), Math.Max(0, parsed.Revision));
        return true;
    }

    internal static bool IsNewer(Version candidate, Version current) => candidate > current;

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
    }
}
