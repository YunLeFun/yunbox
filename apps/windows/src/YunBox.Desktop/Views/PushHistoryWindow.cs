using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using YunBox.Core;
using YunBox.Core.Models;
using YunBox.Desktop.Native;
using YunBox.Desktop.ViewModels;

namespace YunBox.Desktop.Views;

public sealed class PushHistoryWindow : Window
{
    private readonly MainViewModel _main;
    private readonly PushHistoryViewModel _vm;
    private readonly ComboBox _projectPicker = new() { MinWidth = 280 };
    private readonly StackPanel _listHost = new() { Spacing = 4 };
    private readonly TextBlock _footerFile = new() { FontSize = 11, Foreground = UiHelpers.SecondaryTextBrush, IsTextSelectionEnabled = true };
    private readonly TextBlock _errorText = new() { Foreground = UiHelpers.WarningBrush, Visibility = Visibility.Collapsed, TextWrapping = TextWrapping.Wrap };
    private readonly ProgressRing _spinner = new() { IsActive = false, Width = 18, Height = 18 };
    private readonly Grid _root = new();

    public PushHistoryWindow(MainViewModel main, string? initialProject = null)
    {
        _main = main;
        _vm = new PushHistoryViewModel(main) { SelectedProject = initialProject };

        Title = Strings.Get("推送保护历史 · 云匣", "Push Protection History · YunBox");
        WindowBackdropHelper.ApplyMicaOrAcrylic(this);
        WindowBackdropHelper.SetAppIcon(this);
        WindowBackdropHelper.ResizeAndCenter(this, 1020, 620);
        WindowBackdropHelper.InstallMinSize(this, 760, 420);

        _root.RequestedTheme = WindowBackdropHelper.ResolveElementTheme(_main.Settings.Theme);
        _root.Padding = new Thickness(20, 16, 20, 16);
        _root.RowSpacing = 12;
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var toolbar = new Grid { ColumnSpacing = 10 };
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _projectPicker.SelectionChanged += (_, _) =>
        {
            if (_projectPicker.SelectedItem is ComboBoxItem item)
            {
                _vm.SelectedProject = item.Tag as string;
                RenderList();
            }
        };
        toolbar.Children.Add(_projectPicker);

        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        right.Children.Add(_spinner);
        var refreshBtn = UiHelpers.IconTextButton("\uE72C", Strings.Get("刷新", "Refresh"), compact: true);
        refreshBtn.Click += async (_, _) => { await _vm.RefreshAsync(); RenderAll(); };
        right.Children.Add(refreshBtn);

        var clearBtn = UiHelpers.IconTextButton("\uE74D", Strings.Get("清理历史", "Clear"), compact: true);
        var flyout = new MenuFlyout();
        var clearCurrent = new MenuFlyoutItem { Text = Strings.Get("清理当前项目历史…", "Clear selected project…") };
        clearCurrent.Click += async (_, _) =>
        {
            if (_vm.SelectedProject is not null) await ConfirmAndClearAsync(_vm.SelectedProject);
        };
        var clearAll = new MenuFlyoutItem { Text = Strings.Get("清理全部历史…", "Clear all history…") };
        clearAll.Click += async (_, _) => await ConfirmAndClearAsync(null);
        flyout.Items.Add(clearCurrent);
        flyout.Items.Add(clearAll);
        clearBtn.Flyout = flyout;
        right.Children.Add(clearBtn);

        Grid.SetColumn(right, 2);
        toolbar.Children.Add(right);
        _root.Children.Add(toolbar);

        Grid.SetRow(_errorText, 1);
        _root.Children.Add(_errorText);

        var tableCard = new Border
        {
            Background = UiHelpers.CardBgBrush,
            BorderBrush = UiHelpers.CardStrokeBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Child = new Grid
            {
                RowDefinitions =
                {
                    new RowDefinition { Height = GridLength.Auto },
                    new RowDefinition { Height = new GridLength(1, GridUnitType.Star) },
                },
                Children =
                {
                    BuildHeader(),
                },
            },
        };
        var tableGrid = (Grid)tableCard.Child;
        var scroller = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _listHost, Padding = new Thickness(0, 4, 0, 4) };
        Grid.SetRow(scroller, 1);
        tableGrid.Children.Add(scroller);
        Grid.SetRow(tableCard, 2);
        _root.Children.Add(tableCard);

        var footer = new StackPanel { Spacing = 2 };
        footer.Children.Add(new TextBlock
        {
            Text = Strings.Get("记录仅保存在本机，保留最近 90 天，每项目最多 200 条，全部最多 5000 条。", "Stored locally only: 90 days, up to 200 per repo, 5,000 total."),
            FontSize = 11,
            Foreground = UiHelpers.SecondaryTextBrush,
        });
        footer.Children.Add(_footerFile);
        Grid.SetRow(footer, 3);
        _root.Children.Add(footer);

        Content = _root;
        _ = LoadAsync();
    }

    private async Task LoadAsync()
    {
        await _vm.RefreshAsync();
        RenderAll();
    }

    private async Task ConfirmAndClearAsync(string? project)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = _root.XamlRoot,
            Title = project is null
                ? Strings.Get("清理全部本机推送历史？", "Clear all push history?")
                : Strings.Get("清理当前项目的推送历史？", "Clear this project's push history?"),
            Content = Strings.Get("清理后无法恢复历史记录。推送保护、Git 配置、素材和密钥不会被修改。", "History cannot be recovered. Hooks, Git config, assets, and keys are untouched."),
            PrimaryButtonText = Strings.Get("清理历史", "Clear"),
            CloseButtonText = Strings.Get("取消", "Cancel"),
            DefaultButton = ContentDialogButton.Close,
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            await _vm.ClearAsync(project);
            RenderAll();
        }
    }

    private void RenderAll()
    {
        _spinner.IsActive = _vm.IsBusy;
        _errorText.Visibility = string.IsNullOrEmpty(_vm.Error) ? Visibility.Collapsed : Visibility.Visible;
        _errorText.Text = _vm.Error ?? "";
        _footerFile.Text = _vm.Report?.File ?? "";

        var current = _vm.SelectedProject;
        _projectPicker.Items.Clear();
        _projectPicker.Items.Add(new ComboBoxItem { Content = Strings.Get("全部项目", "All Projects"), Tag = null });
        foreach (var p in _vm.Projects)
            _projectPicker.Items.Add(new ComboBoxItem { Content = $"{Path.GetFileName(p)} — {Path.GetDirectoryName(p)}", Tag = p });
        _projectPicker.SelectedItem = _projectPicker.Items.Cast<ComboBoxItem>().FirstOrDefault(i => string.Equals(i.Tag as string, current, StringComparison.OrdinalIgnoreCase)) ?? _projectPicker.Items[0];

        RenderList();
    }

    private void RenderList()
    {
        _listHost.Children.Clear();
        var entries = _vm.FilteredEntries;
        if (entries.Count == 0)
        {
            _listHost.Children.Add(new TextBlock
            {
                Text = Strings.Get("暂无推送保护历史", "No push protection history yet"),
                Foreground = UiHelpers.SecondaryTextBrush,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 48, 0, 48),
            });
            return;
        }

        foreach (var entry in entries)
        {
            var g = RowLayout();
            g.Padding = new Thickness(14, 8, 14, 8);
            g.Children.Add(new TextBlock { Text = entry.At.LocalDateTime.ToString("yyyy-MM-dd HH:mm:ss"), FontFamily = UiHelpers.MonoFont, FontSize = 11, VerticalAlignment = VerticalAlignment.Center });
            var proj = new TextBlock { Text = Path.GetFileName(entry.Root), FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            ToolTipService.SetToolTip(proj, entry.Root);
            Grid.SetColumn(proj, 1);
            g.Children.Add(proj);
            var reason = new TextBlock { Text = entry.ReasonLabel, FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(reason, 2);
            g.Children.Add(reason);

            var outPanel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
            var (glyph, brush) = entry.Outcome switch
            {
                "continued" => ("\uE73E", UiHelpers.AccentBrush),
                "cancelled" => ("\uE711", UiHelpers.WarningBrush),
                _ => ("\uE7BA", UiHelpers.WarningBrush),
            };
            outPanel.Children.Add(UiHelpers.Icon(glyph, 12, brush));
            outPanel.Children.Add(new TextBlock { Text = entry.OutcomeLabel, FontSize = 12, Foreground = brush });
            Grid.SetColumn(outPanel, 3);
            g.Children.Add(outPanel);

            var desc = new StackPanel { Spacing = 2 };
            desc.Children.Add(new TextBlock { Text = entry.Summary, FontSize = 12, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true });
            if (!string.IsNullOrEmpty(entry.Note))
                desc.Children.Add(new TextBlock { Text = Strings.Get($"用户说明：{entry.Note}", $"Note: {entry.Note}"), FontSize = 11, Foreground = UiHelpers.SecondaryTextBrush, IsTextSelectionEnabled = true });
            Grid.SetColumn(desc, 4);
            g.Children.Add(desc);

            _listHost.Children.Add(new Border
            {
                BorderBrush = UiHelpers.DividerBrush,
                BorderThickness = new Thickness(0, 0, 0, 1),
                Child = g,
            });
        }
    }

    private static FrameworkElement BuildHeader()
    {
        var g = RowLayout();
        g.Padding = new Thickness(14, 8, 14, 8);
        string[] labels = [Strings.Get("时间", "Time"), Strings.Get("项目", "Project"), Strings.Get("原因", "Reason"), Strings.Get("结果", "Outcome"), Strings.Get("说明", "Details")];
        for (var i = 0; i < labels.Length; i++)
        {
            var tb = new TextBlock { Text = labels[i], FontSize = 11, FontWeight = FontWeights.Medium, Foreground = UiHelpers.SecondaryTextBrush };
            Grid.SetColumn(tb, i);
            g.Children.Add(tb);
        }
        return new Border
        {
            Background = UiHelpers.SubtleBgBrush,
            BorderBrush = UiHelpers.DividerBrush,
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = g,
        };
    }

    private static Grid RowLayout()
    {
        var g = new Grid { ColumnSpacing = 12 };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(148) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(140) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(90) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        return g;
    }
}
