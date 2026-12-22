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
        public int Context { get; set; }
        public int TrainedContext { get; set; }
        public string[] ReasoningLevels { get; set; } = [];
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
    private (string Backend, string Devices, string Performance, int Context, int ReplyTarget, bool PromptLookup)? _settings;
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
            "--fit", "on", "--fit-target", plan.ReserveMiB.ToString(), "--fit-ctx",
            plan.Context.ToString(),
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
                eventArgs.Data.Contains("n_ctx_per_seq", StringComparison.Ordinal) ||
                eventArgs.Data.Contains("n_ctx_slot", StringComparison.Ordinal))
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
                        if (authorized.IsSuccessStatusCode)
                        {
                            using var info = JsonDocument.Parse(await authorized.Content.ReadAsStringAsync(tick.Token));
                            if (info.RootElement.TryGetProperty("data", out var models) && models.GetArrayLength() > 0 &&
                                models[0].TryGetProperty("meta", out var meta))
                                worker.TrainedContext = (int)Number(meta, "n_ctx_train", 0);
                            using var properties = await client.GetAsync("props", tick.Token);
                            if (properties.IsSuccessStatusCode)
                            {
                                using var props = JsonDocument.Parse(await properties.Content.ReadAsStringAsync(tick.Token));
                                if (props.RootElement.TryGetProperty("default_generation_settings", out var defaults))
                                    worker.Context = (int)Number(defaults, "n_ctx", 0);
                                if (props.RootElement.TryGetProperty("chat_template_caps", out var caps) &&
                                    caps.ValueKind == JsonValueKind.Object &&
                                    caps.TryGetProperty("reasoning_effort_levels", out var levels) && levels.ValueKind == JsonValueKind.Array)
                                    worker.ReasoningLevels = levels.EnumerateArray()
                                        .Where(level => level.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(level.GetString()))
                                        .Select(level => level.GetString()!).ToArray();
                            }
                            if (worker.Context <= 0)
                            {
                                var match = Regex.Match(worker.Placement, @"(?:n_ctx_slot|n_ctx_per_seq)\s*=\s*(\d+)");
                                if (match.Success) worker.Context = int.Parse(match.Groups[1].Value);
                            }
                            if (worker.Context <= 0) throw new UserError("The runtime did not report its active context window.");
                            return worker;
                        }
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
        var settings = (prefs.Backend, prefs.Devices, prefs.Performance, prefs.Context,
            prefs.Context == 0 ? prefs.MaxTokens : 0, prefs.PromptLookup);
        if (_worker is not null && !_worker.Process.HasExited && _selected?.Id == model.Id && _settings == settings && Active is not null)
            return Active;
        Clear();
        var hardware = await probe.ReadAsync(cancel);
        var plans = HardwareProbe.Plans(hardware, model, prefs);
        if (plans.Length == 0)
            throw new UserError("The selected compute backend or graphics devices are unavailable. Check the driver or choose Automatic.");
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
        var attempts = new List<RuntimePlan>(plans);
        for (int index = 0; index < attempts.Count; index++)
        {
            var plan = attempts[index];
            cancel.ThrowIfCancellationRequested();
            if (plan.Backend == "cpu" && model.Bytes + 450 * HardwareProbe.MiB > hardware.Free) continue;
            emit("stage", new { text = reasons.Count == 0 ? "Loading model" : $"Recovering with {plan.Backend.ToUpperInvariant()}", backend = plan.Backend });
            try
            {
                var timer = Stopwatch.StartNew();
                _worker = await StartAsync(model, plan, cancel);
                if (_worker.ReasoningLevels.Length > 0)
                    store.Put("reasoning-levels:" + model.Id, _worker.ReasoningLevels);
                _selected = model;
                _settings = settings;
                int actual = _worker.Context;
                if (_worker.TrainedContext is > 0 and var trained && actual > trained)
                {
                    if (prefs.Context > 0)
                        throw new UserError($"This model supports {trained:N0} context tokens. Settings requested {prefs.Context:N0}.");
                    if (plan.Context == trained)
                        throw new UserError($"The runtime exceeded the model's {trained:N0}-token context limit.");
                    attempts.Insert(index + 1, plan with { Context = trained });
                    reasons.Add($"Adjusted to the model's {trained:N0}-token context limit.");
                    Clear();
                    continue;
                }
                if (prefs.Context > 0 && actual != prefs.Context)
                    throw new UserError($"The runtime loaded {actual:N0} context tokens. Settings requested {prefs.Context:N0}.");
                var layers = Regex.Match(_worker.Placement, @"offloaded\s+(\d+)\s*/\s*(\d+)\s+layers", RegexOptions.IgnoreCase);
                Active = new(model.Id, model.Name, plan.Backend, plan.Device, actual, plan.Threads,
                    timer.Elapsed.TotalSeconds, reasons.Count > 0, reasons.LastOrDefault(),
                    layers.Success ? int.Parse(layers.Groups[1].Value) : null,
                    layers.Success ? int.Parse(layers.Groups[2].Value) : null,
                    plan.Batch, plan.Speculative, prefs.Performance);
                emit("active", Active);
                return Active;
            }
            catch (Exception e) when (e is UserError or HttpRequestException or System.ComponentModel.Win32Exception)
            {
                reasons.Add(e.Message);
                Clear();
            }
        }
        string message = reasons.LastOrDefault() ?? "There is too little free memory to start this model.";
        if (prefs.Context > 0) message = $"Could not load the requested {prefs.Context:N0}-token context. " + message;
        throw new UserError(message);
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
        Action<string> delta, bool json = false, string? partialReply = null, Action<string>? reasoningDelta = null) => Exclusive(async cancel =>
    {
        var active = await LoadInternalAsync(model, prefs, cancel);
        bool wrote = false;
        var reasoning = new StringBuilder();
        void Think(string text)
        {
            reasoning.Append(text);
            reasoningDelta?.Invoke(text);
        }
        void Write(string text)
        {
            wrote = true;
            delta(text);
        }
        async Task<Generation> Generate(ActiveModel loaded, Preferences settings)
        {
            try
            {
                return await GenerateAsync(_worker!, loaded, settings, system, history, input, Write, cancel, json,
                    reasoningBudget: json || partialReply is not null ? 0 : ReasoningBudget(settings.ReasoningEffort, input), partialReply, Think);
            }
            catch (Exception error) when ((error is EmptyReply or ReasoningLimit) && !wrote && !cancel.IsCancellationRequested)
            {
                emit("stage", new { text = partialReply is not null ? "Checking a new continuation." :
                    "Switching the model to a direct answer." });
                try
                {
                    return await GenerateAsync(_worker!, loaded, settings, system, history, input, Write, cancel, json,
                        reasoningBudget: json ? 48 : 0, partialReply, Think);
                }
                catch (Exception retryError) when (retryError is EmptyReply or ReasoningLimit)
                {
                    throw new UserError(partialReply is not null
                        ? "The model did not return a usable continuation. Your original reply is still saved."
                        : $"The model could not produce an answer with its {loaded.Context:N0}-token context. Try a shorter task or a model that can load a larger context on this PC.");
                }
            }
        }
        try { return Last = (await Generate(active, prefs)) with { Reasoning = reasoning.Length > 0 ? reasoning.ToString() : null }; }
        catch (Exception e) when (!wrote && !cancel.IsCancellationRequested && e is HttpRequestException or IOException)
        {
            var retry = prefs with { Context = prefs.Context, MaxTokens = prefs.Context == 0 ? Math.Min(prefs.MaxTokens, 1024) : prefs.MaxTokens,
                Backend = active.Backend, Performance = "eco" };
            Clear();
            emit("stage", new { text = "The engine stopped. Recovering with a lighter runtime." });
            active = await LoadInternalAsync(model, retry, cancel);
            return Last = (await Generate(active, retry)) with { Reasoning = reasoning.Length > 0 ? reasoning.ToString() : null };
        }
    });

    private sealed record Message(string Role, string Content);
    private sealed class EmptyReply : Exception;
    private sealed class ReasoningLimit : Exception;
    private static readonly object QuietTemplate = new { enable_thinking = false };

    private static async Task<Generation> GenerateAsync(Worker worker, ActiveModel active, Preferences prefs, string system,
        Turn[] history, string input, Action<string> delta, CancellationToken cancel, bool json, int? reasoningBudget,
        string? partialReply, Action<string> reasoningDelta)
    {
        using var bounded = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        var watch = Stopwatch.StartNew();
        bounded.CancelAfter(TimeSpan.FromMinutes(json ? 12 : 45));
        cancel = bounded.Token;
        int requested = prefs.MaxTokens == 0
            ? Math.Clamp(active.Context * 3 / 4, 32, Preferences.MaxReplyTokens)
            : Math.Clamp(prefs.MaxTokens, 32, Preferences.MaxReplyTokens);
        bool continuing = partialReply is not null;
        var continuation = continuing ? new MarkdownContinuation(partialReply!) : null;
        int reserve = Math.Min(requested, Math.Max(active.Context / 2, active.Context - 2048));
        int max;
        var messages = new List<Message> { new("system", system) };
        messages.AddRange(history.TakeLast(80).Select(turn => new Message(turn.Role, turn.Text)));
        messages.Add(new("user", input));
        if (continuation is not null)
        {
            messages.Add(new("assistant", continuation.Prefix));
            messages.Add(new("user", continuation.Instructions));
        }
        int pinned = continuing ? 4 : 2;
        while (true)
        {
            int tokens = await PromptCountAsync(worker, messages, cancel, json || continuing);
            int free = active.Context - tokens - 12;
            if (free >= reserve || messages.Count <= pinned)
            {
                if (continuing && free < reserve && messages[^2].Content.Length > 120)
                {
                    // Keep the ending of the reply in context while preserving the full original in storage.
                    var tail = messages[^2].Content;
                    int keep = Math.Max(120, tail.Length * 2 / 3);
                    int start = tail.Length - keep;
                    if (char.IsLowSurrogate(tail[start])) start++;
                    messages[^2] = new("assistant", tail[start..]);
                    continue;
                }
                max = Math.Min(free, requested);
                if (max < 32) throw new UserError("That message exceeds this model's conversation window. Shorten it or increase the context in Settings.");
                break;
            }
            messages.RemoveRange(1, Math.Min(2, messages.Count - pinned));
        }

        bool direct = reasoningBudget == 0 && !json && !continuing;
        bool noThinking = json || continuing || direct;
        if (reasoningBudget > 0) reasoningBudget = Math.Min(reasoningBudget.Value, Math.Max(12, max * 2 / 3));
        if (direct)
            messages[0] = new("system", system.TrimEnd() + "\nGive the final answer directly. Do not include analysis or planning in the reply.");
        var payload = ChatInput(messages, noThinking);
        payload["reasoning_format"] = "deepseek";
        payload["stream"] = true;
        payload["stream_options"] = new { include_usage = true };
        payload["max_tokens"] = max;
        payload["temperature"] = Math.Clamp(prefs.Temperature, 0, 2);
        payload["timings_per_token"] = true;
        payload["cache_prompt"] = true;
        if (continuing)
            payload["response_format"] = new { type = "json_object", schema = new
            {
                type = "object", properties = new { text = new { type = "string" } }, required = new[] { "text" },
                additionalProperties = false
            } };
        else if (json) payload["response_format"] = new { type = "json_object" };
        if (reasoningBudget is { } budget) payload["reasoning_budget_tokens"] = budget;
        string? effort = noThinking
            ? (worker.ReasoningLevels.Length > 0 ? PreferredReasoningEffort(worker.ReasoningLevels, null, true) : "none")
            : PreferredReasoningEffort(worker.ReasoningLevels, prefs.ReasoningEffort, direct);
        if (effort is not null) payload["reasoning_effort"] = effort;
        using var request = new HttpRequestMessage(HttpMethod.Post, "v1/chat/completions")
        {
            Content = JsonContent.Create(payload, options: Json.Web)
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
        var thoughtChunks = new StringBuilder();
        var reasoningWatch = new StringBuilder();
        int lastChecked = 0;
        long lastUpdate = 0;
        long lastThought = 0;
        double promptRate = 0, outputRate = 0, first = 0;
        int generated = 0, promptTokens = 0;
        string? finishReason = null;
        bool done = false;
        var channels = new ReplyChannels(chunk =>
        {
            if (first == 0) first = watch.Elapsed.TotalSeconds;
            answer.Append(chunk);
            if (continuing) return;
            chunks.Append(chunk);
            if (lastUpdate != 0 && watch.ElapsedMilliseconds - lastUpdate < 55) return;
            delta(chunks.ToString());
            chunks.Clear();
            lastUpdate = Math.Max(1, watch.ElapsedMilliseconds);
        }, chunk =>
        {
            if (answer.Length == 0)
            {
                reasoningWatch.Append(chunk);
                int charLimit = Math.Max(1600, (reasoningBudget ?? 1024) * 16);
                if (reasoningWatch.Length >= charLimit) throw new ReasoningLimit();
                if (reasoningWatch.Length - lastChecked >= 64)
                {
                    lastChecked = reasoningWatch.Length;
                    if (RepeatingReasoning(reasoningWatch.ToString())) throw new ReasoningLimit();
                }
            }
            thoughtChunks.Append(chunk);
            if (lastThought != 0 && watch.ElapsedMilliseconds - lastThought < 55) return;
            reasoningDelta(thoughtChunks.ToString());
            thoughtChunks.Clear();
            lastThought = Math.Max(1, watch.ElapsedMilliseconds);
        });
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
            if (choices[0].TryGetProperty("finish_reason", out var reason) && reason.ValueKind == JsonValueKind.String)
                finishReason = reason.GetString();
            if (!choices[0].TryGetProperty("delta", out var value)) continue;
            if ((value.TryGetProperty("reasoning_content", out var thought) || value.TryGetProperty("reasoning", out thought))
                && thought.ValueKind == JsonValueKind.String && thought.GetString() is { Length: > 0 } note)
                channels.Reasoning(note);
            if (value.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.String &&
                content.GetString() is { Length: > 0 } chunk) channels.Content(chunk);
        }
        channels.Finish();
        if (thoughtChunks.Length > 0) reasoningDelta(thoughtChunks.ToString());
        if (chunks.Length > 0) delta(chunks.ToString());
        if (!done) throw new IOException("The model connection closed unexpectedly.");
        finishReason ??= generated >= max ? "length" : "stop";
        string? result = answer.ToString();
        if (continuation is not null)
            result = MarkdownContinuation.Decode(result, finishReason == "length") is { } decoded
                ? continuation.ValidatedText(decoded) : null;
        if (string.IsNullOrWhiteSpace(result)) throw new EmptyReply();
        if (outputRate <= 0 && generated > 0 && watch.Elapsed.TotalSeconds > first)
            outputRate = generated / Math.Max(0.01, watch.Elapsed.TotalSeconds - first);
        return new(result, outputRate, promptRate, generated, promptTokens, first, watch.Elapsed.TotalSeconds,
            finishReason, Context: active.Context, TokenBudget: max);
    }

    private static double Number(JsonElement row, string name, double fallback) =>
        row.TryGetProperty(name, out var value) && value.TryGetDouble(out var number) && double.IsFinite(number) ? number : fallback;

    internal static bool RepeatingReasoning(string text)
    {
        var span = text.AsSpan();
        for (int size = 48; size <= Math.Min(680, span.Length / 2); size++)
            if (span[^size..].SequenceEqual(span.Slice(span.Length - size * 2, size))) return true;
        return false;
    }

    internal static int ReasoningBudget(string? effort, string input = "")
    {
        var (lower, upper) = effort?.ToLowerInvariant() switch
        {
            "none" or "off" => (0, 0),
            "minimal" => (128, 384),
            "low" => (384, 1024),
            "high" => (2048, 5120),
            "xhigh" or "max" => (2560, 6144),
            _ => (1024, 3072)
        };
        int complexity = Math.Min(1200, input.Length);
        if (Regex.IsMatch(input, @"\b(?:compare|explain|analyze|research|design|plan|derive|review|evaluate)\b", RegexOptions.IgnoreCase))
            complexity = Math.Min(1200, complexity + 430);
        return lower + (upper - lower) * complexity / 1200;
    }

    internal static string? PreferredReasoningEffort(IReadOnlyList<string> levels, string? requested, bool direct)
    {
        if (levels.Count == 0) return direct ? "none" : null;
        if (direct)
        {
            if (levels.Any(level => level.Equals("none", StringComparison.OrdinalIgnoreCase))) return "none";
            foreach (var fallback in new[] { "minimal", "low" })
                if (levels.Any(level => level.Equals(fallback, StringComparison.OrdinalIgnoreCase))) return fallback;
            return levels[0];
        }
        if (!string.IsNullOrWhiteSpace(requested) && !requested.Equals("auto", StringComparison.OrdinalIgnoreCase))
        {
            string? match = levels.FirstOrDefault(level => level.Equals(requested.Trim(), StringComparison.OrdinalIgnoreCase));
            if (match is not null) return match.ToLowerInvariant();
        }
        if (levels.Any(level => level.Equals("medium", StringComparison.OrdinalIgnoreCase))) return "medium";
        return levels[0];
    }

    private static Dictionary<string, object> ChatInput(List<Message> messages, bool noThinking)
    {
        var input = new Dictionary<string, object> { ["messages"] = messages };
        if (noThinking) input["chat_template_kwargs"] = QuietTemplate;
        return input;
    }

    private static async Task<int> PromptCountAsync(Worker worker, List<Message> messages, CancellationToken cancel, bool json)
    {
        using var template = await worker.Client.PostAsJsonAsync("apply-template",
            ChatInput(messages, json), Json.Web, cancel);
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
