using System.Text.Json;

namespace HereSprint;

internal static class FeatureTest
{
    public static async Task RunAsync(string report)
    {
        var results = new List<object>();
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(report))!);
        try
        {
            var listing = await Catalog.DiscoverAsync("", "trending", "all", 12, default);
            Require(listing.Length > 0, "The live catalog did not load.");
            var community = await Catalog.DiscoverAsync("Qwen3.5-4B", "downloads", "community", 12, default);
            Require(community.Length > 0 && community.All(item => item.Community), "Uncensored discovery did not filter results.");
            var files = await Catalog.ResolveAsync("https://huggingface.co/unsloth/Qwen3.5-0.8B-GGUF/tree/main", default);
            Require(files.Any(file => file.Label == "Q4_K_M" && file.Bytes > 0 && file.Hash?.Length == 64),
                "No verified Q4 variant was returned.");
            results.Add(new { liveResults = listing.Length, uncensoredResults = community.Length,
                variants = files.Length, sample = files.First(file => file.Label == "Q4_K_M").File });
        }
        catch (Exception error) { results.Add(new { catalogError = error.ToString() }); Environment.ExitCode = 1; }
        try
        {
            var folder = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(report))!, "characters-" + Guid.NewGuid().ToString("N"));
            var store = new Storage(folder);
            var a = new Preset("a", "Ada", "An archivist", "character", Greeting: "The archives are open.");
            var b = new Preset("b", "Jo", "A gardener", "character");
            store.SavePreset(a);
            store.SavePreset(b);
            var oldA = store.Create("a");
            var oldB = store.Create("b");
            Require(store.History(oldA.Id).Single().Text == a.Greeting, "Character greeting missing.");
            store.Commit(oldA.Id, "local", "My parrot is named Emerald.", "I'll remember Emerald.");
            store.Commit(oldB.Id, "local", "My parrot is named Ruby.", "I'll remember Ruby.");
            store.RememberCharacter("a", "I like lime tea.");
            store.RememberCharacter("b", "I like mint tea.");
            store = new Storage(folder);
            var fresh = store.Create("a");
            var context = CharacterContext.Build(store, a, fresh, "What is my parrot named?", true);
            Require(context.Contains("Emerald") && context.Contains("lime tea") &&
                !context.Contains("Ruby") && !context.Contains("mint tea"), "Memory failed to persist or crossed character boundaries.");
            Require(!CharacterContext.Build(store, a with { RecallChats = false }, fresh, "What is my parrot named?", true)
                .Contains("Emerald"), "Prior chats were used despite the character setting.");
            store.DeleteChat(oldA.Id);
            Require(!CharacterContext.Build(store, a, fresh, "What is my parrot named?", true).Contains("Emerald"),
                "Deleted chat remained available for recall.");
            Require(store.CharacterNotes("b").Single().Text == "I like mint tea.", "The other character's memory was modified.");
            results.Add(new { characterGreeting = true, reopenedMemory = true, isolatedMemory = true, memoryOptOut = true, deletionIndex = true });
        }
        catch (Exception error) { results.Add(new { characterError = error.ToString() }); Environment.ExitCode = 1; }
        await File.WriteAllTextAsync(report, JsonSerializer.Serialize(results, new JsonSerializerOptions(Json.Web) { WriteIndented = true }));
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
