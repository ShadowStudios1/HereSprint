using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;

namespace HereSprint;

internal sealed class SegmentUnavailable : IOException;

internal static class SegmentedTransfer
{
    public const int Count = 8;
    public const long Minimum = 64 * HardwareProbe.MiB;
    public static string Piece(string path, int index) => $"{path}.range-{index}";
    public static string Assembly(string path) => path + ".assembling";
    public static long Received(string path) => Size(path) + Enumerable.Range(0, Count).Sum(i => Size(Piece(path, i)));
    private static long Size(string path) => File.Exists(path) ? new FileInfo(path).Length : 0;
    public static void Clear(string path)
    {
        for (int i = 0; i < Count; i++) File.Delete(Piece(path, i));
        File.Delete(Assembly(path));
    }

    public static async Task DownloadAsync(HttpClient client, string url, string path, long total,
        Action<long, double> progress, CancellationToken cancel)
    {
        File.Delete(Assembly(path));
        using var group = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        var bytes = new long[Count];
        long pieceSize = (total + Count - 1) / Count;
        for (int i = 0; i < Count; i++)
        {
            long expected = Math.Min(pieceSize, total - i * pieceSize);
            bytes[i] = Size(Piece(path, i));
            if (bytes[i] > expected) { File.Delete(Piece(path, i)); bytes[i] = 0; }
        }
        long initial = bytes.Sum();
        long lastReport = 0;
        var watch = Stopwatch.StartNew();
        Exception? failure = null;
        void Report()
        {
            long elapsed = watch.ElapsedMilliseconds;
            long previous = Interlocked.Read(ref lastReport);
            if (elapsed - previous < 450 || Interlocked.CompareExchange(ref lastReport, elapsed, previous) != previous) return;
            long completed = 0;
            for (int i = 0; i < Count; i++) completed += Interlocked.Read(ref bytes[i]);
            progress(completed, (completed - initial) / Math.Max(0.1, watch.Elapsed.TotalSeconds));
        }

        async Task Fetch(int index)
        {
            var token = group.Token;
            long start = index * pieceSize;
            long end = Math.Min(total, start + pieceSize) - 1;
            var part = Piece(path, index);
            try
            {
                for (int retry = 0; bytes[index] < end - start + 1; retry++)
                {
                    try
                    {
                        long from = start + bytes[index];
                        using var request = new HttpRequestMessage(HttpMethod.Get, url);
                        request.Headers.Range = new RangeHeaderValue(from, end);
                        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                        timeout.CancelAfter(TimeSpan.FromSeconds(45));
                        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                        if (response.StatusCode is HttpStatusCode.OK or HttpStatusCode.RequestedRangeNotSatisfiable)
                            throw new SegmentUnavailable();
                        if (response.StatusCode == HttpStatusCode.TooManyRequests)
                        {
                            var delay = response.Headers.RetryAfter?.Delta ??
                                (response.Headers.RetryAfter?.Date - DateTimeOffset.UtcNow) ?? TimeSpan.FromSeconds(30);
                            throw new UserError($"The provider is rate-limiting downloads. Wait at least {Math.Max(1, Math.Ceiling(delay.TotalSeconds))} seconds before resuming.");
                        }
                        response.EnsureSuccessStatusCode();
                        var range = response.Content.Headers.ContentRange;
                        if (response.StatusCode != HttpStatusCode.PartialContent || range?.Unit != "bytes" ||
                            range.From != from || range.To != end || range.Length != total)
                            throw new SegmentUnavailable();
                        await using var input = await response.Content.ReadAsStreamAsync(token);
                        await using var output = new FileStream(part, FileMode.Append, FileAccess.Write, FileShare.Read,
                            256 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
                        var buffer = new byte[256 * 1024];
                        while (start + bytes[index] <= end)
                        {
                            int limit = (int)Math.Min(buffer.Length, end + 1 - start - bytes[index]);
                            int read = await Downloads.ReadChunkAsync(input, buffer.AsMemory(0, limit), token);
                            if (read == 0) throw new IOException("The range ended early.");
                            await output.WriteAsync(buffer.AsMemory(0, read), token);
                            Interlocked.Add(ref bytes[index], read);
                            Report();
                        }
                        await output.FlushAsync(token);
                    }
                    catch (OperationCanceledException) when (!token.IsCancellationRequested && retry < 2)
                    { await Task.Delay(TimeSpan.FromSeconds(1 << retry), token); }
                    catch (Exception ex) when (retry < 2 && ex is not SegmentUnavailable &&
                        ex is IOException or HttpRequestException or TimeoutException)
                    { await Task.Delay(TimeSpan.FromSeconds(1 << retry), token); }
                }
            }
            catch (Exception error)
            {
                if (!token.IsCancellationRequested)
                {
                    Interlocked.CompareExchange(ref failure, error, null);
                    group.Cancel();
                }
                throw;
            }
        }

        try { await Task.WhenAll(Enumerable.Range(0, Count).Select(Fetch)); }
        catch
        {
            cancel.ThrowIfCancellationRequested();
            if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
            throw;
        }
        progress(total, 0);
        var assembly = Assembly(path);
        try
        {
            await using (var assembled = new FileStream(assembly, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                1024 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                for (int i = 0; i < Count; i++)
                {
                    await using var input = File.OpenRead(Piece(path, i));
                    await input.CopyToAsync(assembled, cancel);
                }
                if (assembled.Length != total) throw new IOException("The assembled model size is incorrect.");
                await assembled.FlushAsync(cancel);
            }
            cancel.ThrowIfCancellationRequested();
            File.Move(assembly, path);
            Clear(path);
        }
        finally { File.Delete(assembly); }
    }
}
