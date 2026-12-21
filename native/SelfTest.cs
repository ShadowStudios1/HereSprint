using System.Text.Json;

namespace HereSprint;

internal static class SelfTest
{
    public static async Task RunAsync(string models, string report)
    {
        var records = new List<object>();
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(report))!);
        void Save() => File.WriteAllText(report, JsonSerializer.Serialize(records, new JsonSerializerOptions(Json.Web) { WriteIndented = true }));
        try
        {
            var root = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(report))!, "selftest-data");
            var store = new Storage(root);
            var hardwareProbe = new HardwareProbe(models);
            using var engine = new Inference(hardwareProbe, store, (stage, data) =>
            {
                if (stage is "stage" or "active") { records.Add(new { stage, data }); Save(); }
            });
            var hw = await hardwareProbe.ReadAsync();
            records.Add(new { hardware = hw });
            Save();
            store.Remember("The test includes a durable workspace.");
            if (!store.Recall("workspace").Any()) throw new InvalidOperationException("FTS lookup failed.");
            var requested = Catalog.Curated.Where(model => File.Exists(Path.Combine(models, model.File))).ToArray();
            if (requested.Length == 0) throw new InvalidOperationException("No benchmark models were provided.");
            foreach (var fixture in requested)
            {
                var model = fixture with { Path = Path.GetFullPath(Path.Combine(models, fixture.File)) };
                Downloads.ValidateGguf(model.Path);
                store.SaveModel(model);
                var results = await Benchmark.RunAsync(engine, hardwareProbe, store, model, (_, _) => { });
                records.Add(new { model = model.Name, results });
                Save();
                var active = await engine.LoadAsync(model, store.Prefs with { Context = 1536 });
                var result = await engine.SendAsync(model, store.Prefs with { Context = 1536, MaxTokens = 48, Temperature = 0 },
                    "Answer directly.", [], "What is 2 plus 2? Answer in one sentence.", _ => { });
                var chat = store.Create();
                store.Commit(chat.Id, model.Id, "What is 2 plus 2?", result.Text,
                    new ReplyStats(result.TokensPerSecond, result.PromptPerSecond, result.Tokens, result.PromptTokens,
                        result.FirstTokenSeconds, result.ElapsedSeconds, active.Backend, active.GpuLayers, active.ModelLayers, active.Device));
                var reopened = new Storage(root);
                var saved = reopened.History(chat.Id);
                if (saved.LastOrDefault()?.Stats is not { Tokens: > 0, ElapsedSeconds: > 0 })
                    throw new InvalidOperationException("Reply timing was not persisted.");
                if (saved.Length != 2 || reopened.History(reopened.Branch(chat.Id, saved[0].Id).Id).Length != 1)
                    throw new InvalidOperationException("Chat persistence or branching failed.");
                records.Add(new { model = model.Name, active, result, persisted = true, branched = true });
                if (hw.Vulkan.Length > 0 || hw.Cuda.Length > 0)
                {
                    var accelerated = store.Prefs with { Context = 1536, Performance = "performance", MaxTokens = 64, Temperature = 0 };
                    var acceleratedRun = await engine.SendAsync(model, accelerated, "Answer directly.", [],
                        "List the first five prime numbers as a Markdown bullet list.", _ => { });
                    records.Add(new { model = model.Name, profile = "performance", engine.Active, result = acceleratedRun });
                }
                Save();
                await engine.UnloadAsync();
            }
            records.Add(new { completed = true });
            Save();
        }
        catch (Exception exception)
        {
            records.Add(new { error = exception.ToString() });
            Save();
            Environment.ExitCode = 1;
        }
    }
}
