using System.Globalization;
using System.Text.Json;
using YunBox.Core.Models;

namespace YunBox.Core.Services;

public enum BlockedPushReason
{
    Freeze,
    Exceeded,
    Cancelled,
    Confirmation,
}

public sealed record BlockedPush(string Path, DateTimeOffset BlockedAt, BlockedPushReason Reason, string Summary)
{
    public string ReasonLabel => Reason switch
    {
        BlockedPushReason.Freeze => Strings.Get("禁推时段", "Freeze window"),
        BlockedPushReason.Exceeded => Strings.Get("超出限额", "Over budget"),
        BlockedPushReason.Cancelled => Strings.Get("已取消推送", "Cancelled"),
        _ => Strings.Get("推送尚未确认", "Unconfirmed"),
    };
}

public static class BlockedPushes
{
    public const string LegacyFileName = "blocked-pushes.json";
    public const string HistoryFileName = "push-history.json";
    public static readonly TimeSpan MaxAge = TimeSpan.FromDays(14);
    public const int DefaultLimit = 5;

    public static string LegacyFilePath(IReadOnlyDictionary<string, string>? env = null) =>
        Path.Combine(ToolEnvironment.ConfigDirectory(env), LegacyFileName);

    public static IReadOnlyList<BlockedPush> DecodeLegacy(byte[] data)
    {
        try
        {
            using var doc = JsonDocument.Parse(data);
            if (!doc.RootElement.TryGetProperty("version", out var v) || v.GetInt32() != 1) return [];
            if (!doc.RootElement.TryGetProperty("entries", out var entries) || entries.ValueKind != JsonValueKind.Array) return [];

            var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
            var list = new List<BlockedPush>();
            foreach (var item in entries.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                if (!item.TryGetProperty("root", out var rootEl) || rootEl.ValueKind != JsonValueKind.String) continue;
                if (!item.TryGetProperty("at", out var atEl) || atEl.ValueKind != JsonValueKind.String) continue;
                if (!item.TryGetProperty("reason", out var reasonEl) || reasonEl.ValueKind != JsonValueKind.String) continue;
                var root = rootEl.GetString();
                if (string.IsNullOrEmpty(root) || !Path.IsPathFullyQualified(root)) continue;
                if (!DateTimeOffset.TryParse(atEl.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var at)) continue;
                BlockedPushReason? reason = reasonEl.GetString() switch
                {
                    "freeze" => BlockedPushReason.Freeze,
                    "exceeded" => BlockedPushReason.Exceeded,
                    "cancelled" => BlockedPushReason.Cancelled,
                    "confirmation" => BlockedPushReason.Confirmation,
                    _ => null,
                };
                if (reason is null) continue;
                var summary = item.TryGetProperty("summary", out var s) && s.ValueKind == JsonValueKind.String ? s.GetString() ?? "" : "";
                list.Add(new BlockedPush(ToolEnvironment.NormalizePath(root), at, reason.Value, summary));
            }

            var seen = new HashSet<string>(comparer);
            return list.OrderByDescending(e => e.BlockedAt).Where(e => seen.Add(e.Path)).ToList();
        }
        catch
        {
            return [];
        }
    }

    public static IReadOnlyList<BlockedPush> Load(string? legacyFilePath = null)
    {
        var legacy = legacyFilePath ?? LegacyFilePath();
        var history = Path.Combine(Path.GetDirectoryName(legacy)!, HistoryFileName);
        if (File.Exists(history))
        {
            try
            {
                var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
                var seen = new HashSet<string>(comparer);
                var result = new List<BlockedPush>();
                foreach (var entry in PushHistoryReport.DecodeEntries(File.ReadAllBytes(history)))
                {
                    if (entry.Outcome == "continued") continue;
                    var path = ToolEnvironment.NormalizePath(entry.Root);
                    if (!seen.Add(path)) continue;
                    var reason = entry.Outcome == "cancelled" ? BlockedPushReason.Cancelled
                        : entry.Reason == "confirmation" ? BlockedPushReason.Confirmation
                        : entry.Reason == "freeze" ? BlockedPushReason.Freeze
                        : BlockedPushReason.Exceeded;
                    var summary = string.IsNullOrWhiteSpace(entry.Note) ? entry.Summary : $"{entry.Note}；{entry.Summary}";
                    result.Add(new BlockedPush(path, entry.At, reason, summary));
                }
                return result;
            }
            catch
            {
                return [];
            }
        }

        if (!File.Exists(legacy)) return [];
        try { return DecodeLegacy(File.ReadAllBytes(legacy)); }
        catch { return []; }
    }

    public static IReadOnlyList<BlockedPush> Recent(
        IReadOnlyList<BlockedPush> entries,
        DateTimeOffset now,
        IReadOnlyDictionary<string, DateTimeOffset>? dismissed = null,
        TimeSpan? maxAge = null,
        int limit = DefaultLimit,
        Func<string, bool>? exists = null)
    {
        var effectiveMaxAge = maxAge ?? MaxAge;
        var dirExists = exists ?? Directory.Exists;
        var shown = new List<BlockedPush>();
        foreach (var entry in entries)
        {
            if (shown.Count >= limit) break;
            if (now - entry.BlockedAt > effectiveMaxAge) continue;
            if (dismissed is not null && dismissed.TryGetValue(entry.Path, out var hiddenAt) && entry.BlockedAt <= hiddenAt) continue;
            if (!dirExists(entry.Path)) continue;
            shown.Add(entry);
        }
        return shown;
    }
}
