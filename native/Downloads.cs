using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;

namespace HereSprint;

internal sealed class Downloads
{
    private sealed class Work(ModelFile model)
    {
        public readonly ModelFile Model = model;
        public readonly CancellationTokenSource Cancel = new();
        public bool Remove;
    }

    private readonly Storage _store;
    private readonly Action<string, object> _emit;
    private readonly SemaphoreSlim _bandwidth = new(1, 1);
    private readonly Dictionary<string, Work> _running = new();
    private readonly object _sync = new();
    public bool Busy { get { lock (_sync) return _running.Count > 0; } }
    private static readonly HttpClient Client = new(new SocketsHttpHandler { ConnectTimeout = TimeSpan.FromSeconds(15) })
    {
        Timeout = Timeout.InfiniteTimeSpan
    };

    public Downloads(Storage store, Action<string, object> emit)
    {
        _store = store;
        _emit = emit;
        foreach (var job in store.Jobs().Where(job => job.Status is "queued" or "downloading" or "verifying"))
            store.SaveJob(job with { Status = "paused", Speed = 0 });
    }

    public Job Queue(ModelFile model)
    {
        _ = Catalog.Url(model);
        lock (_sync)
        {
            if (_store.Model(model.Id) is { Installed: true })
                return new(model.Id, model, "installed", model.Bytes, model.Bytes);
            if (_running.ContainsKey(model.Id))
                return _store.Jobs().First(job => job.Id == model.Id);
            var work = new Work(model);
            _running.Add(model.Id, work);
            var part = Part(model.Id);
            var job = new Job(model.Id, model, "queued", Math.Min(model.Bytes, SegmentedTransfer.Received(part)), model.Bytes);
            try { Update(job); }
            catch { _running.Remove(model.Id); work.Cancel.Dispose(); throw; }
            _ = Task.Run(() => RunAsync(work, job));
            return job;
        }
    }

    public void Control(string id, string action)
    {
        lock (_sync)
        {
            var job = _store.Jobs().FirstOrDefault(item => item.Id == id);
            if (job is null || job.Status == "installed") return;
            if (action == "resume")
            {
                Queue(job.Model);
                return;
            }
            if (_running.TryGetValue(id, out var work))
            {
                work.Remove = action == "cancel";
                work.Cancel.Cancel();
            }
            else if (action == "cancel")
            {
                File.Delete(Part(id));
                SegmentedTransfer.Clear(Part(id));
                Update(job with { Status = "cancelled", Received = 0 });
            }
        }
    }

    private string Part(string id) => Path.Combine(_store.Models, id + ".part");
    private void Update(Job job)
    {
        _store.SaveJob(job);
        _emit("download", job);
    }

    private async Task RunAsync(Work work, Job job)
    {
        var cancel = work.Cancel.Token;
        var model = work.Model;
        var part = Part(model.Id);
        var final = Path.Combine(_store.Models, model.Id + ".gguf");
        bool acquired = false;
        try
        {
            await _bandwidth.WaitAsync(cancel);
            acquired = true;
            if (!File.Exists(final))
            {
                Update(job with { Status = "downloading" });
                bool segmented = model.Bytes >= SegmentedTransfer.Minimum && !File.Exists(part) &&
                    HardwareProbe.DiskAvailable(part) >= 2 * model.Bytes - SegmentedTransfer.Received(part) + HardwareProbe.GiB;
                if (segmented)
                {
                    try
                    {
                        await SegmentedTransfer.DownloadAsync(Client, Catalog.Url(model), part, model.Bytes,
                            (received, speed) => Update(job with { Status = "downloading", Received = received, Speed = speed }), cancel);
                    }
                    catch (SegmentUnavailable) { SegmentedTransfer.Clear(part); }
                }
                for (int retry = 0; !File.Exists(part) || new FileInfo(part).Length != model.Bytes; retry++)
                {
                    SegmentedTransfer.Clear(part);
                    try { await TransferAsync(job, part, cancel); break; }
                    catch (Exception ex) when (retry < 3 && ex is HttpRequestException or IOException or TimeoutException)
                    { await Task.Delay(TimeSpan.FromSeconds(1 << retry), cancel); }
                }
                Update(job with { Status = "verifying", Received = model.Bytes });
                await using (var stream = File.OpenRead(part))
                {
                    string hash = Convert.ToHexString(await SHA256.HashDataAsync(stream, cancel));
                    if (!hash.Equals(model.Hash, StringComparison.OrdinalIgnoreCase))
                    {
                        await stream.DisposeAsync();
                        File.Delete(part);
                        throw new UserError("The downloaded file did not match the publisher's checksum. Retry to download a fresh copy.");
                    }
                }
                ValidateGguf(part);
                cancel.ThrowIfCancellationRequested();
                File.Move(part, final, overwrite: false);
            }
            else
            {
                await using var stream = File.OpenRead(final);
                var checksum = Convert.ToHexString(await SHA256.HashDataAsync(stream, cancel));
                if (!checksum.Equals(model.Hash, StringComparison.OrdinalIgnoreCase))
                {
                    await stream.DisposeAsync();
                    File.Delete(final);
                    throw new UserError("An incomplete installation was removed. Retry the download.");
                }
                ValidateGguf(final);
            }
            var installed = model with { Path = final };
            _store.SaveModel(installed);
            Update(job with { Status = "installed", Received = model.Bytes, Model = installed });
            _emit("installed", installed);
        }
        catch (OperationCanceledException)
        {
            StatusAfterCancellation(work, job, part);
        }
        catch (Exception ex)
        {
            var message = ex is UserError ? ex.Message : ex is UnauthorizedAccessException
                ? "HereSprint cannot write to its model folder. Check the folder permissions."
                : "The download stalled or could not be saved. Check your connection and free storage, then resume.";
            Update(job with { Status = "error", Received = Math.Min(job.Total, SegmentedTransfer.Received(part)), Error = message });
        }
        finally
        {
            lock (_sync) { _running.Remove(job.Id); work.Cancel.Dispose(); }
            if (acquired) _bandwidth.Release();
        }
    }

    private void StatusAfterCancellation(Work work, Job job, string part)
    {
        lock (_sync)
        {
            if (work.Remove) { File.Delete(part); SegmentedTransfer.Clear(part); }
            Update(job with { Status = work.Remove ? "cancelled" : "paused",
                Received = Math.Min(job.Total, SegmentedTransfer.Received(part)) });
        }
    }

    private async Task TransferAsync(Job job, string path, CancellationToken cancel)
    {
        var file = job.Model;
        var existing = File.Exists(path) ? new FileInfo(path).Length : 0;
        if (existing == file.Bytes) return;
        if (existing > file.Bytes) { File.Delete(path); existing = 0; }
        if (HardwareProbe.DiskAvailable(path) < file.Bytes - existing + HardwareProbe.GiB)
            throw new UserError("Free more storage before downloading this model.");
        var timer = Stopwatch.StartNew();
        using var headerTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        headerTimeout.CancelAfter(TimeSpan.FromSeconds(90));
        using var request = new HttpRequestMessage(HttpMethod.Get, Catalog.Url(file));
        if (existing > 0) request.Headers.Range = new RangeHeaderValue(existing, null);
        HttpResponseMessage response;
        try { response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, headerTimeout.Token); }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested) { throw new TimeoutException(); }
        using (response)
        {
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                throw new UserError("The publisher did not allow this download. Refresh the model or import an approved copy.");
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
                throw new UserError("The provider is rate-limiting downloads. Wait before resuming.");
            if (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable && existing > 0)
            { File.Delete(path); throw new IOException("The publisher rejected the saved byte range."); }
            response.EnsureSuccessStatusCode();
            bool resume = response.StatusCode == HttpStatusCode.PartialContent;
            if (resume && (response.Content.Headers.ContentRange?.From != existing ||
                response.Content.Headers.ContentRange?.Length != file.Bytes))
                throw new IOException("The publisher sent a mismatched byte range.");
            if (!resume) existing = 0;
            if (HardwareProbe.DiskAvailable(path) + (resume ? 0 : new FileInfo(path) is { Exists: true } old ? old.Length : 0)
                < file.Bytes - existing + HardwareProbe.GiB) throw new UserError("Free more storage to restart this download.");
            using var inStream = await response.Content.ReadAsStreamAsync(cancel);
            await using var output = new FileStream(path, resume ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.Read,
                1024 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
            byte[] buffer = new byte[512 * 1024];
            long received = existing;
            double last = -1;
            while (received < file.Bytes)
            {
                int size = await ReadChunkAsync(inStream, buffer, cancel);
                if (size == 0) break;
                if (received + size > file.Bytes) throw new UserError("The publisher sent a file with the wrong size.");
                await output.WriteAsync(buffer.AsMemory(0, size), cancel);
                received += size;
                double seconds = timer.Elapsed.TotalSeconds;
                if (seconds - last > 0.45)
                {
                    last = seconds;
                    Update(job with { Status = "downloading", Received = received, Speed = (received - existing) / Math.Max(0.1, seconds) });
                }
            }
            if (received != file.Bytes) throw new IOException("The connection ended before all bytes arrived.");
            await output.FlushAsync(cancel);
        }
    }

    internal static async Task<int> ReadChunkAsync(Stream input, Memory<byte> buffer, CancellationToken cancel)
    {
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        idle.CancelAfter(TimeSpan.FromSeconds(35));
        try { return await input.ReadAsync(buffer, idle.Token); }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested) { throw new TimeoutException(); }
    }

    public static void ValidateGguf(string path)
    {
        using var file = File.OpenRead(path);
        using var reader = new BinaryReader(file, Encoding.UTF8);
        if (file.Length < 32 || reader.ReadUInt32() != 0x46554747 || reader.ReadUInt32() is not (2 or 3) ||
            reader.ReadUInt64() is 0 or > 1_000_000 || reader.ReadUInt64() > 1_000_000)
            throw new UserError("This file is not a valid GGUF model. Download or select a complete version.");
    }
}
