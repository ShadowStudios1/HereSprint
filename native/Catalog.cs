using System.Text.Json;
using System.Text.RegularExpressions;

namespace HereSprint;

internal sealed class Catalog
{
    public static readonly HttpClient Public = new() { Timeout = TimeSpan.FromSeconds(35) };
    private const string Hub = "https://huggingface.co";
    private static readonly Regex Repository = new(@"^[a-zA-Z0-9][a-zA-Z0-9_.-]{0,95}/[a-zA-Z0-9][a-zA-Z0-9_.-]{0,95}$");
    private static readonly Regex Revision = new(@"^[a-fA-F0-9]{40}$");
    private static readonly Regex Quant = new(@"(?i)(?:^|[._-])((?:(?:TQ|IQ|Q|MXFP)[1-8](?:_[A-Z0-9]+)*)|BF16|F16|F32)(?=\.gguf$)");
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
        Public.DefaultRequestHeaders.UserAgent.ParseAdd("HereSprint/0.2");
    }

    public static async Task<RepositoryHit[]> DiscoverAsync(string search, string sort, string kind, int limit, CancellationToken cancel)
    {
        var order = sort == "trending" ? "trendingScore" : sort == "downloads" ? "downloads" : "lastModified";
        if (search.Contains('/') && TryRepository(search) is { } exact)
        {
            using var single = await GetAsync($"{Hub}/api/models/{SegmentPath(exact)}", cancel);
            var hit = ReadHit(single.RootElement);
            return hit is not null && MatchesKind(hit, kind) ? [hit] : [];
        }
        var fetchLimit = kind == "standard" ? Math.Min(limit * 2, 180) : limit;
        var url = $"{Hub}/api/models?filter=gguf&limit={fetchLimit}&sort={order}&direction=-1&search={Uri.EscapeDataString(search.Trim())}";
        foreach (var field in new[] { "downloads", "trendingScore", "lastModified", "gated", "tags", "pipeline_tag", "sha" })
            url += $"&expand%5B%5D={field}";
        if (kind == "community")
        {
            var lists = await Task.WhenAll(ReadHitsAsync(url + "&filter=uncensored", cancel),
                ReadHitsAsync(url + "&filter=abliterated", cancel));
            var merged = lists.SelectMany(list => list).DistinctBy(hit => hit.Id, StringComparer.OrdinalIgnoreCase);
            return (order switch
            {
                "downloads" => merged.OrderByDescending(hit => hit.Downloads),
                "trendingScore" => merged.OrderByDescending(hit => hit.Trending),
                _ => merged.OrderByDescending(hit => hit.Updated)
            }).Take(limit).ToArray();
        }
        return (await ReadHitsAsync(url, cancel)).Where(hit => MatchesKind(hit, kind)).Take(limit).ToArray();
    }

    private static bool MatchesKind(RepositoryHit hit, string kind) => kind switch
    {
        "standard" => !hit.Community,
        "community" => hit.Community,
        _ => true
    };

    private static async Task<RepositoryHit[]> ReadHitsAsync(string url, CancellationToken cancel)
    {
        using var data = await GetAsync(url, cancel);
        return data.RootElement.EnumerateArray().Select(ReadHit).OfType<RepositoryHit>().ToArray();
    }

    private static RepositoryHit? ReadHit(JsonElement row)
    {
        if (!row.TryGetProperty("id", out var key) || key.ValueKind != JsonValueKind.String ||
            key.GetString() is not { } id || !Repository.IsMatch(id))
            return null;
        return new(id,
            row.TryGetProperty("lastModified", out var date) && date.ValueKind == JsonValueKind.String &&
            date.TryGetDateTimeOffset(out var updated) ? updated : null,
            ReadCount(row, "downloads"), ReadCount(row, "trendingScore"), IsCommunity(id, row), IsGated(row),
            row.TryGetProperty("pipeline_tag", out var task) && task.ValueKind == JsonValueKind.String ? task.GetString() : null,
            row.TryGetProperty("sha", out var sha) && sha.ValueKind == JsonValueKind.String ? sha.GetString() : null);
    }

    private static long ReadCount(JsonElement row, string field) =>
        row.TryGetProperty(field, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var count) ? count : 0;

    private static bool IsGated(JsonElement row) =>
        row.TryGetProperty("gated", out var gated) && gated.ValueKind is JsonValueKind.True or JsonValueKind.String;

    public static async Task<ModelFile[]> ResolveAsync(string repository, CancellationToken cancel)
    {
        repository = TryRepository(repository) ?? throw new UserError("Enter a Hugging Face model link or publisher/model name.");
        var encoded = SegmentPath(repository);
        using var info = await GetAsync($"{Hub}/api/models/{encoded}", cancel);
        var root = info.RootElement;
        if (IsGated(root))
            throw new UserError("This repository requires access. Download an approved GGUF file directly from Hugging Face and import it.");
        var revision = root.GetProperty("sha").GetString();
        if (revision is null || !Revision.IsMatch(revision)) throw new UserError("This repository has no downloadable revision.");
        var license = root.TryGetProperty("cardData", out var card) && card.ValueKind == JsonValueKind.Object &&
            card.TryGetProperty("license", out var label) && label.ValueKind == JsonValueKind.String ? label.GetString()! : "See model card";
        var files = await ResolveFilesAsync(repository, revision, license, IsCommunity(repository, root), cancel);
        if (files.Length == 0) throw new UserError("This repository has no verifiable, single-file GGUF model. Try another model or import a local GGUF.");
        return files;
    }

    internal static Task<ModelFile[]> SearchFilesAsync(RepositoryHit hit, CancellationToken cancel) =>
        hit.Revision is { } revision && Revision.IsMatch(revision)
            ? ResolveFilesAsync(hit.Id, revision, "See model card", hit.Community, cancel)
            : ResolveAsync(hit.Id, cancel);

    private static async Task<ModelFile[]> ResolveFilesAsync(string repository, string revision, string license,
        bool community, CancellationToken cancel)
    {
        using var tree = await GetAsync($"{Hub}/api/models/{SegmentPath(repository)}/tree/{revision}?recursive=true", cancel);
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
                repository, revision, name, size, hash, license, community ? "community" : "standard"));
        }
        return files.OrderBy(file => file.Label.Equals("Q4_K_M", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(file => file.Bytes).DistinctBy(file => file.Id).ToArray();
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

    public static string? TryRepository(string value)
    {
        value = value.Trim().TrimEnd('/');
        if (value.StartsWith("huggingface.co/", StringComparison.OrdinalIgnoreCase)) value = "https://" + value;
        if (Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http")
        {
            if (!uri.IsDefaultPort || !uri.Host.Equals("huggingface.co", StringComparison.OrdinalIgnoreCase) ||
                !string.IsNullOrEmpty(uri.UserInfo)) return null;
            value = string.Join('/', uri.AbsolutePath.Trim('/').Split('/').Take(2));
        }
        return Repository.IsMatch(value) ? value : null;
    }

    private static bool IsCommunity(string id, JsonElement row)
    {
        if (Regex.IsMatch(id.Split('/')[1], @"abliterat|uncensor|heretic", RegexOptions.IgnoreCase)) return true;
        return row.TryGetProperty("tags", out var tags) && tags.ValueKind == JsonValueKind.Array &&
            tags.EnumerateArray().Any(tag => tag.ValueKind == JsonValueKind.String &&
                tag.GetString() is "uncensored" or "abliterated" or "abliteration" or "heretic");
    }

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
