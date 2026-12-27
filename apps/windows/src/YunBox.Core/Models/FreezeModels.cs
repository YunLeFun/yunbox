using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace YunBox.Core.Models;

/// <summary><c>yunbox freeze list --json</c> report.</summary>
public sealed record FreezeStatus(
    [property: JsonPropertyName("schemaVersion")] int SchemaVersion,
    [property: JsonPropertyName("windows")] IReadOnlyList<FreezeWindow> Windows,
    [property: JsonPropertyName("messages")] Dictionary<string, string> Messages,
    [property: JsonPropertyName("check")] FreezeCheck Check,
    [property: JsonPropertyName("hook")] string? Hook,
    [property: JsonPropertyName("week")] IReadOnlyList<FreezeDay>? Week,
    [property: JsonPropertyName("pauses")] IReadOnlyList<FreezePause>? Pauses)
{
    public FreezePause? PauseIn(string scope) => Pauses?.FirstOrDefault(p => p.Scope == scope);

    [JsonIgnore]
    public IReadOnlyList<FreezeWindow> ProjectWindows =>
        Windows.Where(w => w.Scope is "local" or "shared" or "worktree").ToList();

    [JsonIgnore]
    public IReadOnlyList<FreezeWindow> MachineWindows =>
        Windows.Where(w => w.Scope is "global" or "system").ToList();

    [JsonIgnore]
    public bool IsUnenforced => Windows.Count > 0 && Hook != "inspect";

    public IReadOnlyList<FreezeWindow> WindowsIn(string scope) =>
        Windows.Where(w => w.Scope == scope).ToList();

    public string? MessageIn(string scope) =>
        Messages.TryGetValue(scope, out var message) ? message : null;

    public static string ScopeLabel(string scope) => scope switch
    {
        "shared" => Strings.Get("团队 .yunbox/config", "Team .yunbox/config"),
        "local" => Strings.Get("本仓库", "This repo"),
        "worktree" => Strings.Get("本 worktree", "This worktree"),
        "global" => Strings.Get("全局（本机所有仓库）", "Global (all repos)"),
        "system" => Strings.Get("系统 Git 配置", "System Git config"),
        "command" => Strings.Get("命令行 -c", "Command-line -c"),
        _ => scope,
    };

    public static string ScopeShortLabel(string scope) => scope switch
    {
        "local" => Strings.Get("本仓库", "Local"),
        "shared" => Strings.Get("团队", "Team"),
        "global" => Strings.Get("全局", "Global"),
        _ => ScopeLabel(scope),
    };

    public static IReadOnlyList<string>? ScopeFlag(string scope) => scope switch
    {
        "local" => [],
        "shared" => ["--shared"],
        "global" => ["--global"],
        _ => null,
    };

    public static FreezeStatus Decode(byte[] data, int exitCode)
    {
        if (exitCode != 0)
        {
            var text = Encoding.UTF8.GetString(data).Trim().Replace("错误：", "");
            throw new InspectionFailureException(
                InspectionFailureKind.Cli,
                string.IsNullOrEmpty(text) ? Strings.Get("无法读取禁推时段。", "Could not read freeze windows.") : text);
        }

        FreezeStatus? status;
        try { status = JsonSerializer.Deserialize<FreezeStatus>(data, JsonDefaults.Options); }
        catch { throw new InspectionFailureException(InspectionFailureKind.InvalidReport); }

        if (status is null || status.SchemaVersion != 1)
            throw new InspectionFailureException(InspectionFailureKind.InvalidReport);

        return status;
    }
}

public sealed record FreezeWindow(
    [property: JsonPropertyName("window")] string Window,
    [property: JsonPropertyName("scope")] string Scope,
    [property: JsonPropertyName("timeZone")] string? TimeZone)
{
    public string Id => $"{Scope}|{Window}";
}

public sealed record FreezeMoment(
    [property: JsonPropertyName("weekday")] string Weekday,
    [property: JsonPropertyName("time")] string Time,
    [property: JsonPropertyName("daysAhead")] int DaysAhead);

public sealed record FreezePause(
    [property: JsonPropertyName("scope")] string Scope,
    [property: JsonPropertyName("until")] string? Until)
{
    [JsonIgnore]
    public DateTimeOffset? UntilDate =>
        Until is not null && DateTimeOffset.TryParse(Until, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dto)
            ? dto.ToLocalTime()
            : null;

    public string FormatLabel(DateTimeOffset? now = null)
    {
        if (UntilDate is not { } date)
            return Strings.Get("直到重新开启", "Until turned back on");
        var reference = (now ?? DateTimeOffset.Now).LocalDateTime.Date;
        var target = date.LocalDateTime;
        var time = target.ToString("HH:mm", CultureInfo.InvariantCulture);
        string day;
        if (target.Date == reference)
            day = Strings.Get("今天", "today");
        else if (target.Date == reference.AddDays(1))
            day = Strings.Get("明天", "tomorrow");
        else
            day = target.ToString("MM-dd", CultureInfo.InvariantCulture);
        return Strings.Get($"至 {day} {time} 自动恢复", $"Resumes {day} at {time}");
    }
}

public sealed record FreezeCheck(
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("weekday")] string Weekday,
    [property: JsonPropertyName("time")] string Time,
    [property: JsonPropertyName("timeZone")] string? TimeZone,
    [property: JsonPropertyName("window")] string? Window,
    [property: JsonPropertyName("scope")] string? Scope,
    [property: JsonPropertyName("message")] string? Message,
    [property: JsonPropertyName("until")] FreezeMoment? Until,
    [property: JsonPropertyName("pause")] FreezePause? Pause)
{
    [JsonIgnore] public bool IsFrozen => Status == "frozen";
    [JsonIgnore] public bool IsPaused => Status == "paused";

    [JsonIgnore]
    public string OpensLabel
    {
        get
        {
            if (Until is null) return Strings.Get("接下来 7 天都不能推送", "No pushes allowed in the next 7 days");
            return Until.DaysAhead switch
            {
                0 => Strings.Get($"{Until.Time} 后可以推送", $"Open after {Until.Time}"),
                1 => Strings.Get($"明天 {Until.Time} 后可以推送", $"Open tomorrow after {Until.Time}"),
                _ => Strings.Get($"{WeekdayLabel(Until.Weekday)} {Until.Time} 后可以推送", $"Open {WeekdayLabel(Until.Weekday)} after {Until.Time}"),
            };
        }
    }

    public static string WeekdayLabel(string weekday) => weekday switch
    {
        "sun" => Strings.Get("周日", "Sun"),
        "mon" => Strings.Get("周一", "Mon"),
        "tue" => Strings.Get("周二", "Tue"),
        "wed" => Strings.Get("周三", "Wed"),
        "thu" => Strings.Get("周四", "Thu"),
        "fri" => Strings.Get("周五", "Fri"),
        "sat" => Strings.Get("周六", "Sat"),
        _ => weekday,
    };
}

public sealed record FreezeDay(
    [property: JsonPropertyName("weekday")] string Weekday,
    [property: JsonPropertyName("date")] string Date,
    [property: JsonPropertyName("spans")] IReadOnlyList<FreezeSpan> Spans)
{
    [JsonIgnore] public string Label => FreezeCheck.WeekdayLabel(Weekday);
    [JsonIgnore] public int FrozenMinutes => Spans.Sum(s => Math.Max(0, s.EndMinute - s.StartMinute));
}

public sealed record FreezeSpan(
    [property: JsonPropertyName("start")] string Start,
    [property: JsonPropertyName("end")] string End)
{
    [JsonIgnore] public int StartMinute => ParseMinutes(Start);
    [JsonIgnore] public int EndMinute => ParseMinutes(End);

    private static int ParseMinutes(string clock)
    {
        var parts = clock.Split(':');
        return parts.Length == 2 && int.TryParse(parts[0], out var h) && int.TryParse(parts[1], out var m)
            ? h * 60 + m
            : 0;
    }
}

public sealed record FreezePauseOption(string TitleZh, string TitleEn, IReadOnlyList<string> Arguments)
{
    public string Title => Strings.Get(TitleZh, TitleEn);

    public static readonly IReadOnlyList<FreezePauseOption> All =
    [
        new("关闭 30 分钟", "Pause for 30 min", ["--for", "30m"]),
        new("关闭 1 小时", "Pause for 1 hour", ["--for", "1h"]),
        new("关闭 2 小时", "Pause for 2 hours", ["--for", "2h"]),
        new("关闭到今天结束", "Pause until end of day", ["--until", "24:00"]),
        new("一直关闭，直到重新开启", "Pause until turned back on", []),
    ];
}

public sealed record FreezePreset(string TitleZh, string TitleEn, string Rules)
{
    public string Title => Strings.Get(TitleZh, TitleEn);

    public static readonly IReadOnlyList<FreezePreset> All =
    [
        new("工作时间", "Work hours", "Mo-Fr 09:00-18:00"),
        new("工作时间（午休可推送）", "Work hours (lunch open)", "Mo-Fr 09:00-12:00,13:30-18:00"),
        new("工作日全天", "All weekday", "Mo-Fr 00:00-24:00"),
        new("周末", "Weekends", "Sa,Su 00:00-24:00"),
        new("周五晚到周末", "Friday evening & weekend", "Fr 18:00-24:00; Sa,Su 00:00-24:00"),
        new("夜间", "Overnight", "22:00-08:00"),
    ];
}
