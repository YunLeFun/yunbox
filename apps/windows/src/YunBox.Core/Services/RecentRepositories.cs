using System.Globalization;
using System.Text.Json;

namespace YunBox.Core.Services;

/// <summary>Pinned and recently opened repositories, keeping order stable for Ctrl+1..Ctrl+9.</summary>
public sealed class RecentRepositories
{
    public const int DefaultLimit = 12;
    public const int ShortcutCount = 9;

    private static readonly StringComparer Comparer =
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    public List<string> Pinned { get; }
    public List<string> Paths { get; }
    public int Limit { get; }

    public RecentRepositories(IEnumerable<string>? paths = null, IEnumerable<string>? pinned = null, int limit = DefaultLimit)
    {
        Limit = limit;
        var seen = new HashSet<string>(Comparer);
        Pinned = (pinned ?? []).Select(ToolEnvironment.NormalizePath).Where(seen.Add).ToList();
        Paths = (paths ?? []).Select(ToolEnvironment.NormalizePath).Where(seen.Add).Take(limit).ToList();
    }

    public IReadOnlyList<string> All => [.. Pinned, .. Paths];

    public bool IsPinned(string path) => Pinned.Contains(ToolEnvironment.NormalizePath(path), Comparer);

    public IReadOnlyList<string> Open(string path)
    {
        var norm = ToolEnvironment.NormalizePath(path);
        if (Pinned.Contains(norm, Comparer) || Paths.Contains(norm, Comparer))
            return [];
        Paths.Insert(0, norm);
        return Trim();
    }

    public IReadOnlyList<string> Merge(IEnumerable<string> used)
    {
        var known = new HashSet<string>(All, Comparer);
        var added = used.Select(ToolEnvironment.NormalizePath).Where(known.Add).ToList();
        if (added.Count == 0) return [];
        Paths.InsertRange(0, added);
        return Trim();
    }

    public void Remove(string path)
    {
        var norm = ToolEnvironment.NormalizePath(path);
        Pinned.RemoveAll(p => Comparer.Equals(p, norm));
        Paths.RemoveAll(p => Comparer.Equals(p, norm));
    }

    public void Pin(string path)
    {
        var norm = ToolEnvironment.NormalizePath(path);
        if (Pinned.Contains(norm, Comparer)) return;
        Paths.RemoveAll(p => Comparer.Equals(p, norm));
        Pinned.Add(norm);
    }

    public IReadOnlyList<string> Unpin(string path)
    {
        var norm = ToolEnvironment.NormalizePath(path);
        if (!Pinned.Contains(norm, Comparer)) return [];
        Pinned.RemoveAll(p => Comparer.Equals(p, norm));
        Paths.Insert(0, norm);
        return Trim();
    }

    public bool MovePinnedUp(string path)
    {
        var idx = Pinned.FindIndex(p => Comparer.Equals(p, ToolEnvironment.NormalizePath(path)));
        if (idx <= 0) return false;
        (Pinned[idx - 1], Pinned[idx]) = (Pinned[idx], Pinned[idx - 1]);
        return true;
    }

    public bool MovePinnedDown(string path)
    {
        var idx = Pinned.FindIndex(p => Comparer.Equals(p, ToolEnvironment.NormalizePath(path)));
        if (idx < 0 || idx >= Pinned.Count - 1) return false;
        (Pinned[idx + 1], Pinned[idx]) = (Pinned[idx], Pinned[idx + 1]);
        return true;
    }

    private List<string> Trim()
    {
        if (Paths.Count <= Limit) return [];
        var dropped = Paths.Skip(Limit).ToList();
        Paths.RemoveRange(Limit, Paths.Count - Limit);
        return dropped;
    }
}

public static class UsedRepositories
{
    public const string FileName = "repositories.json";

    public static string FilePath(IReadOnlyDictionary<string, string>? env = null) =>
        Path.Combine(ToolEnvironment.ConfigDirectory(env), FileName);

    public static IReadOnlyList<(string Path, DateTimeOffset UsedAt)> Decode(byte[] data)
    {
        try
        {
            using var doc = JsonDocument.Parse(data);
            if (!doc.RootElement.TryGetProperty("version", out var v) || v.GetInt32() != 1) return [];
            if (!doc.RootElement.TryGetProperty("entries", out var entries) || entries.ValueKind != JsonValueKind.Array) return [];

            var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
            var raw = new List<(string Path, DateTimeOffset UsedAt)>();
            foreach (var item in entries.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                if (!item.TryGetProperty("root", out var rootEl) || rootEl.ValueKind != JsonValueKind.String) continue;
                if (!item.TryGetProperty("at", out var atEl) || atEl.ValueKind != JsonValueKind.String) continue;
                var root = rootEl.GetString();
                var atStr = atEl.GetString();
                if (string.IsNullOrEmpty(root) || !Path.IsPathFullyQualified(root)) continue;
                if (!DateTimeOffset.TryParse(atStr, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var at)) continue;
                raw.Add((ToolEnvironment.NormalizePath(root), at));
            }

            var seen = new HashSet<string>(comparer);
            return raw.OrderByDescending(e => e.UsedAt).Where(e => seen.Add(e.Path)).ToList();
        }
        catch
        {
            return [];
        }
    }

    public static (IReadOnlyList<string> Paths, DateTimeOffset? Latest) Load(
        string? filePath = null,
        DateTimeOffset? since = null,
        Func<string, bool>? exists = null)
    {
        var path = filePath ?? FilePath();
        if (!File.Exists(path)) return ([], null);
        try
        {
            var entries = Decode(File.ReadAllBytes(path));
            var dirExists = exists ?? Directory.Exists;
            var fresh = entries
                .Where(e => since is null || e.UsedAt > since.Value)
                .Select(e => e.Path)
                .Where(dirExists)
                .ToList();
            return (fresh, entries.Count > 0 ? entries[0].UsedAt : null);
        }
        catch
        {
            return ([], null);
        }
    }
}
