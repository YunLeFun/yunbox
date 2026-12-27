namespace YunBox.Core.Models;

public sealed class AppSettings
{
    public List<string> RecentRepositories { get; set; } = [];
    public List<string> PinnedRepositories { get; set; } = [];
    public bool OverrideLimits { get; set; }
    public string GitLimit { get; set; } = "900k";
    public string LfsLimit { get; set; } = "100m";
    public string FileLimit { get; set; } = "10m";
    public string NodePath { get; set; } = "";
    public bool ShowTrayIcon { get; set; } = true;
    /// <summary><c>system</c>, <c>zh-CN</c>, or <c>en-US</c>.</summary>
    public string Language { get; set; } = "system";
    /// <summary><c>system</c>, <c>light</c>, or <c>dark</c>.</summary>
    public string Theme { get; set; } = "system";
    /// <summary><c>sideBySide</c>, <c>slider</c>, or <c>toggle</c>.</summary>
    public string ImageCompareMode { get; set; } = "sideBySide";
    /// <summary><c>unified</c> or <c>split</c>.</summary>
    public string TextDiffMode { get; set; } = "unified";
    public bool HasSeenOnboarding { get; set; }
    public bool OnboardingCompleted { get; set; }
    public Dictionary<string, DateTimeOffset> DismissedBlockedPushes { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public DateTimeOffset? UsedRepositoriesImportedAt { get; set; }
}
