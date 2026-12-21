namespace HereSprint;

internal static class Recommendations
{
    public static async Task<ModelFile[]> RecentAsync(Hardware hardware, CancellationToken cancel)
    {
        var gpu = hardware.Cuda.Concat(hardware.Vulkan).Where(device => !HardwareProbe.IsShared(device))
            .Select(device => device.Free).DefaultIfEmpty(0).Max();
        var budget = hardware.Free + gpu / 2;
        string size = budget < 4 * HardwareProbe.GiB ? "1B" : budget < 8 * HardwareProbe.GiB ? "3B" :
            budget < 14 * HardwareProbe.GiB ? "4B" : budget < 24 * HardwareProbe.GiB ? "8B" : "14B";
        var groups = await Task.WhenAll(
            Catalog.DiscoverAsync(size, "recent", "standard", 18, cancel),
            Catalog.DiscoverAsync(size, "recent", "community", 18, cancel));
        var results = await Task.WhenAll(groups.Select(group => ChooseAsync(group, hardware, cancel)));
        return results.SelectMany(group => group).DistinctBy(model => model.Id).ToArray();
    }

    private static async Task<ModelFile[]> ChooseAsync(RepositoryHit[] hits, Hardware hardware, CancellationToken cancel)
    {
        var candidates = hits.Where(hit => !hit.Gated && hit.Task is null or "text-generation" or "image-text-to-text" &&
            !System.Text.RegularExpressions.Regex.IsMatch(hit.Id, @"draft|dflash|embed|rerank|mtp.gguf", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            .Take(8).ToArray();
        var chosen = new List<ModelFile>();
        foreach (var batch in candidates.Chunk(4))
        {
            var files = await Task.WhenAll(batch.Select(hit => BestFileAsync(hit, hardware, cancel)));
            chosen.AddRange(files.OfType<ModelFile>());
            if (chosen.Count >= 2) break;
        }
        return chosen.Take(2).ToArray();
    }

    private static async Task<ModelFile?> BestFileAsync(RepositoryHit hit, Hardware hardware, CancellationToken cancel)
    {
        try
        {
            var files = await Catalog.ResolveAsync(hit.Id, cancel);
            return files.Where(file => HardwareProbe.Estimate(file, hardware).Tier is "excellent" or "cpu" or "hybrid")
                .Where(file => file.Label.StartsWith("Q4", StringComparison.OrdinalIgnoreCase) ||
                    file.Label.StartsWith("IQ4", StringComparison.OrdinalIgnoreCase) ||
                    file.Label.StartsWith("Q3", StringComparison.OrdinalIgnoreCase) ||
                    file.Label.StartsWith("IQ3", StringComparison.OrdinalIgnoreCase))
                .OrderBy(file => file.Label.Equals("Q4_K_M", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                .ThenBy(file => file.Bytes).FirstOrDefault();
        }
        catch (UserError) { return null; }
        catch (HttpRequestException) { return null; }
    }
}
