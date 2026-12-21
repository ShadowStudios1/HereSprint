using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Security.Cryptography;

namespace HereSprint;

internal sealed class Inference(HardwareProbe probe, Storage store, Action<string, object> emit) : IDisposable
{
    private sealed class Worker(Process process, HttpClient client, ConcurrentQueue<string> tail,
        ConcurrentQueue<string> placement) : IDisposable
    {
        public Process Process { get; } = process;
        public HttpClient Client { get; } = client;
        public string Log => string.Join(Environment.NewLine, tail);
        public string Placement => string.Join(Environment.NewLine, placement);
        public void Dispose()
        {
            Client.Dispose();
            Stop(Process);
            Process.Dispose();
        }
    }

    private readonly SemaphoreSlim _gate = new(1, 1);
    private Worker? _worker;
    private ModelFile? _selected;
    private (string Backend, string Devices, string Performance, int Context, bool PromptLookup)? _settings;
    private readonly object _cancelLock = new();
    private CancellationTokenSource? _current;
    public ActiveModel? Active { get; private set; }
    public Generation? Last { get; private set; }

    internal static string? CudaDirectory { get; set; }

    public static string Exe(string backend)
    {
        string bundled = Path.Combine(AppContext.BaseDirectory, "runtime", backend, "llama-server.exe");
        if (backend != "cuda" || File.Exists(bundled) || CudaDirectory is null) return bundled;
        return Path.Combine(CudaDirectory, "llama-server.exe");
    }
    public static Process CreateProcess(string exe, IEnumerable<string> args)
    {
        var start = new ProcessStartInfo(exe)
        {
            WorkingDirectory = Path.GetDirectoryName(exe)!,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var key in start.Environment.Keys.Where(key => key.StartsWith("LLAMA_", StringComparison.OrdinalIgnoreCase) ||
                 key.StartsWith("GGML_", StringComparison.OrdinalIgnoreCase)).ToArray())
            start.Environment.Remove(key);
        foreach (var arg in args) start.ArgumentList.Add(arg);
        return new Process { StartInfo = start };
    }

    public static void Stop(Process process)
    {
        try { if (!process.HasExited) { process.Kill(true); process.WaitForExit(3000); } }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) { }
    }

    private static int Port()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try { return ((IPEndPoint)listener.LocalEndpoint).Port; }
        finally { listener.Stop(); }
    }

    private static async Task<Worker> StartAsync(ModelFile model, RuntimePlan plan, CancellationToken cancel)
    {
        var exe = Exe(plan.Backend);
        if (!File.Exists(exe)) throw new UserError($"{plan.Backend} runtime is unavailable.");
        var port = Port();
        var key = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var args = new List<string>
        {
            "--model", model.Path!, "--host", "127.0.0.1", "--port", port.ToString(), "--no-webui",
            "--parallel", "1", "--ctx-size", plan.Context.ToString(), "--threads", plan.Threads.ToString(),
            "--threads-batch", plan.Threads.ToString(), "--batch-size", plan.Batch.ToString(), "--ubatch-size", Math.Min(plan.Batch, 256).ToString(),
            "--fit", "on", "--fit-target", plan.ReserveMiB.ToString(), "--fit-ctx", "512",
            "--flash-attn", "auto", "--device", plan.Device, "--offline"
        };
        if (plan.Backend == "cpu") args.AddRange(["--n-gpu-layers", "0"]);
        if (plan.Speculative) args.AddRange(["--spec-type", "ngram-simple"]);
        if (plan.Backend != "cpu" && plan.Device.Contains(',')) args.AddRange(["--split-mode", "layer"]);
        var process = CreateProcess(exe, args);
        process.StartInfo.Environment["LLAMA_API_KEY"] = key;
        var queue = new ConcurrentQueue<string>();
        var placement = new ConcurrentQueue<string>();
        void Capture(object sender, DataReceivedEventArgs eventArgs)
        {
            if (string.IsNullOrWhiteSpace(eventArgs.Data)) return;
            queue.Enqueue(eventArgs.Data);
            while (queue.Count > 60) queue.TryDequeue(out _);
            if (eventArgs.Data.Contains("offload", StringComparison.OrdinalIgnoreCase) ||
                eventArgs.Data.Contains("n_ctx_per_seq", StringComparison.Ordinal))
            {
                placement.Enqueue(eventArgs.Data);
                while (placement.Count > 32) placement.TryDequeue(out _);
            }
        }
        process.OutputDataReceived += Capture;
        process.ErrorDataReceived += Capture;
        var client = new HttpClient(new SocketsHttpHandler { UseProxy = false, ConnectTimeout = TimeSpan.FromSeconds(2) })
        {
            BaseAddress = new Uri($"http://127.0.0.1:{port}/"),
            Timeout = Timeout.InfiniteTimeSpan
        };
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key);
        var worker = new Worker(process, client, queue, placement);
        try
        {
            process.Start();
            ChildProcesses.Attach(process);
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            timeout.CancelAfter(TimeSpan.FromSeconds(100));
            while (!process.HasExited)
            {
                try
                {
                    using var tick = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
                    tick.CancelAfter(TimeSpan.FromSeconds(2));
                    using var status = await client.GetAsync("health", tick.Token);
                    if (status.IsSuccessStatusCode)
                    {
                        using var authorized = await client.GetAsync("v1/models", tick.Token);
                        if (authorized.IsSuccessStatusCode) return worker;
                    }
                }
                catch (HttpRequestException) { }
                catch (OperationCanceledException) when (!timeout.IsCancellationRequested) { }
                await Task.Delay(350, timeout.Token);
            }
            process.WaitForExit();
            throw new UserError($"The {plan.Backend} runtime exited. {WorkerReason(worker.Log)}");
        }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
        {
            worker.Dispose();
            throw new UserError($"The {plan.Backend} runtime timed out. Try a lighter model or a shorter conversation window.");
        }
        catch
        {
            worker.Dispose();
            throw;
        }
    }

    private static string WorkerReason(string log)
    {
        if (Regex.IsMatch(log, @"(?i)out of memory|failed to allocate|alloc.*failed|insufficient.*memory", RegexOptions.CultureInvariant))
            return "It ran out of available memory.";
        if (Regex.IsMatch(log, @"(?i)unknown model architecture|invalid magic|failed to load model"))
            return "The file may be damaged or use an unsupported model architecture.";
        if (Regex.IsMatch(log, @"(?i)driver|cuda error|vk_error"))
            return "The graphics driver could not initialize this model.";
        return "Try a smaller model or check the performance settings.";
    }

    private async Task<ActiveModel> LoadInternalAsync(ModelFile model, Preferences prefs, CancellationToken cancel)
    {
        if (model.Path is null || !File.Exists(model.Path)) throw new UserError("Install or import this model first.");
        var settings = (prefs.Backend, prefs.Devices, prefs.Performance, prefs.Context, prefs.PromptLookup);
        if (_worker is not null && !_worker.Process.HasExited && _selected?.Id == model.Id && _settings == settings && Active is not null)
            return Active;
        Clear();
        var hardware = await probe.ReadAsync(cancel);
        var plans = HardwareProbe.Plans(hardware, model, prefs);
        if (prefs.Backend == "auto" && prefs.Performance != "performance" && model.Bytes <= 950 * HardwareProbe.MiB &&
            string.IsNullOrEmpty(prefs.Devices) &&
            store.Get<BenchmarkRecord>("tuning:v1:" + model.Id) is { } measured &&
            measured.Hardware == Benchmark.Fingerprint(hardware))
        {
            var winner = measured.Samples.Where(sample => sample.Error is null && sample.TokensPerSecond > 0 &&
                plans.Any(plan => plan.Backend == sample.Backend && plan.Device == sample.Device))
                .OrderBy(sample => sample.FirstTokenSeconds + (prefs.Performance == "performance" ? 220 : 64) / sample.TokensPerSecond)
                .FirstOrDefault();
            if (winner is not null)
                plans = plans.OrderByDescending(plan => plan.Backend == winner.Backend && plan.Device == winner.Device).ToArray();
        }
        var fit = HardwareProbe.Estimate(model, hardware, true);
        if (fit.Tier == "blocked")
            throw new UserError("This PC currently has too little available memory for that model. Choose a smaller model or close other apps.");
        var reasons = new List<string>();
        foreach (var plan in plans)
        {
            cancel.ThrowIfCancellationRequested();
            if (plan.Backend == "cpu" && model.Bytes + 450 * HardwareProbe.MiB > hardware.Free) continue;
            emit("stage", new { text = reasons.Count == 0 ? "Loading model" : $"Recovering with {plan.Backend.ToUpperInvariant()}", backend = plan.Backend });
            try
            {
                var timer = Stopwatch.StartNew();
                _worker = await StartAsync(model, plan, cancel);
                _selected = model;
                _settings = settings;
                int actual = plan.Context;
                var match = Regex.Match(_worker.Placement, @"n_ctx_per_seq\s*=\s*(\d+)");
                if (match.Success && int.TryParse(match.Groups[1].Value, out int parsed) && parsed > 0) actual = parsed;
                var layers = Regex.Match(_worker.Placement, @"offloaded\s+(\d+)\s*/\s*(\d+)\s+layers", RegexOptions.IgnoreCase);
                Active = new(model.Id, model.Name, plan.Backend, plan.Device, actual, plan.Threads,
                    timer.Elapsed.TotalSeconds, reasons.Count > 0, reasons.LastOrDefault(),
                    layers.Success ? int.Parse(layers.Groups[1].Value) : null,
                    layers.Success ? int.Parse(layers.Groups[2].Value) : null);
                emit("active", Active);
                return Active;
            }
            catch (Exception e) when (e is UserError or HttpRequestException or System.ComponentModel.Win32Exception)
            {
                reasons.Add(e.Message);
                Clear();
            }
        }
        throw new UserError(reasons.LastOrDefault() ?? "There is too little free memory to start this model.");
    }

    private async Task<T> Exclusive<T>(Func<CancellationToken, Task<T>> work)
    {
        if (!await _gate.WaitAsync(0)) throw new UserError("The engine is busy. Stop the current task first.");
        using var cancel = new CancellationTokenSource();
        lock (_cancelLock) _current = cancel;
        try { return await work(cancel.Token); }
        finally
        {
            lock (_cancelLock) _current = null;
            _gate.Release();
        }
    }

    public Task<ActiveModel> LoadAsync(ModelFile model, Preferences prefs) =>
        Exclusive(cancel => LoadInternalAsync(model, prefs, cancel));

    public void Cancel()
    {
        lock (_cancelLock) _current?.Cancel();
    }

    public Task<bool> UnloadAsync(string? id = null) => Exclusive(_ =>
    {
        if (id is null || _selected?.Id == id) Clear();
        return Task.FromResult(true);
    });

    private void Clear()
    {
        _worker?.Dispose();
        _worker = null;
        _selected = null;
        Active = null;
    }

    public Task<Generation> SendAsync(ModelFile model, Preferences prefs, string system, Turn[] history, string input,
        Action<string> delta) => Exclusive(async cancel =>
    {
        var active = await LoadInternalAsync(model, prefs, cancel);
        bool wrote = false;
        void Write(string text)
        {
            wrote = true;
            delta(text);
        }
        try { return Last = await GenerateAsync(_worker!, active, prefs, system, history, input, Write, cancel); }
        catch (Exception e) when (!wrote && !cancel.IsCancellationRequested && e is HttpRequestException or IOException)
        {
            var retry = prefs with { Context = Math.Min(active.Context, 1024), Backend = active.Backend, Performance = "balanced" };
            Clear();
            emit("stage", new { text = "The engine stopped. Recovering with a lighter runtime." });
            active = await LoadInternalAsync(model, retry, cancel);
            return Last = await GenerateAsync(_worker!, active, retry, system, history, input, Write, cancel);
        }
    });

    private sealed record Message(string Role, string Content);
    private static readonly object Template = new { enable_thinking = false };

    private static async Task<Generation> GenerateAsync(Worker worker, ActiveModel active, Preferences prefs, string system,
        Turn[] history, string input, Action<string> delta, CancellationToken cancel)
    {
        using var bounded = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        var watch = Stopwatch.StartNew();
        bounded.CancelAfter(TimeSpan.FromMinutes(12));
        cancel = bounded.Token;
        int max = Math.Clamp(Math.Min(prefs.MaxTokens, active.Context / 2), 32, 8192);
        var messages = new List<Message> { new("system", system) };
        messages.AddRange(history.TakeLast(80).Select(turn => new Message(turn.Role, turn.Text)));
        messages.Add(new("user", input));
        while (true)
        {
            int tokens = await PromptCountAsync(worker, messages, cancel);
            if (tokens + max + 12 <= active.Context) break;
            if (messages.Count <= 2)
            {
                max = active.Context - tokens - 12;
                if (max < 32) throw new UserError("That message exceeds this model's conversation window. Shorten it or increase the context in Settings.");
                break;
            }
            messages.RemoveRange(1, Math.Min(2, messages.Count - 2));
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, "v1/chat/completions")
        {
            Content = JsonContent.Create(new
            {
                messages, stream = true, stream_options = new { include_usage = true },
                max_tokens = max, temperature = Math.Clamp(prefs.Temperature, 0, 2),
                chat_template_kwargs = Template, timings_per_token = true, cache_prompt = true
            }, options: Json.Web)
        };
        using var response = await worker.Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel);
        if (!response.IsSuccessStatusCode)
        {
            if ((int)response.StatusCode >= 500) throw new HttpRequestException("The inference worker could not generate a reply.");
            throw new UserError("The model could not use the current chat inputs. Try a shorter conversation or another model.");
        }
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(cancel));
        var answer = new StringBuilder();
        var chunks = new StringBuilder();
        long lastUpdate = 0;
        double promptRate = 0, outputRate = 0, first = 0;
        int generated = 0, promptTokens = 0;
        bool done = false;
        while (await reader.ReadLineAsync(cancel) is { } line)
        {
            if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;
            string data = line[5..].Trim();
            if (data == "[DONE]") { done = true; break; }
            using var item = JsonDocument.Parse(data);
            var root = item.RootElement;
            if (root.TryGetProperty("error", out _)) throw new IOException("The model stopped mid-reply.");
            if (root.TryGetProperty("usage", out var usage) && usage.ValueKind == JsonValueKind.Object)
            {
                generated = (int)Number(usage, "completion_tokens", generated);
                promptTokens = (int)Number(usage, "prompt_tokens", promptTokens);
            }
            if (root.TryGetProperty("timings", out var timing) && timing.ValueKind == JsonValueKind.Object)
            {
                outputRate = Number(timing, "predicted_per_second", outputRate);
                promptRate = Number(timing, "prompt_per_second", promptRate);
                generated = Math.Max(generated, (int)Number(timing, "predicted_n", 0));
                promptTokens = Math.Max(promptTokens, (int)Number(timing, "prompt_n", 0));
            }
            if (!root.TryGetProperty("choices", out var choices) || choices.GetArrayLength() == 0) continue;
            if (!choices[0].TryGetProperty("delta", out var value) || !value.TryGetProperty("content", out var content)
                || content.ValueKind != JsonValueKind.String || content.GetString() is not { Length: > 0 } chunk) continue;
            if (first == 0) first = watch.Elapsed.TotalSeconds;
            answer.Append(chunk);
            chunks.Append(chunk);
            if (lastUpdate == 0 || watch.ElapsedMilliseconds - lastUpdate >= 55)
            {
                delta(chunks.ToString());
                chunks.Clear();
                lastUpdate = Math.Max(1, watch.ElapsedMilliseconds);
            }
        }
        if (chunks.Length > 0) delta(chunks.ToString());
        if (!done) throw new IOException("The model connection closed unexpectedly.");
        if (answer.Length == 0) throw new UserError("The model returned no visible reply. Try another prompt or increase the reply length.");
        if (outputRate <= 0 && generated > 0 && watch.Elapsed.TotalSeconds > first)
            outputRate = generated / Math.Max(0.01, watch.Elapsed.TotalSeconds - first);
        return new(answer.ToString(), outputRate, promptRate, generated, promptTokens, first, watch.Elapsed.TotalSeconds);
    }

    private static double Number(JsonElement row, string name, double fallback) =>
        row.TryGetProperty(name, out var value) && value.TryGetDouble(out var number) && double.IsFinite(number) ? number : fallback;

    private static async Task<int> PromptCountAsync(Worker worker, List<Message> messages, CancellationToken cancel)
    {
        using var template = await worker.Client.PostAsJsonAsync("apply-template",
            new { messages, chat_template_kwargs = Template }, Json.Web, cancel);
        if (!template.IsSuccessStatusCode) return messages.Sum(message => message.Content.Length + 12);
        using var formatted = await JsonDocument.ParseAsync(await template.Content.ReadAsStreamAsync(cancel), cancellationToken: cancel);
        if (!formatted.RootElement.TryGetProperty("prompt", out var prompt)) return messages.Sum(message => message.Content.Length + 12);
        using var tokens = await worker.Client.PostAsJsonAsync("tokenize",
            new { content = prompt.GetString(), add_special = true, parse_special = true }, Json.Web, cancel);
        tokens.EnsureSuccessStatusCode();
        using var result = await JsonDocument.ParseAsync(await tokens.Content.ReadAsStreamAsync(cancel), cancellationToken: cancel);
        return result.RootElement.GetProperty("tokens").GetArrayLength();
    }

    public void Dispose()
    {
        Cancel();
        Clear();
    }
}
