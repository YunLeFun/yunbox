using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace YunBox.Core.Models;

public sealed record PushHistoryEntry(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("root")] string Root,
    [property: JsonPropertyName("at")] DateTimeOffset At,
    [property: JsonPropertyName("reason")] string Reason,
    [property: JsonPropertyName("outcome")] string Outcome,
    [property: JsonPropertyName("summary")] string Summary,
    [property: JsonPropertyName("note")] string? Note)
{
    [JsonIgnore]
    public string ReasonLabel => Reason switch
    {
        "freeze" => Strings.Get("禁推时段", "Freeze window"),
        "exceeded" => Strings.Get("超出限额", "Over budget"),
        "confirmation" => Strings.Get("每次推送确认", "Always confirm"),
        _ => Reason,
    };

    [JsonIgnore]
    public string OutcomeLabel => Outcome switch
    {
        "blocked" => Strings.Get("已阻止", "Blocked"),
        "cancelled" => Strings.Get("用户取消", "Cancelled"),
        "continued" => Strings.Get("已确认继续", "Continued"),
        _ => Outcome,
    };
}

public sealed record PushHistoryRetention(
    [property: JsonPropertyName("days")] int Days,
    [property: JsonPropertyName("perRepository")] int PerRepository,
    [property: JsonPropertyName("total")] int Total);

public sealed record PushHistoryReport(
    [property: JsonPropertyName("version")] int Version,
    [property: JsonPropertyName("entries")] IReadOnlyList<PushHistoryEntry> Entries,
    [property: JsonPropertyName("retention")] PushHistoryRetention Retention,
    [property: JsonPropertyName("file")] string File)
{
    public static PushHistoryReport Decode(byte[] data, int exitCode)
    {
        if (exitCode != 0)
            throw new InspectionFailureException(
                InspectionFailureKind.Cli,
                Strings.Get("无法读取本机推送历史，请刷新后重试。", "Could not read local push history. Refresh and try again."));

        var report = JsonSerializer.Deserialize<PushHistoryReport>(data, JsonDefaults.Options);
        if (report is null || report.Version != 1)
            throw new InspectionFailureException(
                InspectionFailureKind.Cli,
                Strings.Get("推送历史格式不受支持，请更新云匣。", "Unsupported push history format. Please update YunBox."));
        return report;
    }

    /// <summary>Fault-tolerant reader used by the sidebar without spawning the CLI.</summary>
    public static IReadOnlyList<PushHistoryEntry> DecodeEntries(byte[] data)
    {
        try
        {
            using var doc = JsonDocument.Parse(data);
            if (!doc.RootElement.TryGetProperty("version", out var v) || v.GetInt32() != 1)
                return [];
            if (!doc.RootElement.TryGetProperty("entries", out var entries) || entries.ValueKind != JsonValueKind.Array)
                return [];

            var list = new List<PushHistoryEntry>();
            foreach (var item in entries.EnumerateArray())
            {
                try
                {
                    var id = item.GetProperty("id").GetString();
                    var root = item.GetProperty("root").GetString();
                    var atStr = item.GetProperty("at").GetString();
                    var reason = item.GetProperty("reason").GetString();
                    var outcome = item.GetProperty("outcome").GetString();
                    var summary = item.GetProperty("summary").GetString() ?? "";
                    var note = item.TryGetProperty("note", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() : null;
                    if (id is null || root is null || atStr is null || reason is null || outcome is null) continue;
                    if (!DateTimeOffset.TryParse(atStr, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var at)) continue;
                    list.Add(new PushHistoryEntry(id, root, at, reason, outcome, summary, note));
                }
                catch { /* skip malformed entry */ }
            }
            return list.OrderByDescending(e => e.At).ToList();
        }
        catch
        {
            return [];
        }
    }
}
