using System.Diagnostics;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage.Pickers;
using Windows.UI;
using WinRT.Interop;
using YunBox.Core;
using YunBox.Core.Models;

namespace YunBox.Desktop.Views;

public static class UiHelpers
{
    public static Brush ResourceBrush(string key, Color fallback)
    {
        if (Application.Current.Resources.TryGetValue(key, out var val) && val is Brush brush)
            return brush;
        return new SolidColorBrush(fallback);
    }

    public static Brush SuccessBrush => ResourceBrush("StatusSuccessBrush", Color.FromArgb(255, 0x1F, 0x9D, 0x55));
    public static Brush WarningBrush => ResourceBrush("StatusWarningBrush", Color.FromArgb(255, 0xD9, 0x77, 0x06));
    public static Brush DangerBrush => ResourceBrush("StatusDangerBrush", Color.FromArgb(255, 0xE5, 0x48, 0x4D));
    public static Brush AccentBrush => ResourceBrush("StatusAccentBrush", Color.FromArgb(255, 0x25, 0x63, 0xEB));
    public static Brush PurpleBrush => ResourceBrush("StatusPurpleBrush", Color.FromArgb(255, 0x8E, 0x4E, 0xC6));
    public static Brush SecondaryTextBrush => ResourceBrush("TextFillColorSecondaryBrush", Colors.Gray);
    public static Brush TertiaryTextBrush => ResourceBrush("TextFillColorTertiaryBrush", Colors.DarkGray);
    public static Brush CardBgBrush => ResourceBrush("CardBackgroundFillColorDefaultBrush", Color.FromArgb(20, 128, 128, 128));
    public static Brush CardStrokeBrush => ResourceBrush("CardStrokeColorDefaultBrush", Color.FromArgb(40, 128, 128, 128));
    public static Brush SubtleBgBrush => ResourceBrush("SubtleFillColorSecondaryBrush", Color.FromArgb(24, 128, 128, 128));
    public static Brush DividerBrush => ResourceBrush("DividerStrokeColorDefaultBrush", Color.FromArgb(40, 128, 128, 128));
    public static Brush DiffAddedBgBrush => ResourceBrush("DiffAddedBgBrush", Color.FromArgb(40, 0x1F, 0x9D, 0x55));
    public static Brush DiffRemovedBgBrush => ResourceBrush("DiffRemovedBgBrush", Color.FromArgb(40, 0xE5, 0x48, 0x4D));
    public static Brush DiffHunkBgBrush => ResourceBrush("DiffHunkBgBrush", Color.FromArgb(22, 0x25, 0x63, 0xEB));
    public static Brush DiffEmptyBgBrush => ResourceBrush("DiffEmptyBgBrush", Color.FromArgb(16, 128, 128, 128));

    public static FontFamily MonoFont =>
        Application.Current.Resources.TryGetValue("MonoFont", out var v) && v is FontFamily ff
            ? ff
            : new FontFamily("Cascadia Mono, Consolas, Courier New");

    public static Color ChangeColor(string status) => status switch
    {
        "added" => Color.FromArgb(255, 0x1F, 0x9D, 0x55),
        "modified" => Color.FromArgb(255, 0x25, 0x63, 0xEB),
        "deleted" => Color.FromArgb(255, 0xE5, 0x48, 0x4D),
        "transient" => Color.FromArgb(255, 0x8E, 0x4E, 0xC6),
        _ => Colors.Gray,
    };

    public static Border CreateBadge(string text, Color tint, double fontSize = 11) => new()
    {
        Background = new SolidColorBrush(Color.FromArgb(36, tint.R, tint.G, tint.B)),
        CornerRadius = new CornerRadius(4),
        Padding = new Thickness(6, 1, 6, 1),
        VerticalAlignment = VerticalAlignment.Center,
        Child = new TextBlock
        {
            Text = text,
            FontSize = fontSize,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(tint),
        },
    };

    public static Border CreateTag(string text, bool isOver = false) => new()
    {
        BorderBrush = isOver ? DangerBrush : DividerBrush,
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(4),
        Padding = new Thickness(5, 0, 5, 0),
        Margin = new Thickness(6, 0, 0, 0),
        VerticalAlignment = VerticalAlignment.Center,
        Child = new TextBlock
        {
            Text = text,
            FontSize = 10,
            Foreground = isOver ? DangerBrush : SecondaryTextBrush,
        },
    };

    public static FontIcon Icon(string glyph, double size = 14, Brush? foreground = null)
    {
        var icon = new FontIcon { Glyph = glyph, FontSize = size };
        if (foreground is not null) icon.Foreground = foreground;
        return icon;
    }

    public static Button IconTextButton(string glyph, string text, bool compact = false)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        panel.Children.Add(Icon(glyph, compact ? 12 : 14));
        panel.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center, FontSize = compact ? 12 : 13 });
        return new Button { Content = panel, Padding = compact ? new Thickness(8, 4, 8, 4) : new Thickness(10, 5, 10, 5) };
    }

    public static void CopyToClipboard(string text)
    {
        var pkg = new DataPackage();
        pkg.SetText(text);
        Clipboard.SetContent(pkg);
    }

    public static void OpenUrl(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch { }
    }

    public static void OpenFileWithDefaultApp(string filePath)
    {
        try
        {
            if (File.Exists(filePath))
                Process.Start(new ProcessStartInfo(filePath) { UseShellExecute = true });
        }
        catch { }
    }

    public static void RevealInExplorer(string path)
    {
        try
        {
            if (File.Exists(path))
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
            else if (Directory.Exists(path))
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
        }
        catch { }
    }

    public static async Task<string?> PickFolderAsync(Window owner)
    {
        var picker = new FolderPicker();
        picker.FileTypeFilter.Add("*");
        picker.SuggestedStartLocation = PickerLocationId.DocumentsLibrary;
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(owner));
        var folder = await picker.PickSingleFolderAsync();
        return folder?.Path;
    }

    public static async Task<string?> PickExecutableAsync(Window owner, string ext = ".exe")
    {
        var picker = new FileOpenPicker();
        picker.FileTypeFilter.Add(ext);
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(owner));
        var file = await picker.PickSingleFileAsync();
        return file?.Path;
    }

    public static FrameworkElement BuildCommandOutputView(CommandOutput output)
    {
        var stack = new StackPanel { Spacing = 3 };
        foreach (var line in output.ParseLines())
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            if (line.Mark != CommandOutputMark.None)
            {
                var brush = line.Mark switch
                {
                    CommandOutputMark.Pass => SuccessBrush,
                    CommandOutputMark.Warn => WarningBrush,
                    CommandOutputMark.Fail or CommandOutputMark.Error => DangerBrush,
                    _ => SecondaryTextBrush,
                };
                row.Children.Add(new TextBlock
                {
                    Text = line.Marker.TrimEnd(),
                    FontFamily = MonoFont,
                    FontSize = 12,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = brush,
                    IsTextSelectionEnabled = true,
                });
            }
            row.Children.Add(new TextBlock
            {
                Text = line.Body,
                FontFamily = MonoFont,
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                IsTextSelectionEnabled = true,
                Foreground = line.Mark == CommandOutputMark.Skip ? SecondaryTextBrush : null,
            });
            stack.Children.Add(row);
        }

        return new Border
        {
            Background = SubtleBgBrush,
            BorderBrush = CardStrokeBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 8, 10, 8),
            Child = stack,
        };
    }

    public static string FormatRelativeTime(DateTimeOffset time)
    {
        var span = DateTimeOffset.Now - time;
        if (span.TotalMinutes < 1) return Strings.Get("刚刚", "just now");
        if (span.TotalMinutes < 60) return Strings.Get($"{(int)span.TotalMinutes} 分钟前", $"{(int)span.TotalMinutes}m ago");
        if (span.TotalHours < 24) return Strings.Get($"{(int)span.TotalHours} 小时前", $"{(int)span.TotalHours}h ago");
        if (span.TotalDays < 14) return Strings.Get($"{(int)span.TotalDays} 天前", $"{(int)span.TotalDays}d ago");
        return time.LocalDateTime.ToString("yyyy-MM-dd");
    }

    public static string FormatCheckedTime(DateTimeOffset time)
    {
        var local = time.LocalDateTime;
        return local.Date == DateTime.Today
            ? local.ToString("HH:mm")
            : local.ToString("MM-dd HH:mm");
    }

    public static FrameworkElement CreateBrandMark(double size = 20)
    {
        var grid = new Grid
        {
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(size * 0.22),
            Background = new LinearGradientBrush
            {
                StartPoint = new Windows.Foundation.Point(0.5, 0),
                EndPoint = new Windows.Foundation.Point(0.5, 1),
                GradientStops =
                {
                    new GradientStop { Color = Color.FromArgb(255, 0x55, 0xAA, 0xFF), Offset = 0 },
                    new GradientStop { Color = Color.FromArgb(255, 0x25, 0x63, 0xEB), Offset = 1 },
                },
            },
        };
        grid.Children.Add(new FontIcon
        {
            Glyph = "\uE7B8",
            FontSize = size * 0.6,
            Foreground = new SolidColorBrush(Colors.White),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        });
        return grid;
    }
}
