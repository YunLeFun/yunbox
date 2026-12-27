using System.Diagnostics;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;
using Windows.UI;
using YunBox.Core;
using YunBox.Core.Models;
using YunBox.Core.Services;
using YunBox.Desktop.Native;

namespace YunBox.Desktop.Views;

/// <summary>
/// Standalone native WinUI 3 push confirmation dialog launched by <c>packages/cli/src/confirm.ts</c>
/// with <c>YunBox.Desktop.exe --confirm</c>. Reads <see cref="ConfirmDialogPayload"/> JSON from stdin
/// and writes <c>continue\n&lt;note&gt;</c> or <c>cancel\n&lt;note&gt;</c> to stdout.
/// </summary>
public sealed class ConfirmPushWindow : Window
{
    private readonly ConfirmDialogPayload _payload;
    private readonly TextBox _noteBox;
    private readonly Grid _previewHost = new() { Visibility = Visibility.Collapsed };
    private readonly string _previewTempDir = Path.Combine(Path.GetTempPath(), $"YunBoxConfirmPreview-{Guid.NewGuid():N}");
    private bool _answered;

    public ConfirmPushWindow(ConfirmDialogPayload payload, string themeSetting = "system")
    {
        _payload = payload;
        Title = "云匣 YunBox";
        WindowBackdropHelper.ApplyMicaOrAcrylic(this);
        WindowBackdropHelper.SetAppIcon(this);
        WindowBackdropHelper.ResizeAndCenter(this, 860, 680);
        WindowBackdropHelper.InstallMinSize(this, 680, 480);
        WindowBackdropHelper.SetTopMost(this, true);

        var root = new Grid
        {
            RequestedTheme = WindowBackdropHelper.ResolveElementTheme(themeSetting),
            Padding = new Thickness(24, 20, 24, 18),
            RowSpacing = 12,
        };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Title & info
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Quick links
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // 3 budget meters
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // File list + preview
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Note input
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Buttons

        // Header
        var header = new Grid { ColumnSpacing = 12 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var exceeded = payload.Report.Status == "exceeded";
        header.Children.Add(UiHelpers.CreateBrandMark(36));
        var titleStack = new StackPanel { Spacing = 4 };
        var titleLine = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        titleLine.Children.Add(new TextBlock { Text = payload.Title, FontSize = 18, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center });
        titleLine.Children.Add(UiHelpers.CreateBadge(
            exceeded ? Strings.Get("超过预算", "Over Budget") : Strings.Get("推送确认", "Push Check"),
            exceeded ? Color.FromArgb(255, 0xD9, 0x77, 0x06) : Color.FromArgb(255, 0x25, 0x63, 0xEB),
            10));
        titleStack.Children.Add(titleLine);
        titleStack.Children.Add(new TextBlock { Text = payload.Info, FontSize = 12, Foreground = UiHelpers.SecondaryTextBrush, TextWrapping = TextWrapping.Wrap });
        Grid.SetColumn(titleStack, 1);
        header.Children.Add(titleStack);
        root.Children.Add(header);

        // Quick link buttons
        var links = BuildQuickLinks();
        Grid.SetRow(links, 1);
        root.Children.Add(links);

        // 3 Budget meters
        var meters = BuildMeters(payload.Report);
        Grid.SetRow(meters, 2);
        root.Children.Add(meters);

        // File list + optional preview
        var center = new Grid { RowSpacing = 10 };
        center.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        center.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var listCard = BuildChangeList(payload.Report);
        center.Children.Add(listCard);
        Grid.SetRow(_previewHost, 1);
        center.Children.Add(_previewHost);
        Grid.SetRow(center, 3);
        root.Children.Add(center);

        // Reason note box
        _noteBox = new TextBox
        {
            PlaceholderText = Strings.Get("原因（可选）：为什么取消或继续推送，会转告发起推送的人或 AI", "Reason (optional): passed back to the caller or AI"),
            FontSize = 12,
        };
        Grid.SetRow(_noteBox, 4);
        root.Children.Add(_noteBox);

        // Buttons (Cancel is safe default on Enter/Esc)
        var footer = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        var cancelBtn = new Button { Content = Strings.Get("取消", "Cancel"), MinWidth = 90 };
        cancelBtn.Click += (_, _) => Finish(allowPush: false);
        var continueBtn = new Button { Content = Strings.Get("继续推送", "Continue Push"), MinWidth = 110 };
        continueBtn.Background = new SolidColorBrush(Color.FromArgb(255, 0xE5, 0x48, 0x4D));
        continueBtn.Foreground = new SolidColorBrush(Colors.White);
        continueBtn.Click += (_, _) => Finish(allowPush: true);
        footer.Children.Add(cancelBtn);
        footer.Children.Add(continueBtn);
        Grid.SetRow(footer, 5);
        root.Children.Add(footer);

        root.KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Escape)
            {
                if (_previewHost.Visibility == Visibility.Visible)
                {
                    _previewHost.Children.Clear();
                    _previewHost.Visibility = Visibility.Collapsed;
                }
                else
                {
                    Finish(allowPush: false);
                }
                e.Handled = true;
            }
            else if (e.Key == VirtualKey.Enter && e.KeyStatus.RepeatCount == 1)
            {
                Finish(allowPush: false);
                e.Handled = true;
            }
        };

        Closed += (_, _) =>
        {
            CleanupTemp();
            if (!_answered) WriteAnswer(allowPush: false);
        };

        Content = root;
        Activated += (_, _) => _noteBox.Focus(FocusState.Programmatic);
    }

    private FrameworkElement BuildQuickLinks()
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        if (!string.IsNullOrEmpty(_payload.PushRoot) && Directory.Exists(_payload.PushRoot))
        {
            var expBtn = UiHelpers.IconTextButton("\uED25", Strings.Get("在资源管理器中显示", "Explorer"), compact: true);
            expBtn.Click += (_, _) => UiHelpers.RevealInExplorer(_payload.PushRoot);
            panel.Children.Add(expBtn);

            var openAppPanel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            openAppPanel.Children.Add(UiHelpers.CreateBrandGlyph(13));
            openAppPanel.Children.Add(new TextBlock { Text = Strings.Get("在 YunBox 中查看", "Open in YunBox"), VerticalAlignment = VerticalAlignment.Center, FontSize = 12 });
            var openApp = new Button { Content = openAppPanel, Padding = new Thickness(8, 4, 8, 4) };
            openApp.Click += (_, _) =>
            {
                try
                {
                    var exe = Environment.ProcessPath;
                    if (!string.IsNullOrEmpty(exe))
                        Process.Start(new ProcessStartInfo(exe, $"--repository \"{_payload.PushRoot}\"") { UseShellExecute = true });
                }
                catch { }
            };
            panel.Children.Add(openApp);
        }
        if (!string.IsNullOrEmpty(_payload.PushWeb))
        {
            var webBtn = UiHelpers.IconTextButton("\uE774", Strings.Get("打开远端仓库", "Open Remote"), compact: true);
            webBtn.Click += (_, _) => UiHelpers.OpenUrl(_payload.PushWeb);
            panel.Children.Add(webBtn);
        }
        return panel;
    }

    private static FrameworkElement BuildMeters(InspectionReport report)
    {
        var grid = new Grid { ColumnSpacing = 10 };
        for (var i = 0; i < 3; i++)
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var gitVal = report.Git.PackComplete ? report.Git.PackBytes : report.Git.PackCapBytes;
        grid.Children.Add(Meter(
            Strings.Get("Git 增量上传", "Git pack"),
            gitVal, report.Limits.GitBytes, report.Git.ExceedsLimit,
            report.Git.PackComplete ? ByteFormatter.Format(gitVal) : $"> {ByteFormatter.Format(gitVal)}",
            report.Git.PackComplete ? Strings.Get("压缩 / 增量估算", "Delta estimate") : Strings.Get("已截断", "Truncated")));

        var lfsVal = report.Lfs.UploadBytes ?? report.Lfs.CandidateBytes;
        var lfsCard = Meter(
            report.Lfs.UploadBytes is not null ? Strings.Get("LFS 上传", "LFS upload") : Strings.Get("LFS 候选", "LFS candidates"),
            lfsVal, report.Limits.LfsBytes, report.Lfs.ExceedsLimit,
            ByteFormatter.Format(lfsVal),
            Strings.Get($"{report.Lfs.CandidateCount} 个素材", $"{report.Lfs.CandidateCount} objects"));
        Grid.SetColumn(lfsCard, 1);
        grid.Children.Add(lfsCard);

        var maxFile = report.Git.Files.Concat(report.Lfs.Files).Where(f => f.OnRemote != true).Select(f => f.Bytes).DefaultIfEmpty(0).Max();
        var maxOver = report.Git.Files.Concat(report.Lfs.Files).Any(f => f.ExceedsFileLimit);
        var maxCard = Meter(
            Strings.Get("最大单文件", "Largest file"),
            maxFile, report.Limits.FileBytes, maxOver,
            ByteFormatter.Format(maxFile),
            Strings.Get("原始大小", "Raw size"));
        Grid.SetColumn(maxCard, 2);
        grid.Children.Add(maxCard);
        return grid;
    }

    private static Border Meter(string label, long value, long limit, bool over, string display, string note)
    {
        var pct = limit > 0 ? Math.Min(100, (double)value / limit * 100) : (value > 0 ? 100 : 0);
        var stack = new StackPanel { Spacing = 4 };
        var top = new Grid();
        top.Children.Add(new TextBlock { Text = label, FontSize = 11, Foreground = UiHelpers.SecondaryTextBrush });
        if (over)
            top.Children.Add(new TextBlock { Text = Strings.Get("超限", "Over"), FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = UiHelpers.DangerBrush, HorizontalAlignment = HorizontalAlignment.Right });
        stack.Children.Add(top);
        stack.Children.Add(new TextBlock
        {
            Text = $"{display} / {ByteFormatter.Format(limit)}",
            FontFamily = UiHelpers.MonoFont,
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Foreground = over ? UiHelpers.DangerBrush : null,
        });
        stack.Children.Add(new ProgressBar { Maximum = 100, Value = pct, Height = 5, Foreground = over ? UiHelpers.DangerBrush : UiHelpers.AccentBrush });
        stack.Children.Add(new TextBlock { Text = $"{note} · {pct:0}%", FontSize = 10, Foreground = UiHelpers.SecondaryTextBrush });
        return new Border
        {
            Background = UiHelpers.CardBgBrush,
            BorderBrush = over ? UiHelpers.DangerBrush : UiHelpers.CardStrokeBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 8, 12, 8),
            Child = stack,
        };
    }

    private Border BuildChangeList(InspectionReport report)
    {
        var allChanges = (report.Changes ?? []).Where(c => c.Versions > 0).ToList();
        var changes = allChanges.Take(300).ToList();
        var omitted = allChanges.Count - changes.Count;
        var omittedBytes = omitted > 0 ? allChanges.Skip(300).Sum(c => c.PushBytes) : 0;
        var list = new ListView { SelectionMode = ListViewSelectionMode.Single };

        foreach (var change in changes)
        {
            var g = new Grid { ColumnSpacing = 10 };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(56) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(120) });

            g.Children.Add(UiHelpers.CreateBadge(change.StatusLabel, UiHelpers.ChangeColor(change.Status)));
            var nameRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
            nameRow.Children.Add(new TextBlock { Text = change.Path, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis });
            if (change.Storage == "lfs") nameRow.Children.Add(UiHelpers.CreateTag("LFS"));
            if (change.ExceedsFileLimit) nameRow.Children.Add(UiHelpers.CreateTag(Strings.Get("超限", "Over"), isOver: true));
            Grid.SetColumn(nameRow, 1);
            g.Children.Add(nameRow);

            var size = new TextBlock { Text = ByteFormatter.Format(change.PushBytes), FontSize = 12, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(size, 2);
            g.Children.Add(size);

            list.Items.Add(new ListViewItem { Tag = change, Content = g, HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(10, 5, 10, 5) });
        }

        list.SelectionChanged += (_, _) =>
        {
            _previewHost.Children.Clear();
            _previewHost.Visibility = Visibility.Collapsed;
            _previewHost.Height = 0;

            if ((list.SelectedItem as ListViewItem)?.Tag is not InspectionChange change) return;
            if (string.IsNullOrEmpty(change.AfterOid) || string.IsNullOrEmpty(_payload.PushRoot)) return;
            var kind = change.Storage == "lfs" ? FileKind.Lfs : FileKind.Git;
            var row = new FileRow(kind, new ContentObject(change.AfterOid, change.AfterBytes ?? change.PushBytes, [change.Path], change.ExceedsFileLimit, null));
            _previewHost.Children.Clear();
            _previewHost.Height = 230;
            _previewHost.Visibility = Visibility.Visible;
            _previewHost.Children.Add(new ChangeDetailControl(
                row,
                change,
                new ContentReader(_payload.PushRoot),
                (oid, name) => Path.Combine(_previewTempDir, oid, name),
                _payload.PushRoot,
                lfsObjectsDirOverride: _payload.LfsObjectsDir));
        };

        UIElement cardContent;
        if (changes.Count == 0)
        {
            cardContent = new TextBlock
            {
                Text = Strings.Get("没有新的文件内容", "No new file content"),
                Foreground = UiHelpers.SecondaryTextBrush,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 24, 0, 24),
            };
        }
        else if (omitted > 0)
        {
            var grid = new Grid();
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.Children.Add(list);
            var banner = new Border
            {
                Background = UiHelpers.SubtleBgBrush,
                BorderBrush = UiHelpers.DividerBrush,
                BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(12, 7, 12, 7),
                Child = new TextBlock
                {
                    Text = Strings.Get(
                        $"另有 {omitted} 个文件（合计 {ByteFormatter.Format(omittedBytes)}）未列出，完整明细见 yunbox inspect --push --json",
                        $"{omitted} more files ({ByteFormatter.Format(omittedBytes)} total) omitted; run yunbox inspect --push --json for the full list"),
                    FontSize = 11,
                    Foreground = UiHelpers.SecondaryTextBrush,
                    TextWrapping = TextWrapping.Wrap,
                },
            };
            Grid.SetRow(banner, 1);
            grid.Children.Add(banner);
            cardContent = grid;
        }
        else
        {
            cardContent = list;
        }

        return new Border
        {
            Background = UiHelpers.CardBgBrush,
            BorderBrush = UiHelpers.CardStrokeBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Child = cardContent,
        };
    }

    private void Finish(bool allowPush)
    {
        if (_answered) return;
        _answered = true;
        WriteAnswer(allowPush);
        CleanupTemp();
        Close();
    }

    private void WriteAnswer(bool allowPush)
    {
        try
        {
            var decision = allowPush ? "continue" : "cancel";
            var note = _noteBox.Text.Replace('\r', ' ').Replace('\n', ' ').Trim();
            Console.Out.WriteLine(decision);
            if (!string.IsNullOrEmpty(note))
                Console.Out.WriteLine(note);
            Console.Out.Flush();
        }
        catch { }
    }

    private void CleanupTemp()
    {
        try
        {
            if (Directory.Exists(_previewTempDir))
                Directory.Delete(_previewTempDir, recursive: true);
        }
        catch { }
    }
}
