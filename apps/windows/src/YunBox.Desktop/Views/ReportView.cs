using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;
using YunBox.Core;
using YunBox.Core.Models;
using YunBox.Desktop.ViewModels;

namespace YunBox.Desktop.Views;

public sealed class ReportView : Grid
{
    private readonly MainViewModel _vm;
    private readonly InspectionReport _report;
    private readonly Action _openSettings;
    private readonly Grid _detailHost = new();
    private readonly Grid _fileSectionHost = new();
    private readonly Dictionary<string, Button> _kindButtons = new(StringComparer.Ordinal);
    private readonly Action _onFilterChanged;

    public ReportView(MainViewModel vm, InspectionReport report, Action openSettings)
    {
        _vm = vm;
        _report = report;
        _openSettings = openSettings;

        Padding = new Thickness(24, 18, 24, 18);
        RowSpacing = 14;
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        Children.Add(BuildSummary(report));

        Grid.SetRow(_fileSectionHost, 1);
        Children.Add(_fileSectionHost);
        RebuildFileSection();

        Grid.SetRow(_detailHost, 2);
        Children.Add(_detailHost);
        UpdateDetailHost(_vm.SelectedRow);

        var footer = BuildFooter(report);
        Grid.SetRow(footer, 3);
        Children.Add(footer);

        _onFilterChanged = () => DispatcherQueue.TryEnqueue(() =>
        {
            UpdateKindButtonStyles();
            RebuildFileSection();
        });
        _vm.FilterChanged += _onFilterChanged;
        Unloaded += (_, _) => _vm.FilterChanged -= _onFilterChanged;
    }

    private void UpdateKindButtonStyles()
    {
        foreach (var (id, btn) in _kindButtons)
        {
            var active = _vm.KindFilter == id;
            btn.Background = active ? UiHelpers.ResourceBrush("ControlFillColorDefaultBrush", Color.FromArgb(40, 255, 255, 255)) : new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            btn.BorderBrush = active ? UiHelpers.CardStrokeBrush : new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            btn.BorderThickness = new Thickness(active ? 1 : 0);
            btn.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
            btn.Foreground = active ? UiHelpers.AccentBrush : UiHelpers.SecondaryTextBrush;
        }
    }

    private void RebuildFileSection()
    {
        _fileSectionHost.Children.Clear();
        _fileSectionHost.Children.Add(BuildFileSection(_report));
    }

    private FrameworkElement BuildSummary(InspectionReport report)
    {
        var stack = new StackPanel { Spacing = 12 };

        var header = new Grid();
        var exceeded = report.Status == "exceeded";
        var statusColor = exceeded ? Color.FromArgb(255, 0xD9, 0x77, 0x06) : Color.FromArgb(255, 0x1F, 0x9D, 0x55);
        var statusPanel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        statusPanel.Children.Add(UiHelpers.Icon(exceeded ? "\uE783" : "\uE73E", 14, new SolidColorBrush(statusColor)));
        statusPanel.Children.Add(new TextBlock
        {
            Text = exceeded ? Strings.Get("超过预算", "Over Budget") : Strings.Get("预算内", "Within Budget"),
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(statusColor),
        });
        var statusPill = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(28, statusColor.R, statusColor.G, statusColor.B)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(64, statusColor.R, statusColor.G, statusColor.B)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(10, 4, 12, 4),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Child = statusPanel,
        };
        header.Children.Add(statusPill);

        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        right.Children.Add(new TextBlock
        {
            Text = Strings.Get($"单文件预算 {ByteFormatter.Format(report.Limits.FileBytes)}", $"Per-file limit {ByteFormatter.Format(report.Limits.FileBytes)}"),
            FontSize = 12,
            Foreground = UiHelpers.SecondaryTextBrush,
            VerticalAlignment = VerticalAlignment.Center,
        });
        var budgetBtn = new Button { Content = Strings.Get("预算设置", "Budgets"), FontSize = 12, Padding = new Thickness(10, 4, 10, 4) };
        budgetBtn.Click += (_, _) => _openSettings();
        right.Children.Add(budgetBtn);
        header.Children.Add(right);
        stack.Children.Add(header);

        var cards = new Grid { ColumnSpacing = 12 };
        cards.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        cards.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var gitDisplay = report.Git.PackComplete ? ByteFormatter.Format(report.Git.PackBytes) : $"> {ByteFormatter.Format(report.Git.PackCapBytes)}";
        cards.Children.Add(BuildBudgetCard(
            Strings.Get("Git pack", "Git pack"), "\uE8A5",
            report.Git.PackComplete ? report.Git.PackBytes : report.Git.PackCapBytes,
            report.Limits.GitBytes, report.Git.ExceedsLimit, gitDisplay,
            Strings.Get("压缩 / 增量后的预计上传量", "Estimated compressed delta upload")));

        FrameworkElement lfsCard;
        if (report.Lfs.UploadBytes is { } upload)
        {
            lfsCard = BuildBudgetCard(
                Strings.Get("LFS 需上传", "LFS to upload"), "\uE7B8",
                upload, report.Limits.LfsBytes, report.Lfs.ExceedsLimit, ByteFormatter.Format(upload),
                Strings.Get(
                    $"{report.Lfs.CandidateCount - report.Lfs.RemoteCount} 个素材对象，{report.Lfs.RemoteCount} 个已在 {report.Lfs.RemoteStorageName}",
                    $"{report.Lfs.CandidateCount - report.Lfs.RemoteCount} to upload, {report.Lfs.RemoteCount} already in {report.Lfs.RemoteStorageName}"));
        }
        else
        {
            lfsCard = BuildBudgetCard(
                Strings.Get("LFS 候选", "LFS candidates"), "\uE7B8",
                report.Lfs.CandidateBytes, report.Limits.LfsBytes, report.Lfs.ExceedsLimit, ByteFormatter.Format(report.Lfs.CandidateBytes),
                Strings.Get($"{report.Lfs.CandidateCount} 个素材对象", $"{report.Lfs.CandidateCount} asset objects"));
        }
        Grid.SetColumn(lfsCard, 1);
        cards.Children.Add(lfsCard);
        stack.Children.Add(cards);

        stack.Children.Add(new TextBlock
        {
            Text = report.Lfs.RemoteChecked
                ? Strings.Get($"已查询 {report.Lfs.RemoteStorageName}：已有的 LFS 对象推送时跳过，不计入上传量。", $"Checked {report.Lfs.RemoteStorageName}: existing objects are skipped on push.")
                : Strings.Get("LFS 尚未查询远端，实际上传量未知；远端已有对象可能跳过。", "LFS remote was not checked; actual upload may be smaller."),
            FontSize = 12,
            Foreground = UiHelpers.SecondaryTextBrush,
        });

        var filterBar = new Grid { ColumnSpacing = 12 };
        filterBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        filterBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        filterBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        filterBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(240) });

        var seg = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
        _kindButtons.Clear();
        foreach (var (id, label) in new[] { ("all", Strings.Get("全部", "All")), ("Git", "Git"), ("LFS", "LFS") })
        {
            var btn = new Button
            {
                Content = label,
                FontSize = 12,
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(12, 4, 12, 4),
            };
            btn.Click += (_, _) => _vm.KindFilter = id;
            _kindButtons[id] = btn;
            seg.Children.Add(btn);
        }
        UpdateKindButtonStyles();
        var segWrap = new Border
        {
            Background = UiHelpers.SubtleBgBrush,
            BorderBrush = UiHelpers.CardStrokeBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(3),
            Child = seg,
        };
        filterBar.Children.Add(segWrap);

        var onlyOver = new CheckBox
        {
            Content = Strings.Get("仅超限", "Over limit only"),
            IsChecked = _vm.OnlyExceeded,
            VerticalAlignment = VerticalAlignment.Center,
            FontSize = 12,
        };
        onlyOver.Checked += (_, _) => _vm.OnlyExceeded = true;
        onlyOver.Unchecked += (_, _) => _vm.OnlyExceeded = false;
        Grid.SetColumn(onlyOver, 1);
        filterBar.Children.Add(onlyOver);

        var search = new TextBox
        {
            PlaceholderText = Strings.Get("搜索路径或对象 ID", "Search path or object ID"),
            Text = _vm.Query,
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
        };
        search.TextChanged += (_, _) => _vm.Query = search.Text;
        Grid.SetColumn(search, 3);
        filterBar.Children.Add(search);

        stack.Children.Add(filterBar);
        return stack;
    }

    private static Border BuildBudgetCard(string title, string glyph, long value, long limit, bool exceeded, string display, string footnote)
    {
        var stack = new StackPanel { Spacing = 8 };
        var ratio = limit > 0 ? Math.Min(100.0, (double)value / limit * 100.0) : (value > 0 ? 100.0 : 0.0);
        var tint = exceeded ? Color.FromArgb(255, 0xD9, 0x77, 0x06) : Color.FromArgb(255, 0x25, 0x63, 0xEB);
        var tintBrush = new SolidColorBrush(tint);

        var titleRow = new Grid { ColumnSpacing = 8 };
        titleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        titleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        titleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var iconBadge = new Border
        {
            Width = 28,
            Height = 28,
            CornerRadius = new CornerRadius(7),
            Background = new SolidColorBrush(Color.FromArgb(26, tint.R, tint.G, tint.B)),
            Child = UiHelpers.Icon(glyph, 13, tintBrush),
        };
        titleRow.Children.Add(iconBadge);

        var titleText = new TextBlock { Text = title, FontSize = 12, FontWeight = FontWeights.Medium, Foreground = UiHelpers.SecondaryTextBrush, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(titleText, 1);
        titleRow.Children.Add(titleText);

        var pctPill = UiHelpers.CreateBadge($"{ratio:0}%", tint, 10);
        Grid.SetColumn(pctPill, 2);
        titleRow.Children.Add(pctPill);
        stack.Children.Add(titleRow);

        var valRow = new Grid();
        valRow.Children.Add(new TextBlock
        {
            Text = display,
            FontFamily = UiHelpers.MonoFont,
            FontSize = 24,
            FontWeight = FontWeights.SemiBold,
            Foreground = exceeded ? UiHelpers.WarningBrush : null,
        });
        if (exceeded)
        {
            var warn = UiHelpers.Icon("\uE783", 18, UiHelpers.WarningBrush);
            warn.HorizontalAlignment = HorizontalAlignment.Right;
            warn.VerticalAlignment = VerticalAlignment.Center;
            valRow.Children.Add(warn);
        }
        stack.Children.Add(valRow);

        var bar = new ProgressBar
        {
            Maximum = 100,
            Value = ratio,
            Height = 6,
            Foreground = exceeded ? UiHelpers.WarningBrush : UiHelpers.AccentBrush,
        };
        stack.Children.Add(bar);

        var footRow = new Grid();
        footRow.Children.Add(new TextBlock { Text = footnote, FontSize = 11, Foreground = UiHelpers.SecondaryTextBrush });
        footRow.Children.Add(new TextBlock
        {
            Text = Strings.Get($"预算 {ByteFormatter.Format(limit)}", $"Limit {ByteFormatter.Format(limit)}"),
            FontFamily = UiHelpers.MonoFont,
            FontSize = 11,
            Foreground = UiHelpers.SecondaryTextBrush,
            HorizontalAlignment = HorizontalAlignment.Right,
        });
        stack.Children.Add(footRow);

        return new Border
        {
            Background = UiHelpers.CardBgBrush,
            BorderBrush = exceeded ? UiHelpers.WarningBrush : UiHelpers.CardStrokeBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(16, 14, 16, 14),
            Child = stack,
        };
    }

    private FrameworkElement BuildFileSection(InspectionReport report)
    {
        var grid = new Grid { RowSpacing = 10 };
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var caption = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        caption.Children.Add(new TextBlock { Text = Strings.Get("文件明细", "Files"), FontSize = 14, FontWeight = FontWeights.SemiBold });
        caption.Children.Add(new TextBlock
        {
            Text = _vm.Rows.Count == 0
                ? Strings.Get("0 / 0 个对象 · 按大小降序", "0 / 0 objects · sorted by size")
                : Strings.Get(
                    $"{_vm.VisibleRows.Count} / {_vm.Rows.Count} 个对象 · 按大小降序 · 选中文件查看推送前后的变化",
                    $"{_vm.VisibleRows.Count} / {_vm.Rows.Count} objects · sorted by size · select a row to preview"),
            FontSize = 12,
            Foreground = UiHelpers.SecondaryTextBrush,
            VerticalAlignment = VerticalAlignment.Center,
        });
        grid.Children.Add(caption);

        var tableBorder = new Border
        {
            Background = UiHelpers.CardBgBrush,
            BorderBrush = UiHelpers.CardStrokeBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            MinHeight = 140,
        };

        var tableGrid = new Grid();
        tableGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        tableGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var headerGrid = BuildTableRowLayout();
        headerGrid.Padding = new Thickness(14, 8, 14, 8);
        AddColText(headerGrid, 0, Strings.Get("文件", "File"), true);
        AddColText(headerGrid, 1, Strings.Get("变更", "Change"), true);
        AddColText(headerGrid, 2, Strings.Get("类型", "Kind"), true);
        AddColText(headerGrid, 3, Strings.Get("原始大小", "Raw Size"), true, HorizontalAlignment.Right);
        AddColText(headerGrid, 4, Strings.Get("预算", "Budget"), true, HorizontalAlignment.Right);

        var headerBorder = new Border
        {
            Background = UiHelpers.SubtleBgBrush,
            BorderBrush = UiHelpers.DividerBrush,
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = headerGrid,
        };
        tableGrid.Children.Add(headerBorder);

        var list = new ListView
        {
            SelectionMode = ListViewSelectionMode.Single,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(0),
        };
        var storageName = report.Lfs.RemoteStorageName;
        foreach (var row in _vm.VisibleRows)
        {
            var captured = row;
            var item = new ListViewItem
            {
                Tag = captured,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(14, 6, 14, 6),
                Content = BuildDataRow(captured, _vm.ChangeFor(captured), storageName),
                ContextFlyout = BuildFileContextMenu(captured),
            };
            list.Items.Add(item);
            if (_vm.SelectedRow?.Id == captured.Id)
                list.SelectedItem = item;
        }

        if (_vm.VisibleRows.Count == 0)
        {
            var empty = new TextBlock
            {
                Text = _vm.Rows.Count == 0
                    ? Strings.Get("本次范围没有新增文件内容对象", "No new file content objects in this range")
                    : Strings.Get("没有匹配的文件", "No matching files"),
                Foreground = UiHelpers.SecondaryTextBrush,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 24, 0, 24),
            };
            Grid.SetRow(empty, 1);
            tableGrid.Children.Add(empty);
        }
        else
        {
            Grid.SetRow(list, 1);
            tableGrid.Children.Add(list);
        }

        list.SelectionChanged += (_, _) =>
        {
            var row = (list.SelectedItem as ListViewItem)?.Tag as FileRow;
            _vm.SelectedRow = row;
            UpdateDetailHost(row);
        };

        tableBorder.Child = tableGrid;
        Grid.SetRow(tableBorder, 1);
        grid.Children.Add(tableBorder);

        var selectedStillVisible = _vm.SelectedRow is not null && _vm.VisibleRows.Any(r => r.Id == _vm.SelectedRow.Id);
        if (!selectedStillVisible && _vm.SelectedRow is not null)
        {
            _vm.SelectedRow = null;
            UpdateDetailHost(null);
        }
        return grid;
    }

    private void UpdateDetailHost(FileRow? row)
    {
        _detailHost.Children.Clear();
        if (row is null)
        {
            _detailHost.Height = 0;
            return;
        }
        _detailHost.Height = 320;
        _detailHost.Children.Add(new ChangeDetailControl(
            row,
            _vm.ChangeFor(row),
            _vm.CreateContentReader(),
            _vm.GetPreviewFilePath,
            _vm.Repository,
            _vm.Settings,
            () => _vm.SaveSettings()));
    }

    private static Grid BuildTableRowLayout()
    {
        var g = new Grid { ColumnSpacing = 12 };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(76) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(52) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(96) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
        return g;
    }

    private static void AddColText(Grid grid, int col, string text, bool isHeader, HorizontalAlignment align = HorizontalAlignment.Left)
    {
        var tb = new TextBlock
        {
            Text = text,
            FontSize = isHeader ? 11 : 12,
            FontWeight = isHeader ? FontWeights.Medium : FontWeights.Normal,
            Foreground = isHeader ? UiHelpers.SecondaryTextBrush : null,
            HorizontalAlignment = align,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(tb, col);
        grid.Children.Add(tb);
    }

    private MenuFlyout BuildFileContextMenu(FileRow row)
    {
        var menu = new MenuFlyout();
        menu.Items.Add(UiHelpers.CreateMenuItem(Strings.Get("复制相对路径", "Copy Relative Path"), "\uE8C8", () => UiHelpers.CopyToClipboard(row.DisplayPath)));
        menu.Items.Add(UiHelpers.CreateMenuItem(Strings.Get("复制对象 ID", "Copy Object ID"), "\uE8D2", () => UiHelpers.CopyToClipboard(row.Object.Oid)));

        var fullPath = _vm.Repository is not null && row.Object.Paths.Count > 0
            ? Path.GetFullPath(Path.Combine(_vm.Repository, row.Object.Paths[0]))
            : null;
        if (!string.IsNullOrEmpty(fullPath) && File.Exists(fullPath))
        {
            menu.Items.Add(new MenuFlyoutSeparator());
            menu.Items.Add(UiHelpers.CreateMenuItem(Strings.Get("在资源管理器中显示", "Show in Explorer"), "\uED25", () => UiHelpers.RevealInExplorer(fullPath)));
            menu.Items.Add(UiHelpers.CreateMenuItem(Strings.Get("外部打开", "Open Externally"), "\uE8A7", () => UiHelpers.OpenFileWithDefaultApp(fullPath)));
        }
        return menu;
    }

    private static Grid BuildDataRow(FileRow row, InspectionChange? change, string storageName)
    {
        var g = BuildTableRowLayout();

        var pathPanel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        pathPanel.Children.Add(UiHelpers.Icon(UiHelpers.FileGlyph(row.DisplayPath, row.Kind), 13, row.Kind == FileKind.Lfs ? UiHelpers.AccentBrush : UiHelpers.SecondaryTextBrush));
        pathPanel.Children.Add(new TextBlock
        {
            Text = row.DisplayPath,
            FontSize = 13,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        });
        ToolTipService.SetToolTip(pathPanel, string.Join("\n", row.Object.Paths));
        g.Children.Add(pathPanel);

        if (change is not null)
        {
            var badge = UiHelpers.CreateBadge(change.StatusLabel, UiHelpers.ChangeColor(change.Status));
            badge.HorizontalAlignment = HorizontalAlignment.Left;
            Grid.SetColumn(badge, 1);
            g.Children.Add(badge);
        }
        else
        {
            AddColText(g, 1, "—", false);
        }

        var kindTb = new TextBlock { Text = row.Kind.Label(), FontSize = 12, Foreground = UiHelpers.SecondaryTextBrush, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(kindTb, 2);
        g.Children.Add(kindTb);

        var sizeTb = new TextBlock
        {
            Text = ByteFormatter.Format(row.Object.Bytes),
            FontFamily = UiHelpers.MonoFont,
            FontSize = 12,
            FontWeight = row.Object.ExceedsFileLimit ? FontWeights.SemiBold : FontWeights.Normal,
            Foreground = row.Object.ExceedsFileLimit ? UiHelpers.WarningBrush : null,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(sizeTb, 3);
        g.Children.Add(sizeTb);

        FrameworkElement budgetEl;
        if (row.Object.OnRemote == true)
        {
            budgetEl = new TextBlock
            {
                Text = Strings.Get($"已在 {storageName}", $"In {storageName}"),
                FontSize = 12,
                Foreground = UiHelpers.SecondaryTextBrush,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
            };
        }
        else if (row.Object.ExceedsFileLimit)
        {
            var warn = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
            warn.Children.Add(UiHelpers.Icon("\uE783", 12, UiHelpers.WarningBrush));
            warn.Children.Add(new TextBlock { Text = Strings.Get("超限", "Over"), FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = UiHelpers.WarningBrush });
            budgetEl = warn;
        }
        else
        {
            budgetEl = new TextBlock { Text = "—", FontSize = 12, Foreground = UiHelpers.SecondaryTextBrush, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        }
        Grid.SetColumn(budgetEl, 4);
        g.Children.Add(budgetEl);

        return g;
    }

    private static FrameworkElement BuildFooter(InspectionReport report)
    {
        var stack = new StackPanel { Spacing = 6 };
        foreach (var warning in report.Warnings)
        {
            stack.Children.Add(new InfoBar
            {
                IsOpen = true,
                IsClosable = false,
                Severity = InfoBarSeverity.Informational,
                Message = warning,
            });
        }
        stack.Children.Add(new TextBlock
        {
            Text = Strings.Get(
                "已提交内容 · 同内容去重，历史版本分别统计 · 文件原始大小不等于压缩上传量",
                "Committed content · deduplicated by OID, history versions counted separately · raw size ≠ compressed upload"),
            FontSize = 11,
            Foreground = UiHelpers.TertiaryTextBrush,
        });
        return stack;
    }
}
