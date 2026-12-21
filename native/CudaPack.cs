using System.IO.Compression;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace HereSprint;

internal sealed class CudaPack(string data, Action<string, object> emit)
{
    private const string Base = "https://github.com/ggml-org/llama.cpp/releases/download/b13580/";
    private readonly SemaphoreSlim _gate = new(1, 1);
    private static readonly HttpClient Client = new(new SocketsHttpHandler { ConnectTimeout = TimeSpan.FromSeconds(20) })
    { Timeout = Timeout.InfiniteTimeSpan };
    private static readonly (string Name, long Bytes, string Hash)[] Assets =
    [
        ("llama-b13580-bin-win-cuda-12.4-x64.zip", 407681518, "5fca68d97dca57d267a615b299eef90f10c1350ee08b289b3ef91b4e7ff01afb"),
        ("cudart-llama-bin-win-cuda-12.4-x64.zip", 391443627, "8c79a9b226de4b3cacfd1f83d24f962d0773be79f1e7b75c6af4ded7e32ae1d6")
    ];

    public async Task InstallAsync(CancellationToken token)
    {
        if (!await _gate.WaitAsync(0, token)) throw new UserError("CUDA acceleration is already downloading.");
        try
        {
            if (File.Exists(Inference.Exe("cuda"))) return;
            if (!System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.Equals(System.Runtime.InteropServices.Architecture.X64))
                throw new UserError("This CUDA package requires a Windows x64 build.");
            var root = Path.Combine(data, "accelerators");
            var folder = Path.Combine(root, "cuda-b13580");
            var staging = Path.Combine(root, "cuda-b13580.staging");
            Directory.CreateDirectory(staging);
            if (HardwareProbe.DiskAvailable(root) < 3 * HardwareProbe.GiB)
                throw new UserError("Free at least 3 GB of disk space to prepare the CUDA package.");
            long total = Assets.Sum(asset => asset.Bytes);
            long previous = 0;
            foreach (var asset in Assets)
            {
                var path = Path.Combine(root, asset.Name + ".part");
                for (int retry = 0; ; retry++)
                {
                    try { await FetchAsync(path, asset, previous, total, token); break; }
                    catch (Exception error) when (retry < 2 && error is HttpRequestException or IOException or TimeoutException)
                    { await Task.Delay(TimeSpan.FromSeconds(2 << retry), token); }
                }
                using (var archive = ZipFile.OpenRead(path))
                {
                    foreach (var entry in archive.Entries)
                    {
                        token.ThrowIfCancellationRequested();
                        string name = entry.Name;
                        if (Regex.IsMatch(name, @"^(ggml[\w-]*\.dll|llama(?:-server(?:-impl)?|-common)?\.dll|llama-server\.exe|mtmd\.dll|libomp\.dll|cudart64[\w]*\.dll|cublas[\w]*\.dll|LICENSE[\w.\-]*)$",
                            RegexOptions.IgnoreCase))
                            entry.ExtractToFile(Path.Combine(staging, name), true);
                    }
                }
                previous += asset.Bytes;
            }
            if (!File.Exists(Path.Combine(staging, "llama-server.exe")) || !File.Exists(Path.Combine(staging, "ggml-cuda.dll")) ||
                !File.Exists(Path.Combine(staging, "cudart64_12.dll")))
                throw new UserError("The CUDA package is missing required files.");
            token.ThrowIfCancellationRequested();
            Directory.Move(staging, folder);
            foreach (var asset in Assets) File.Delete(Path.Combine(root, asset.Name + ".part"));
        }
        finally { _gate.Release(); }
    }

    private async Task FetchAsync(string path, (string Name, long Bytes, string Hash) asset, long previous, long total,
        CancellationToken cancel)
    {
        long offset = File.Exists(path) ? new FileInfo(path).Length : 0;
        if (offset > asset.Bytes) { File.Delete(path); offset = 0; }
        if (offset != asset.Bytes)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, Base + asset.Name);
            if (offset > 0) request.Headers.Range = new RangeHeaderValue(offset, null);
            using var header = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            header.CancelAfter(TimeSpan.FromSeconds(90));
            HttpResponseMessage response;
            try { response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, header.Token); }
            catch (OperationCanceledException) when (!cancel.IsCancellationRequested) { throw new TimeoutException(); }
            using (response)
            {
                response.EnsureSuccessStatusCode();
                bool resume = response.StatusCode == System.Net.HttpStatusCode.PartialContent;
                if (resume && (response.Content.Headers.ContentRange?.From != offset ||
                    response.Content.Headers.ContentRange?.Length != asset.Bytes))
                    throw new IOException("The range response did not match the CUDA package.");
                if (!resume) offset = 0;
                await using var stream = await response.Content.ReadAsStreamAsync(cancel);
                await using var file = new FileStream(path, resume ? FileMode.Append : FileMode.Create,
                    FileAccess.Write, FileShare.Read, 512 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
                var buffer = new byte[512 * 1024];
                var updates = System.Diagnostics.Stopwatch.StartNew();
                while (offset < asset.Bytes)
                {
                    using var idle = CancellationTokenSource.CreateLinkedTokenSource(cancel);
                    idle.CancelAfter(TimeSpan.FromSeconds(45));
                    int count;
                    try { count = await stream.ReadAsync(buffer, idle.Token); }
                    catch (OperationCanceledException) when (!cancel.IsCancellationRequested) { throw new TimeoutException(); }
                    if (count == 0 || count + offset > asset.Bytes) throw new IOException("The CUDA package transfer ended early.");
                    await file.WriteAsync(buffer.AsMemory(0, count), cancel);
                    offset += count;
                    if (updates.ElapsedMilliseconds >= 500)
                    {
                        emit("stage", new { text = $"Downloading CUDA · {(previous + offset) * 100 / total}%" });
                        updates.Restart();
                    }
                }
                await file.FlushAsync(cancel);
            }
        }
        emit("stage", new { text = "Verifying the CUDA package" });
        await using var verify = File.OpenRead(path);
        string hash = Convert.ToHexString(await SHA256.HashDataAsync(verify, cancel));
        if (!hash.Equals(asset.Hash, StringComparison.OrdinalIgnoreCase))
        {
            await verify.DisposeAsync();
            File.Delete(path);
            throw new UserError("The CUDA package failed verification. Retry to fetch a clean copy.");
        }
    }
}
