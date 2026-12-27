using System.Text.Json;
using System.Text.Json.Serialization;

namespace YunBox.Core.Models;

public sealed record HookStatus(
    [property: JsonPropertyName("version")] int Version,
    [property: JsonPropertyName("repository")] bool Repository,
    [property: JsonPropertyName("hook")] string Hook,
    [property: JsonPropertyName("scope")] string? Scope,
    [property: JsonPropertyName("confirm")] bool Confirm,
    [property: JsonPropertyName("confirmAlways")] bool? ConfirmAlways,
    [property: JsonPropertyName("globalInstalled")] bool GlobalInstalled,
    [property: JsonPropertyName("customPath")] bool CustomPath,
    [property: JsonPropertyName("node")] string Node,
    [property: JsonPropertyName("nodeReady")] bool NodeReady,
    [property: JsonPropertyName("git")] ToolStatus Git,
    [property: JsonPropertyName("lfs")] ToolStatus Lfs,
    [property: JsonPropertyName("ready")] bool Ready,
    [property: JsonPropertyName("compatibility")] CompatibilityStatus? Compatibility)
{
    [JsonIgnore] public bool IsProtected => Repository && Hook == "inspect";
    [JsonIgnore] public bool NeedsCompatibility => Repository && !IsProtected && Compatibility?.Registered != true && CustomPath;
    [JsonIgnore] public bool IsOverridden => Compatibility?.State == "overridden";

    public static HookStatus Decode(byte[] data, int exitCode)
    {
        if (exitCode != 0)
            throw new InspectionFailureException(InspectionFailureKind.InvalidReport);
        var report = JsonSerializer.Deserialize<HookStatus>(data, JsonDefaults.Options);
        if (report is null || report.Version != 1)
            throw new InspectionFailureException(InspectionFailureKind.InvalidReport);
        return report;
    }
}

public sealed record ToolStatus(
    [property: JsonPropertyName("found")] bool Found,
    [property: JsonPropertyName("version")] string? Version,
    [property: JsonPropertyName("reason")] string? Reason);

public sealed record CompatibilityStatus(
    [property: JsonPropertyName("registered")] bool Registered,
    [property: JsonPropertyName("state")] string State,
    [property: JsonPropertyName("originalPath")] string? OriginalPath,
    [property: JsonPropertyName("missing")] string? Missing);

public sealed record HookCoverage(int Protected, int Pending, int Overridden, int Unprotected, int Unavailable)
{
    public static HookCoverage Compute(IReadOnlyList<HookStatus> statuses, int unavailable) =>
        new(
            Protected: statuses.Count(s => s.IsProtected),
            Pending: statuses.Count(s => s.NeedsCompatibility),
            Overridden: statuses.Count(s => !s.IsProtected && s.IsOverridden),
            Unprotected: statuses.Count(s => s.Repository && !s.IsProtected && !s.NeedsCompatibility && !s.IsOverridden),
            Unavailable: unavailable + statuses.Count(s => !s.Repository));
}
