using System.Text.Json;
using System.Text.Json.Serialization;

namespace HereSprint;

internal static class Json
{
    public static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
}

internal sealed record ModelFile(string Id, string Name, string Label, string Repository, string Revision,
    string File, long Bytes, string? Hash, string License, string Kind, string? Path = null)
{
    public bool Installed => Path is not null && System.IO.File.Exists(Path);
}

internal sealed record Device(string Id, string Name, long Total, long Free);
internal sealed record Hardware(string Cpu, int Logical, int Threads, long Total, long Free, long DiskFree,
    Device[] Vulkan, Device[] Cuda, string[] Adapters);
internal sealed record Fit(string Tier, string Reason, int Context, long EstimatedRam);
internal sealed record Job(string Id, ModelFile Model, string Status, long Received, long Total,
    double Speed = 0, string? Error = null);
internal sealed record Chat(string Id, string Title, string? Model, string? Profile, long Updated, string? Workspace = null);
internal sealed record Turn(long Id, string Role, string Text, ReplyStats? Stats = null, string? Reasoning = null);
internal sealed record Preset(string Id, string Name, string Prompt, string Kind,
    string Description = "", string Greeting = "", bool RecallChats = true, string? AvatarUrl = null, string? AvatarKey = null,
    string? Gender = null, int? Age = null, string? Pronouns = null, string? Background = null, string? SpeakingStyle = null);
internal sealed record CharacterNote(long Id, string Text);
internal sealed record CharacterCheckpoint(string Chat, long Through, string[] Facts, Turn[] Excerpts);
internal sealed record RepositoryHit(string Id, DateTimeOffset? Updated, long Downloads, long Trending,
    bool Community, bool Gated, string? Task, string? Revision = null);
internal sealed record RuntimePlan(string Backend, string Device, int Context, int Threads, int Batch, bool LowMemory,
    int ReserveMiB = 800, bool Speculative = false);
internal sealed record ActiveModel(string Id, string Name, string Backend, string Device, int Context, int Threads,
    double LoadSeconds, bool Recovered, string? Detail, int? GpuLayers, int? ModelLayers,
    int Batch = 0, bool PromptLookup = false, string? Profile = null);
internal sealed record Generation(string Text, double TokensPerSecond, double PromptPerSecond, int Tokens, int PromptTokens,
    double FirstTokenSeconds, double ElapsedSeconds = 0, string? FinishReason = null, string? Reasoning = null,
    int Context = 0, int TokenBudget = 0);
internal sealed record ReplyStats(double TokensPerSecond, double PromptPerSecond, int Tokens, int PromptTokens,
    double FirstTokenSeconds, double ElapsedSeconds, string? Backend, int? GpuLayers, int? ModelLayers, string? Device,
    string? FinishReason = null, int Context = 0, int TokenBudget = 0)
{
    public bool CanContinue => FinishReason == "length" || (FinishReason is null && Tokens == 512);
}
internal sealed record Preferences(string Theme = "dark", string Performance = "balanced", string Backend = "auto",
    bool ReducedMotion = false, int Context = 0, double Temperature = 0.7, int MaxTokens = 0, bool UseMemory = true,
    string Devices = "", bool PromptLookup = false, string ReasoningEffort = "medium")
{
    public const int MaxReplyTokens = 65536;
    public const int MaxContextTokens = 131072;
}

internal sealed class UserError(string message) : Exception(message);
