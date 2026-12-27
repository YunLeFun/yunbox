using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using YunBox.Core.Models;

namespace YunBox.Core.Services;

public sealed record CachedInspection(InspectionResult Result, DateTimeOffset CheckedAt);

/// <summary>SHA-256 keyed on-disk cache storing raw CLI inspection JSON per repository.</summary>
public sealed class InspectionCache
{
    private sealed record CacheMetadata(int Version, string Path, DateTimeOffset CheckedAt, int ExitCode);

    public string DirectoryPath { get; }

    public InspectionCache(string directoryPath)
    {
        DirectoryPath = directoryPath;
    }

    public static InspectionCache Standard()
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return new InspectionCache(Path.Combine(localAppData, "YunBox", "InspectionCache"));
    }

    public CachedInspection? Load(string path)
    {
        var (metaPath, reportPath) = FilesFor(path);
        if (!File.Exists(metaPath) || !File.Exists(reportPath)) return null;
        try
        {
            var meta = JsonSerializer.Deserialize<CacheMetadata>(File.ReadAllBytes(metaPath), JsonDefaults.PrettyOptions);
            if (meta is null || meta.Version != 1 || !PathsEqual(meta.Path, path)) return null;
            var reportBytes = File.ReadAllBytes(reportPath);
            var result = InspectionResult.Decode(reportBytes, meta.ExitCode);
            return new CachedInspection(result, meta.CheckedAt);
        }
        catch
        {
            return null;
        }
    }

    public void Store(InspectionResult result, string path, DateTimeOffset checkedAt)
    {
        Directory.CreateDirectory(DirectoryPath);
        var (metaPath, reportPath) = FilesFor(path);
        var exitCode = result.Report.Status == "exceeded" ? 1 : 0;
        AtomicWrite(reportPath, result.Json);
        var metaBytes = JsonSerializer.SerializeToUtf8Bytes(new CacheMetadata(1, path, checkedAt, exitCode), JsonDefaults.PrettyOptions);
        AtomicWrite(metaPath, metaBytes);
    }

    public void Remove(string path)
    {
        var (metaPath, reportPath) = FilesFor(path);
        TryDelete(metaPath);
        TryDelete(reportPath);
    }

    public void Prune(IEnumerable<string> keepPaths)
    {
        if (!Directory.Exists(DirectoryPath)) return;
        var keep = keepPaths.Select(KeyFor).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var file in Directory.EnumerateFiles(DirectoryPath))
        {
            var name = Path.GetFileName(file);
            if (name.Length < 64 || !keep.Contains(name[..64]))
                TryDelete(file);
        }
    }

    private (string MetaPath, string ReportPath) FilesFor(string path)
    {
        var key = KeyFor(path);
        return (Path.Combine(DirectoryPath, $"{key}.meta.json"), Path.Combine(DirectoryPath, $"{key}.report.json"));
    }

    private static string KeyFor(string path)
    {
        var normalized = OperatingSystem.IsWindows() ? ToolEnvironment.NormalizePath(path).ToLowerInvariant() : path;
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)));
    }

    private static bool PathsEqual(string a, string b) =>
        string.Equals(a, b, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private static void AtomicWrite(string path, byte[] bytes)
    {
        var tmp = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllBytes(tmp, bytes);
            File.Move(tmp, path, overwrite: true);
        }
        finally
        {
            TryDelete(tmp);
        }
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }
}
