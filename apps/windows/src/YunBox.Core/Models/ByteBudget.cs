namespace YunBox.Core.Models;

public enum ByteUnit
{
    Bytes,
    KiB,
    MiB,
    GiB,
}

public static class ByteUnitExtensions
{
    public static string Suffix(this ByteUnit unit) => unit switch
    {
        ByteUnit.KiB => "k",
        ByteUnit.MiB => "m",
        ByteUnit.GiB => "g",
        _ => "",
    };

    public static string Label(this ByteUnit unit) => unit switch
    {
        ByteUnit.KiB => "KiB",
        ByteUnit.MiB => "MiB",
        ByteUnit.GiB => "GiB",
        _ => "B",
    };

    public static long Multiplier(this ByteUnit unit) => unit switch
    {
        ByteUnit.KiB => 1L << 10,
        ByteUnit.MiB => 1L << 20,
        ByteUnit.GiB => 1L << 30,
        _ => 1L,
    };
}

/// <summary>A 1024-based size budget matching the CLI format (e.g. "900k", "100m").</summary>
public readonly record struct ByteBudget(long Amount, ByteUnit Unit)
{
    public const long MaxBytes = 9_007_199_254_740_990L;

    public static ByteBudget Clamped(long amount, ByteUnit unit)
    {
        var max = MaxBytes / unit.Multiplier();
        return new ByteBudget(Math.Clamp(amount, 0, max), unit);
    }

    public static ByteBudget? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var scanned = text.Trim().ToLowerInvariant();
        var digitCount = 0;
        while (digitCount < scanned.Length && scanned[digitCount] is >= '0' and <= '9')
            digitCount++;
        if (digitCount == 0) return null;
        if (!long.TryParse(scanned[..digitCount], out var amount) || amount < 0) return null;
        var suffix = scanned[digitCount..].Trim();
        ByteUnit? unit = suffix switch
        {
            "" or "b" => ByteUnit.Bytes,
            "k" or "kib" => ByteUnit.KiB,
            "m" or "mib" => ByteUnit.MiB,
            "g" or "gib" => ByteUnit.GiB,
            _ => null,
        };
        if (unit is null || amount > MaxBytes / unit.Value.Multiplier()) return null;
        return new ByteBudget(amount, unit.Value);
    }

    public string Argument => $"{Amount}{Unit.Suffix()}";
    public long Bytes => Amount * Unit.Multiplier();
    public string Label => $"{Amount} {Unit.Label()}";
}

public enum BudgetSettingKind
{
    Git,
    Lfs,
    File,
}

public static class BudgetSettings
{
    public static string Flag(this BudgetSettingKind kind) => kind switch
    {
        BudgetSettingKind.Git => "--git-limit",
        BudgetSettingKind.Lfs => "--lfs-limit",
        _ => "--file-limit",
    };

    public static ByteBudget DefaultValue(this BudgetSettingKind kind) => kind switch
    {
        BudgetSettingKind.Git => new ByteBudget(900, ByteUnit.KiB),
        BudgetSettingKind.Lfs => new ByteBudget(100, ByteUnit.MiB),
        _ => new ByteBudget(10, ByteUnit.MiB),
    };

    public static IReadOnlyList<ByteBudget> Presets(this BudgetSettingKind kind) => kind switch
    {
        BudgetSettingKind.Git =>
        [
            new(512, ByteUnit.KiB), new(900, ByteUnit.KiB), new(2, ByteUnit.MiB), new(10, ByteUnit.MiB),
        ],
        BudgetSettingKind.Lfs =>
        [
            new(50, ByteUnit.MiB), new(100, ByteUnit.MiB), new(500, ByteUnit.MiB), new(1, ByteUnit.GiB),
        ],
        _ =>
        [
            new(5, ByteUnit.MiB), new(10, ByteUnit.MiB), new(50, ByteUnit.MiB), new(100, ByteUnit.MiB),
        ],
    };

    public static IReadOnlyList<string> BuildArguments(AppSettings settings)
    {
        if (!settings.OverrideLimits) return [];
        var git = ByteBudget.Parse(settings.GitLimit) ?? BudgetSettingKind.Git.DefaultValue();
        var lfs = ByteBudget.Parse(settings.LfsLimit) ?? BudgetSettingKind.Lfs.DefaultValue();
        var file = ByteBudget.Parse(settings.FileLimit) ?? BudgetSettingKind.File.DefaultValue();
        return ["--git-limit", git.Argument, "--lfs-limit", lfs.Argument, "--file-limit", file.Argument];
    }
}
