using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace HereSprint;

internal sealed class Catalog
{
    public static readonly HttpClient Public = new() { Timeout = TimeSpan.FromSeconds(35) };
    private const string Hub = "https://huggingface.co";
    private static readonly Regex Repository = new(@"^[a-zA-Z0-9][a-zA-Z0-9_.-]{0,95}/[a-zA-Z0-9][a-zA-Z0-9_.-]{0,95}$");
    private static readonly Regex Revision = new(@"^[a-fA-F0-9]{40}$");
    private static readonly Regex Quant = new(@"(?i)(?:^|[._-])(IQ[1-4]_[A-Z0-9]+|Q[2-8]_[A-Z0-9_]+|BF16|F16)(?=\.gguf$)");
    private static readonly Regex ModelId = new(@"^[a-f0-9]{24}$");

    public static readonly ModelFile[] Curated =
    [
        Make("Qwen 3.5 0.8B", "Fast start", "unsloth/Qwen3.5-0.8B-GGUF", "6ab461498e2023f6e3c1baea90a8f0fe38ab64d0", "Qwen3.5-0.8B-Q4_K_M.gguf", 532517120,
            "bd258782e35f7f458f8aced1adc053e6e92e89bc735ba3be89d38a06121dc517", "apache-2.0", "standard"),
        Make("Qwen 3.5 4B", "Everyday chat", "unsloth/Qwen3.5-4B-GGUF", "e87f176479d0855a907a41277aca2f8ee7a09523", "Qwen3.5-4B-Q4_K_M.gguf", 2740937888,
            "00fe7986ff5f6b463e62455821146049db6f9313603938a70800d1fb69ef11a4", "apache-2.0", "standard"),
        Make("Qwen 3.5 9B", "Higher quality", "unsloth/Qwen3.5-9B-GGUF", "3885219b6810b007914f3a7950a8d1b469d598a5", "Qwen3.5-9B-Q4_K_M.gguf", 5680522464,
            "03b74727a860a56338e042c4420bb3f04b2fec5734175f4cb9fa853daf52b7e8", "apache-2.0", "standard"),
        Make("Huihui Qwen 3.5 4B", "Community uncensored", "mradermacher/Huihui-Qwen3.5-4B-abliterated-GGUF",
            "9d3aebb998fcf084086a3d1c60c31035fcfbf8e1", "Huihui-Qwen3.5-4B-abliterated.Q4_K_M.gguf", 2707514688,
            "423f10b6ec2d99c3378143d7cd3b80eb4887b3ed92103103ac59173b404f4f7c", "apache-2.0", "community"),
        Make("Gemma 4 E4B", "General assistant", "unsloth/gemma-4-E4B-it-GGUF", "bfc15c382204943c3a8fff0c750b94ae2364d7a3", "gemma-4-E4B-it-Q4_K_M.gguf", 4977171584,
            "85a896a047553e842f25297ee5b031d64ff30147d9c4af17b1e4b394cd1fab87", "apache-2.0", "standard")
    ];

    static Catalog()
    {
        Public.DefaultRequestHeaders.UserAgent.ParseAdd("HereSprint/0.1");
    }

    public static async Task<object[]> DiscoverAsync(string search, string sort, CancellationToken cancel)
    {
        var order = sort == "trending" ? "trendingScore" : sort == "downloads" ? "downloads" : "lastModified";
        var url = $"{Hub}/api/models?filter=gguf&limit=30&sort={order}&direction=-1&search={Uri.EscapeDataString(search.Trim())}";
        using var data = await GetAsync(url, cancel);
        return data.RootElement.EnumerateArray()
            .Where(row => row.TryGetProperty("id", out var id) && Repository.IsMatch(id.GetString() ?? ""))
            .Select(row => (object)new
            {
                id = row.GetProperty("id").GetString(),
                updated = row.TryGetProperty("lastModified", out var date) ? date.GetString() : null,
                downloads = row.TryGetProperty("downloads", out var count) && count.TryGetInt32(out var number) ? number : 0,
                community = IsCommunity(row.GetProperty("id").GetString() ?? "")
            }).ToArray();
    }

    public static async Task<ModelFile[]> ResolveAsync(string repository, CancellationToken cancel)
    {
        repository = repository.Trim().TrimEnd('/');
        if (repository.StartsWith(Hub + "/", StringComparison.OrdinalIgnoreCase))
            repository = repository[(Hub.Length + 1)..];
        if (!Repository.IsMatch(repository)) throw new UserError("Enter a Hugging Face model link or publisher/model name.");
        var encoded = SegmentPath(repository);
        using var info = await GetAsync($"{Hub}/api/models/{encoded}", cancel);
        var root = info.RootElement;
        if (root.TryGetProperty("gated", out var gated) && gated.ValueKind is JsonValueKind.True or JsonValueKind.String)
            throw new UserError("This repository requires access. Download an approved GGUF file directly from Hugging Face and import it.");
        var revision = root.GetProperty("sha").GetString();
        if (revision is null || !Revision.IsMatch(revision)) throw new UserError("This repository has no downloadable revision.");
        var license = root.TryGetProperty("cardData", out var card) && card.ValueKind == JsonValueKind.Object &&
            card.TryGetProperty("license", out var label) && label.ValueKind == JsonValueKind.String ? label.GetString()! : "See model card";
        using var tree = await GetAsync($"{Hub}/api/models/{encoded}/tree/{revision}?recursive=true", cancel);
        var files = new List<ModelFile>();
        foreach (var item in tree.RootElement.EnumerateArray())
        {
            if (!item.TryGetProperty("path", out var path) || path.GetString() is not { } name || !IsModelFile(name) ||
                !item.TryGetProperty("size", out var bytes) || !bytes.TryGetInt64(out long size) || size <= 0)
                continue;
            string? hash = item.TryGetProperty("lfs", out var lfs) && lfs.ValueKind == JsonValueKind.Object &&
                lfs.TryGetProperty("oid", out var oid) ? oid.GetString() : null;
            if (hash is null || hash.Length != 64 || !hash.All(Uri.IsHexDigit)) continue;
            var quant = Quant.Match(name).Groups[1].Value;
            files.Add(Make(repository.Split('/')[1], string.IsNullOrEmpty(quant) ? "GGUF" : quant,
                repository, revision, name, size, hash, license, IsCommunity(repository) ? "community" : "standard"));
        }
        if (files.Count == 0) throw new UserError("This repository has no verifiable, single-file GGUF model. Try another model or import a local GGUF.");
        return files.OrderBy(file => file.Label.Equals("Q4_K_M", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(file => file.Bytes).Take(35).ToArray();
    }

    public static string Url(ModelFile model)
    {
        if (!Repository.IsMatch(model.Repository) || !Revision.IsMatch(model.Revision) || !IsModelFile(model.File)
            || !ModelId.IsMatch(model.Id) || model.Hash is null || model.Hash.Length != 64 || !model.Hash.All(Uri.IsHexDigit))
            throw new UserError("The model source is invalid. Refresh its files and try again.");
        return $"{Hub}/{SegmentPath(model.Repository)}/resolve/{model.Revision}/{SegmentPath(model.File)}?download=true";
    }

    private static bool IsModelFile(string file) => file.Length < 420 && file.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase)
        && file.Split('/').All(segment => segment is not ("" or "." or "..") && !segment.Contains('\\'))
        && !Regex.IsMatch(Path.GetFileName(file), @"(?i)(?:mmproj|projector|\d{5}-of-\d{5}|embed|rerank)");
    private static string SegmentPath(string path) => string.Join('/', path.Split('/').Select(Uri.EscapeDataString));
    private static bool IsCommunity(string name) => Regex.IsMatch(name, "abliterat|uncensor|heretic|dolphin", RegexOptions.IgnoreCase);

    private static ModelFile Make(string name, string label, string repo, string revision, string file, long bytes,
        string? hash, string license, string kind) => new((hash ?? Guid.NewGuid().ToString("N"))[..24], name, label, repo, revision,
        file, bytes, hash, license, kind);

    private static async Task<JsonDocument> GetAsync(string url, CancellationToken cancel)
    {
        using var response = await Public.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancel);
        if (response.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden)
            throw new UserError("This model is private, gated, or unavailable. Choose a public model or import an approved GGUF file.");
        if ((int)response.StatusCode == 429) throw new UserError("Hugging Face is rate-limiting requests. Try again in a moment.");
        if (!response.IsSuccessStatusCode) throw new UserError("The model catalog could not answer. Refresh or try a different repository.");
        return await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(cancel), cancellationToken: cancel);
    }
}
