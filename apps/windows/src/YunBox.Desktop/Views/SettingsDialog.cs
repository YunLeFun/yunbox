using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using YunBox.Core;
using YunBox.Core.Models;
using YunBox.Core.Services;
using YunBox.Desktop.ViewModels;

namespace YunBox.Desktop.Views;

public sealed class SettingsDialog : ContentDialog
{
    private readonly MainViewModel _main;
    private readonly Window _owner;
    private readonly Action _openOnboarding;
    private readonly Action<bool> _onTrayChanged;
    private readonly StackPanel _body = new() { Spacing = 16 };

    public SettingsDialog(MainViewModel main, Window owner, Action openOnboarding, Action<bool> onTrayChanged)
    {
        _main = main;
        _owner = owner;
        _openOnboarding = openOnboarding;
        _onTrayChanged = onTrayChanged;

        XamlRoot = owner.Content.XamlRoot;
        Title = Strings.Get("设置", "Settings");
        CloseButtonText = Strings.Get("完成", "Done");
        DefaultButton = ContentDialogButton.Close;

        var scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            MinWidth = 480,
            MaxHeight = 560,
            Content = _body,
        };
        Content = scroll;
        Render();
    }

    private void Render()
    {
        _body.Children.Clear();
        var s = _main.Settings;

        // Onboarding
        _body.Children.Add(Section(Strings.Get("推送保护", "Push Protection"), panel =>
        {
            var btn = new Button { Content = Strings.Get("打开新手引导…", "Open Setup Assistant…") };
            btn.Click += (_, _) => { Hide(); _openOnboarding(); };
            panel.Children.Add(btn);
            panel.Children.Add(new TextBlock { Text = Strings.Get("检查运行环境、选择仓库并管理本地或全局推送保护。", "Check local tools and manage local or global push protection."), FontSize = 12, Foreground = UiHelpers.SecondaryTextBrush });
        }));

        // Appearance & Language
        _body.Children.Add(Section(Strings.Get("外观与语言", "Appearance & Language"), panel =>
        {
            var themeCombo = new ComboBox { Header = Strings.Get("主题", "Theme"), MinWidth = 220 };
            themeCombo.Items.Add(new ComboBoxItem { Content = Strings.Get("跟随系统", "System"), Tag = "system" });
            themeCombo.Items.Add(new ComboBoxItem { Content = Strings.Get("浅色", "Light"), Tag = "light" });
            themeCombo.Items.Add(new ComboBoxItem { Content = Strings.Get("深色", "Dark"), Tag = "dark" });
            themeCombo.SelectedItem = themeCombo.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == s.Theme) ?? themeCombo.Items[0];
            themeCombo.SelectionChanged += (_, _) =>
            {
                s.Theme = (string)((ComboBoxItem)themeCombo.SelectedItem).Tag;
                _main.NotifyThemeOrLanguageChanged();
            };
            panel.Children.Add(themeCombo);

            var langCombo = new ComboBox { Header = Strings.Get("界面语言", "Language"), MinWidth = 220 };
            langCombo.Items.Add(new ComboBoxItem { Content = Strings.Get("跟随系统", "System"), Tag = "system" });
            langCombo.Items.Add(new ComboBoxItem { Content = "简体中文", Tag = "zh-CN" });
            langCombo.Items.Add(new ComboBoxItem { Content = "English", Tag = "en-US" });
            langCombo.SelectedItem = langCombo.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == s.Language) ?? langCombo.Items[0];
            langCombo.SelectionChanged += (_, _) =>
            {
                s.Language = (string)((ComboBoxItem)langCombo.SelectedItem).Tag;
                _main.NotifyThemeOrLanguageChanged();
                Title = Strings.Get("设置", "Settings");
                CloseButtonText = Strings.Get("完成", "Done");
                Render();
            };
            panel.Children.Add(langCombo);
        }));

        // Budgets
        _body.Children.Add(Section(Strings.Get("检查预算", "Inspection Budgets"), panel =>
        {
            var overrideToggle = new ToggleSwitch { Header = Strings.Get("为客户端单独设置预算", "Override Git config budgets"), IsOn = s.OverrideLimits };
            overrideToggle.Toggled += (_, _) => { s.OverrideLimits = overrideToggle.IsOn; _main.SaveSettings(); Render(); };
            panel.Children.Add(overrideToggle);

            if (s.OverrideLimits)
            {
                panel.Children.Add(BuildBudgetRow(Strings.Get("Git pack", "Git pack"), BudgetSettingKind.Git, s.GitLimit, v => { s.GitLimit = v; _main.SaveSettings(); }));
                panel.Children.Add(BuildBudgetRow(Strings.Get("LFS 候选总量", "LFS candidates"), BudgetSettingKind.Lfs, s.LfsLimit, v => { s.LfsLimit = v; _main.SaveSettings(); }));
                panel.Children.Add(BuildBudgetRow(Strings.Get("单个文件", "Single file"), BudgetSettingKind.File, s.FileLimit, v => { s.FileLimit = v; _main.SaveSettings(); }));

                var resetBtn = new Button { Content = Strings.Get("全部恢复默认", "Reset Defaults"), HorizontalAlignment = HorizontalAlignment.Right };
                resetBtn.Click += (_, _) =>
                {
                    s.GitLimit = BudgetSettingKind.Git.DefaultValue().Argument;
                    s.LfsLimit = BudgetSettingKind.Lfs.DefaultValue().Argument;
                    s.FileLimit = BudgetSettingKind.File.DefaultValue().Argument;
                    _main.SaveSettings();
                    Render();
                };
                panel.Children.Add(resetBtn);
            }
            else
            {
                panel.Children.Add(new TextBlock
                {
                    Text = Strings.Get("遵循仓库和全局的 YunBox Git 配置；未配置时使用 900 KiB / 100 MiB / 10 MiB。", "Follows repository/global Git config; defaults to 900 KiB / 100 MiB / 10 MiB."),
                    FontSize = 12,
                    Foreground = UiHelpers.SecondaryTextBrush,
                    TextWrapping = TextWrapping.Wrap,
                });
            }
        }));

        // System tray
        _body.Children.Add(Section(Strings.Get("系统托盘", "System Tray"), panel =>
        {
            var trayToggle = new ToggleSwitch { Header = Strings.Get("在系统托盘显示禁推状态", "Show freeze status in system tray"), IsOn = s.ShowTrayIcon };
            trayToggle.Toggled += (_, _) =>
            {
                s.ShowTrayIcon = trayToggle.IsOn;
                _main.SaveSettings();
                _onTrayChanged(s.ShowTrayIcon);
            };
            panel.Children.Add(trayToggle);
        }));

        // Node.js runtime
        _body.Children.Add(Section("Node.js", panel =>
        {
            var nodeBox = new TextBox { Header = Strings.Get("可执行文件路径", "Executable path"), Text = s.NodePath, PlaceholderText = Strings.Get("自动查找", "Auto-detect") };
            nodeBox.TextChanged += (_, _) => { s.NodePath = nodeBox.Text; _main.SaveSettings(); };
            panel.Children.Add(nodeBox);

            var btns = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            var pick = new Button { Content = Strings.Get("选择 node.exe…", "Browse node.exe…") };
            pick.Click += async (_, _) =>
            {
                var file = await UiHelpers.PickExecutableAsync(_owner, ".exe");
                if (file is not null) { s.NodePath = file; _main.SaveSettings(); Render(); }
            };
            var clear = new Button { Content = Strings.Get("恢复自动查找", "Auto"), IsEnabled = !string.IsNullOrEmpty(s.NodePath) };
            clear.Click += (_, _) => { s.NodePath = ""; _main.SaveSettings(); Render(); };
            btns.Children.Add(pick);
            btns.Children.Add(clear);
            panel.Children.Add(btns);

            try
            {
                var client = InspectionClient.ResolveBundled(s.NodePath);
                var ok = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
                ok.Children.Add(UiHelpers.Icon("\uE73E", 12, UiHelpers.SuccessBrush));
                ok.Children.Add(new TextBlock { Text = $"{client.NodePath}", FontSize = 11, Foreground = UiHelpers.SecondaryTextBrush, IsTextSelectionEnabled = true });
                panel.Children.Add(ok);
            }
            catch (Exception ex)
            {
                var bad = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
                bad.Children.Add(UiHelpers.Icon("\uE7BA", 12, UiHelpers.WarningBrush));
                bad.Children.Add(new TextBlock { Text = ex.Message, FontSize = 11, Foreground = UiHelpers.WarningBrush, TextWrapping = TextWrapping.Wrap });
                panel.Children.Add(bad);
            }
        }));
    }

    private FrameworkElement BuildBudgetRow(string label, BudgetSettingKind kind, string raw, Action<string> onChanged)
    {
        var current = ByteBudget.Parse(raw) ?? kind.DefaultValue();
        var row = new Grid { ColumnSpacing = 8 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(86) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(82) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        row.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, FontSize = 13 });

        var amountBox = new TextBox { Text = current.Amount.ToString(), TextAlignment = TextAlignment.Right };
        var unitCombo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var u in Enum.GetValues<ByteUnit>())
            unitCombo.Items.Add(new ComboBoxItem { Content = u.Label(), Tag = u });
        unitCombo.SelectedItem = unitCombo.Items.Cast<ComboBoxItem>().First(i => (ByteUnit)i.Tag == current.Unit);

        void Commit()
        {
            if (long.TryParse(amountBox.Text.Trim(), out var amt) && unitCombo.SelectedItem is ComboBoxItem ci)
                onChanged(ByteBudget.Clamped(amt, (ByteUnit)ci.Tag).Argument);
        }

        amountBox.TextChanged += (_, _) => Commit();
        unitCombo.SelectionChanged += (_, _) => Commit();

        Grid.SetColumn(amountBox, 1);
        Grid.SetColumn(unitCombo, 2);
        row.Children.Add(amountBox);
        row.Children.Add(unitCombo);

        var presetBtn = new Button { Content = UiHelpers.Icon("\uE712", 12) };
        var flyout = new MenuFlyout();
        foreach (var p in kind.Presets())
        {
            var item = new MenuFlyoutItem { Text = p == kind.DefaultValue() ? $"{p.Label} ({Strings.Get("默认", "Default")})" : p.Label };
            item.Click += (_, _) => { onChanged(p.Argument); Render(); };
            flyout.Items.Add(item);
        }
        presetBtn.Flyout = flyout;
        Grid.SetColumn(presetBtn, 3);
        row.Children.Add(presetBtn);
        return row;
    }

    private static Border Section(string title, Action<StackPanel> build)
    {
        var stack = new StackPanel { Spacing = 8 };
        stack.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, FontSize = 13 });
        build(stack);
        return new Border
        {
            Background = UiHelpers.SubtleBgBrush,
            BorderBrush = UiHelpers.CardStrokeBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(14, 12, 14, 12),
            Child = stack,
        };
    }
}
