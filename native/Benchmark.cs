namespace HereSprint;

internal sealed record BenchmarkSample(string Backend, string Device, int Context, double TokensPerSecond, double PromptPerSecond,
    double FirstTokenSeconds, double LoadSeconds, int OutputTokens, string? Error);
internal sealed record BenchmarkRecord(string Hardware, BenchmarkSample[] Samples);

internal static class Benchmark
{
    public static string Fingerprint(Hardware hardware) => $"{hardware.Cpu}|{hardware.Logical}|" +
        string.Join('|', hardware.Vulkan.Concat(hardware.Cuda).Select(device => device.Id + ":" + device.Name));

    public static async Task<BenchmarkSample[]> RunAsync(Inference engine, HardwareProbe probe, Storage store,
        ModelFile model, Action<string, object> emit)
    {
        var hardware = await probe.ReadAsync();
        var modes = new List<string>();
        if (model.Bytes + 450 * HardwareProbe.MiB < hardware.Free) modes.Add("cpu");
        if (hardware.Vulkan.Length > 0) modes.Add("vulkan");
        if (hardware.Cuda.Length > 0) modes.Add("cuda");
        var results = new List<BenchmarkSample>();
        foreach (string backend in modes)
        {
            emit("stage", new { text = $"Measuring {backend.ToUpperInvariant()} on this PC." });
            try
            {
                await engine.UnloadAsync();
                var settings = store.Prefs with { Backend = backend, Context = 1536, Temperature = 0, MaxTokens = 96, Devices = "" };
                var active = await engine.LoadAsync(model, settings);
                if (active.Backend != backend) throw new UserError($"The engine recovered using {active.Backend.ToUpperInvariant()}.");
                const string prompt = "Give a numbered list of twenty practical ways to organize a small workspace, with one short sentence per item.";
                var result = await engine.SendAsync(model, settings, "Respond directly in English.", [], prompt, _ => { });
                results.Add(new(backend, active.Device, active.Context, result.TokensPerSecond, result.PromptPerSecond,
                    result.FirstTokenSeconds, active.LoadSeconds, result.Tokens, null));
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                results.Add(new(backend, "", 0, 0, 0, 0, 0, 0, e.Message));
            }
        }
        await engine.UnloadAsync();
        emit("active", new { idle = true });
        var measurements = results.ToArray();
        store.Put("tuning:v1:" + model.Id, new BenchmarkRecord(Fingerprint(hardware), measurements));
        return measurements;
    }
}
