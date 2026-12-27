using System.Text.Json;
using System.Text.Json.Serialization;

namespace YunBox.Core.Models;

/// <summary><c>git yunbox types list --json</c> report.</summary>
public sealed record AssetTypesReport(
    [property: JsonPropertyName("schemaVersion")] int SchemaVersion,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("categories")] IReadOnlyList<AssetCategory> Categories,
    [property: JsonPropertyName("presets")] IReadOnlyList<AssetPreset> Presets,
    [property: JsonPropertyName("plainFiles")] IReadOnlyList<PlainAssetFile> PlainFiles)
{
    public bool IsApplied(AssetPreset preset) =>
        preset.Categories.All(id => Categories.FirstOrDefault(c => c.Id == id)?.State == "lfs");

    [JsonIgnore]
    public IReadOnlyList<PlainFileGroup> PlainFileGroups
    {
        get
        {
            string[] order = ["case", "not-renormalized", "no-rule"];
            var groups = new List<PlainFileGroup>();
            foreach (var reason in order)
            {
                var files = PlainFiles.Where(f => f.Reason == reason).ToList();
                if (files.Count == 0) continue;
                var parts = Categories
                    .Select(c => new PlainFilePart(c, files.Where(f => f.Category == c.Id).ToList()))
                    .Where(p => p.Files.Count > 0)
                    .ToList();
                groups.Add(new PlainFileGroup(reason, parts));
            }
            return groups;
        }
    }

    public static string? TitleOfCategory(string id) => id switch
    {
        "texture" => Strings.Get("贴图和图片", "Textures & Images"),
        "source" => Strings.Get("设计源文件", "Design Sources"),
        "model" => Strings.Get("模型和动画", "Models & Animation"),
        "audio" => Strings.Get("音频", "Audio"),
        "video" => Strings.Get("视频", "Video"),
        "font" => Strings.Get("字体", "Fonts"),
        "archive" => Strings.Get("压缩包", "Archives"),
        _ => null,
    };

    private sealed record Envelope(
        [property: JsonPropertyName("schemaVersion")] int SchemaVersion,
        [property: JsonPropertyName("status")] string Status,
        [property: JsonPropertyName("error")] FailurePayload? Error);

    private sealed record FailurePayload([property: JsonPropertyName("message")] string Message);

    public static AssetTypesReport Decode(byte[] data, int exitCode)
    {
        Envelope? envelope;
        try { envelope = JsonSerializer.Deserialize<Envelope>(data, JsonDefaults.Options); }
        catch { throw new InspectionFailureException(InspectionFailureKind.InvalidReport); }

        if (envelope is null || envelope.SchemaVersion != 1)
            throw new InspectionFailureException(InspectionFailureKind.InvalidReport);

        if (envelope.Status == "error")
            throw new InspectionFailureException(
                InspectionFailureKind.Cli,
                envelope.Error?.Message ?? Strings.Get("无法读取素材类型。", "Could not read asset types."));

        if (exitCode != 0 || envelope.Status != "ok")
            throw new InspectionFailureException(InspectionFailureKind.InvalidReport);

        return JsonSerializer.Deserialize<AssetTypesReport>(data, JsonDefaults.Options)
            ?? throw new InspectionFailureException(InspectionFailureKind.InvalidReport);
    }
}

public sealed record AssetExtension(
    [property: JsonPropertyName("extension")] string Extension,
    [property: JsonPropertyName("pattern")] string Pattern,
    [property: JsonPropertyName("lfs")] bool Lfs,
    [property: JsonPropertyName("managed")] bool Managed,
    [property: JsonPropertyName("files")] int Files,
    [property: JsonPropertyName("lfsFiles")] int LfsFiles);

public sealed record AssetCategory(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("label")] string Label,
    [property: JsonPropertyName("state")] string State,
    [property: JsonPropertyName("extensions")] IReadOnlyList<AssetExtension> Extensions)
{
    [JsonIgnore] public string Title => AssetTypesReport.TitleOfCategory(Id) ?? Label;
    [JsonIgnore] public int Files => Extensions.Sum(e => e.Files);
    [JsonIgnore] public int LfsFiles => Extensions.Sum(e => e.LfsFiles);
    [JsonIgnore] public int TrackedCount => Extensions.Count(e => e.Lfs);
    [JsonIgnore] public bool HasManagedRules => Extensions.Any(e => e.Managed);
    [JsonIgnore] public int OtherRuleCount => Extensions.Count(e => e.Lfs && !e.Managed);
}

public sealed record AssetPreset(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("label")] string Label,
    [property: JsonPropertyName("categories")] IReadOnlyList<string> Categories)
{
    [JsonIgnore]
    public string Title => Id switch
    {
        "game" => Strings.Get("游戏项目（不含压缩包）", "Game Project (no archives)"),
        "design" => Strings.Get("设计稿", "Design Files"),
        "media" => Strings.Get("图片和音视频", "Images & Media"),
        "all" => Strings.Get("全部类型", "All Types"),
        _ => Label,
    };
}

public sealed record PlainAssetFile(
    [property: JsonPropertyName("path")] string Path,
    [property: JsonPropertyName("category")] string Category,
    [property: JsonPropertyName("extension")] string Extension,
    [property: JsonPropertyName("reason")] string Reason);

public sealed record PlainFilePart(AssetCategory Category, IReadOnlyList<PlainAssetFile> Files);

public sealed record PlainFileGroup(string Reason, IReadOnlyList<PlainFilePart> Parts)
{
    public int Count => Parts.Sum(p => p.Files.Count);
}
