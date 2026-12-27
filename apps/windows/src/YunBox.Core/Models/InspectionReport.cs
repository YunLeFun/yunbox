using System.Text.Json;
using System.Text.Json.Serialization;

namespace YunBox.Core.Models;

/// <summary>The CLI's versioned JSON contract for <c>yunbox inspect --push --json</c>.</summary>
public sealed record InspectionReport(
    [property: JsonPropertyName("schemaVersion")] int SchemaVersion,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("limits")] InspectionLimits Limits,
    [property: JsonPropertyName("warnings")] IReadOnlyList<string> Warnings,
    [property: JsonPropertyName("changes")] IReadOnlyList<InspectionChange>? Changes,
    [property: JsonPropertyName("git")] GitSummary Git,
    [property: JsonPropertyName("lfs")] LfsSummary Lfs)
{
    public InspectionChange? ChangeFor(FileRow row) => ChangeFor(row, ChangesByPath());

    public Dictionary<string, InspectionChange?> ChangeIndex()
    {
        var byPath = ChangesByPath();
        var index = new Dictionary<string, InspectionChange?>(StringComparer.Ordinal);
        foreach (var row in Files)
            index[row.Id] = ChangeFor(row, byPath);
        return index;
    }

    private Dictionary<string, InspectionChange> ChangesByPath()
    {
        var map = new Dictionary<string, InspectionChange>(StringComparer.Ordinal);
        if (Changes is null) return map;
        foreach (var change in Changes)
            map.TryAdd(change.Path, change);
        return map;
    }

    private static InspectionChange? ChangeFor(FileRow row, Dictionary<string, InspectionChange> byPath)
    {
        InspectionChange? fallback = null;
        foreach (var path in row.Object.Paths)
        {
            if (!byPath.TryGetValue(path, out var candidate)) continue;
            if (candidate.AfterOid == row.Object.Oid) return candidate;
            fallback ??= candidate;
        }
        return fallback;
    }

    [JsonIgnore]
    public IReadOnlyList<FileRow> Files =>
        Git.Files.Select(f => new FileRow(FileKind.Git, f))
            .Concat(Lfs.Files.Select(f => new FileRow(FileKind.Lfs, f)))
            .OrderByDescending(r => r.Object.Bytes)
            .ThenBy(r => r.Id, StringComparer.Ordinal)
            .ToList();
}

public sealed record InspectionLimits(
    [property: JsonPropertyName("gitBytes")] long GitBytes,
    [property: JsonPropertyName("lfsBytes")] long LfsBytes,
    [property: JsonPropertyName("fileBytes")] long FileBytes);

public sealed record GitSummary(
    [property: JsonPropertyName("packBytes")] long PackBytes,
    [property: JsonPropertyName("packComplete")] bool PackComplete,
    [property: JsonPropertyName("packCapBytes")] long PackCapBytes,
    [property: JsonPropertyName("exceedsLimit")] bool ExceedsLimit,
    [property: JsonPropertyName("blobBytes")] long BlobBytes,
    [property: JsonPropertyName("blobCount")] int BlobCount,
    [property: JsonPropertyName("pointerBytes")] long PointerBytes,
    [property: JsonPropertyName("files")] IReadOnlyList<ContentObject> Files);

public sealed record LfsSummary(
    [property: JsonPropertyName("candidateBytes")] long CandidateBytes,
    [property: JsonPropertyName("candidateCount")] int CandidateCount,
    [property: JsonPropertyName("remoteChecked")] bool RemoteChecked,
    [property: JsonPropertyName("remoteStorage")] string? RemoteStorage,
    [property: JsonPropertyName("uploadBytes")] long? UploadBytes,
    [property: JsonPropertyName("exceedsLimit")] bool ExceedsLimit,
    [property: JsonPropertyName("files")] IReadOnlyList<ContentObject> Files)
{
    [JsonIgnore]
    public int RemoteCount => Files.Count(f => f.OnRemote == true);

    [JsonIgnore]
    public string RemoteStorageName => RemoteStorage ?? "COS";
}

public sealed record InspectionChange(
    [property: JsonPropertyName("path")] string Path,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("storage")] string Storage,
    [property: JsonPropertyName("beforeBytes")] long? BeforeBytes,
    [property: JsonPropertyName("afterBytes")] long? AfterBytes,
    [property: JsonPropertyName("beforeOid")] string? BeforeOid,
    [property: JsonPropertyName("afterOid")] string? AfterOid,
    [property: JsonPropertyName("versions")] int Versions,
    [property: JsonPropertyName("pushBytes")] long PushBytes,
    [property: JsonPropertyName("exceedsFileLimit")] bool ExceedsFileLimit)
{
    [JsonIgnore]
    public string StatusLabel => Status switch
    {
        "added" => Strings.Get("新增", "Added"),
        "modified" => Strings.Get("修改", "Modified"),
        "deleted" => Strings.Get("删除", "Deleted"),
        "transient" => Strings.Get("临时", "Transient"),
        _ => Status,
    };
}

public sealed record ContentObject(
    [property: JsonPropertyName("oid")] string Oid,
    [property: JsonPropertyName("bytes")] long Bytes,
    [property: JsonPropertyName("paths")] IReadOnlyList<string> Paths,
    [property: JsonPropertyName("exceedsFileLimit")] bool ExceedsFileLimit,
    [property: JsonPropertyName("onRemote")] bool? OnRemote);

public enum FileKind
{
    Git,
    Lfs,
}

public static class FileKindExtensions
{
    public static string Label(this FileKind kind) => kind == FileKind.Lfs ? "LFS" : "Git";
}

public sealed record FileRow(FileKind Kind, ContentObject Object)
{
    public string Id => $"{Kind.Label()}:{Object.Oid}";

    public string DisplayPath =>
        Object.Paths.Count > 0
            ? Object.Paths[0]
            : Strings.Get(
                $"路径未知 · {Object.Oid[..Math.Min(12, Object.Oid.Length)]}",
                $"Unknown path · {Object.Oid[..Math.Min(12, Object.Oid.Length)]}");

    public bool Matches(string query) =>
        string.IsNullOrEmpty(query)
        || Object.Oid.Contains(query, StringComparison.OrdinalIgnoreCase)
        || Object.Paths.Any(p => p.Contains(query, StringComparison.OrdinalIgnoreCase));
}

public sealed record InspectionResult(InspectionReport Report, byte[] Json)
{
    private sealed record Envelope(
        [property: JsonPropertyName("schemaVersion")] int SchemaVersion,
        [property: JsonPropertyName("status")] string Status,
        [property: JsonPropertyName("error")] FailurePayload? Error);

    private sealed record FailurePayload([property: JsonPropertyName("message")] string Message);

    /// <summary>Exit code 1 represents a valid over-budget report, not a process failure.</summary>
    public static InspectionResult Decode(byte[] data, int exitCode)
    {
        Envelope? envelope;
        try
        {
            envelope = JsonSerializer.Deserialize<Envelope>(data, JsonDefaults.Options);
        }
        catch
        {
            throw new InspectionFailureException(InspectionFailureKind.InvalidReport);
        }

        if (envelope is null || envelope.SchemaVersion != 1)
            throw new InspectionFailureException(InspectionFailureKind.InvalidReport);

        if (envelope.Status == "error")
        {
            throw new InspectionFailureException(
                InspectionFailureKind.Cli,
                envelope.Error?.Message ?? Strings.Get(
                    "检查失败，请确认所选目录是已有提交的 Git 仓库。",
                    "Inspection failed. Make sure the selected folder is a Git repository with commits."));
        }

        var validExit = (exitCode == 0 && envelope.Status == "ok") || (exitCode == 1 && envelope.Status == "exceeded");
        if (!validExit)
            throw new InspectionFailureException(InspectionFailureKind.InvalidReport);

        InspectionReport? report;
        try
        {
            report = JsonSerializer.Deserialize<InspectionReport>(data, JsonDefaults.Options);
        }
        catch
        {
            throw new InspectionFailureException(InspectionFailureKind.InvalidReport);
        }

        if (report is null)
            throw new InspectionFailureException(InspectionFailureKind.InvalidReport);

        return new InspectionResult(report, data);
    }
}

public enum InspectionFailureKind
{
    InvalidReport,
    MissingNode,
    MissingCli,
    TimedOut,
    OutputTooLarge,
    Cli,
}

public sealed class InspectionFailureException : Exception
{
    public InspectionFailureKind Kind { get; }

    public InspectionFailureException(InspectionFailureKind kind, string? message = null)
        : base(message ?? DefaultMessage(kind))
    {
        Kind = kind;
    }

    private static string DefaultMessage(InspectionFailureKind kind) => kind switch
    {
        InspectionFailureKind.InvalidReport => Strings.Get(
            "无法读取检查报告。请重新构建 YunBox 客户端，确认 CLI 接口版本兼容。",
            "Could not read the inspection report. Rebuild the YunBox client to verify CLI compatibility."),
        InspectionFailureKind.MissingNode => Strings.Get(
            "没有找到 Node.js。请在设置中选择 Node.js 可执行文件，然后重试。",
            "Node.js was not found. Select a node.exe executable in Settings and try again."),
        InspectionFailureKind.MissingCli => Strings.Get(
            "应用内缺少检查组件，请使用构建脚本重新安装 YunBox。",
            "The bundled inspection CLI is missing. Rebuild YunBox using the build script."),
        InspectionFailureKind.TimedOut => Strings.Get(
            "检查超过 120 秒，已停止。可先 fetch 补齐历史，或在终端用 --base 缩小范围。",
            "Inspection exceeded 120 seconds and was stopped. Run git fetch first or narrow the range with --base."),
        InspectionFailureKind.OutputTooLarge => Strings.Get(
            "报告超过 64 MiB，请在终端用 --base 缩小检查范围。",
            "The report exceeded 64 MiB. Narrow the range in a terminal with --base."),
        _ => Strings.Get("检查失败。", "Inspection failed."),
    };
}

public static class ByteFormatter
{
    private static readonly string[] Units = ["B", "KiB", "MiB", "GiB", "TiB", "PiB", "EiB"];

    public static string Format(long bytes)
    {
        if (bytes < 0) return $"-{Format(bytes == long.MinValue ? long.MaxValue : -bytes)}";
        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < Units.Length - 1)
        {
            value /= 1024;
            unit++;
        }
        return $"{value:0.##} {Units[unit]}";
    }
}

public static class JsonDefaults
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = false,
        ReadCommentHandling = JsonCommentHandling.Skip,
    };

    public static readonly JsonSerializerOptions PrettyOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };
}
