using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using Windows.System;
using Windows.UI;
using YunBox.Core;
using YunBox.Core.Models;
using YunBox.Desktop.Native;
using YunBox.Desktop.ViewModels;

namespace YunBox.Desktop.Views;

/// <summary>Borderless Windows 11 Fluent Acrylic tray context menu with brand header and cascading submenus.</summary>
public sealed class TrayMenuWindow : Window
{
    private readonly MainViewModel _main;
    private readonly FreezeViewModel _freeze;
    private readonly Action _openMain;
    private readonly Action _openFreezeFlyout;
    private readonly Action<string> _selectRepoAndOpen;
    private readonly Action<string> _openFreezeEditor;
    private readonly Action _refreshAll;
    private readonly Action _openSettings;
    private readonly Action _exitApp;

    private readonly Border _outer = new()
    {
        CornerRadius = new CornerRadius(10),
        BorderThickness = new Thickness(1),
        Padding = new Thickness(6),
    };
    private readonly StackPanel _body = new() { Spacing = 2 };
    private int _openFlyoutCount;

    public TrayMenuWindow(
        MainViewModel main,
        FreezeViewModel freeze,
        Action openMain,
        Action openFreezeFlyout,
        Action<string> selectRepoAndOpen,
        Action<string> openFreezeEditor,
        Action refreshAll,
        Action openSettings,
        Action exitApp)
    {
        _main = main;
        _freeze = freeze;
        _openMain = openMain;
        _openFreezeFlyout = openFreezeFlyout;
        _selectRepoAndOpen = selectRepoAndOpen;
        _openFreezeEditor = openFreezeEditor;
        _refreshAll = refreshAll;
        _openSettings = openSettings;
        _exitApp = exitApp;

        Title = "YunBox Tray Menu";
        WindowBackdropHelper.ApplyMicaOrAcrylic(this, preferAcrylic: true);
        WindowBackdropHelper.SetAppIcon(this);

        var appWindow = WindowBackdropHelper.GetAppWindow(this);
        if (appWindow?.Presenter is OverlappedPresenter presenter)
        {
            presenter.SetBorderAndTitleBar(false, false);
            presenter.IsResizable = false;
            presenter.IsMaximizable = false;
            presenter.IsMinimizable = false;
            presenter.IsAlwaysOnTop = true;
        }
        try { if (appWindow is not null) appWindow.IsShownInSwitchers = false; } catch { }

        _outer.BorderBrush = UiHelpers.CardStrokeBrush;
        _outer.Child = _body;
        _outer.KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Escape)
            {
                HideMenu();
                e.Handled = true;
            }
        };
        Content = _outer;

        Activated += (_, e) =>
        {
            if (e.WindowActivationState == WindowActivationState.Deactivated && _openFlyoutCount == 0)
                HideMenu();
        };

        _freeze.StateChanged += () => DispatcherQueue.TryEnqueue(() =>
        {
            if (WindowBackdropHelper.GetAppWindow(this)?.IsVisible == true)
                Render();
        });
    }

    public void ShowNearCursor(int cursorX, int cursorY)
    {
        _openFlyoutCount = 0;
        _outer.RequestedTheme = WindowBackdropHelper.ResolveElementTheme(_main.Settings.Theme);
        Render();

        var appWindow = WindowBackdropHelper.GetAppWindow(this);
        if (appWindow is not null)
        {
            var scale = WindowBackdropHelper.GetDpiScale(WindowBackdropHelper.GetHwnd(this));
            var display = DisplayArea.GetFromPoint(new PointInt32(cursorX, cursorY), DisplayAreaFallback.Primary);
            var work = display.WorkArea;
            var w = Math.Min((int)Math.Round(276 * scale), Math.Max(220, work.Width - 16));
            var h = Math.Min((int)Math.Round(396 * scale), Math.Max(200, work.Height - 16));
            appWindow.Resize(new SizeInt32(w, h));
            var x = Math.Clamp(cursorX - w / 2, work.X + 8, Math.Max(work.X + 8, work.X + work.Width - w - 8));
            var y = cursorY - h - 8;
            if (y < work.Y + 8)
                y = Math.Clamp(cursorY + 8, work.Y + 8, Math.Max(work.Y + 8, work.Y + work.Height - h - 8));
            appWindow.Move(new PointInt32(x, y));
            appWindow.Show();
        }
        WindowBackdropHelper.BringToForeground(this);
    }

    public void HideMenu()
    {
        _openFlyoutCount = 0;
        WindowBackdropHelper.GetAppWindow(this)?.Hide();
    }

    private void Render()
    {
        _body.Children.Clear();

        // Brand Header with live status pill
        var header = new Grid { Padding = new Thickness(8, 8, 8, 8), ColumnSpacing = 10 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        header.Children.Add(UiHelpers.CreateBrandMark(28));

        var infoStack = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
        infoStack.Children.Add(new TextBlock { Text = Strings.Get("云匣 YunBox", "YunBox"), FontSize = 13, FontWeight = FontWeights.SemiBold });
        var repoLabel = _main.Repository is not null ? Path.GetFileName(_main.Repository) : Strings.Get("未选择仓库", "No repository");
        infoStack.Children.Add(new TextBlock { Text = repoLabel, FontSize = 11, Foreground = UiHelpers.SecondaryTextBrush, TextTrimming = TextTrimming.CharacterEllipsis });
        Grid.SetColumn(infoStack, 1);
        header.Children.Add(infoStack);

        var (pillText, pillColor) = GetStatusPill();
        var pill = UiHelpers.CreateBadge(pillText, pillColor, 10);
        Grid.SetColumn(pill, 2);
        header.Children.Add(pill);
        _body.Children.Add(header);

        _body.Children.Add(MenuSeparator());

        // Primary actions
        _body.Children.Add(ActionRow(UiHelpers.CreateBrandGlyph(14), Strings.Get("打开云匣", "Open YunBox"), () => { HideMenu(); _openMain(); }));
        _body.Children.Add(ActionRow(UiHelpers.Icon("\uE916", 14), Strings.Get("推送时段状态…", "Freeze status…"), () => { HideMenu(); _openFreezeFlyout(); }));
        _body.Children.Add(ActionRow(UiHelpers.Icon("\uE72C", 14), Strings.Get("刷新全部状态", "Refresh all"), () => { HideMenu(); _refreshAll(); }));

        _body.Children.Add(MenuSeparator());

        // Submenu rows (Fluent cascading MenuFlyout)
        _body.Children.Add(SubMenuRow("\uE8B7", Strings.Get("最近仓库", "Recent Repos"), BuildRecentReposFlyout));
        _body.Children.Add(SubMenuRow("\uE769", Strings.Get("快速暂停禁推", "Quick Pause Freeze"), BuildPauseFlyout));
        _body.Children.Add(SubMenuRow("\uE790", Strings.Get("外观与语言", "Appearance & Language"), BuildAppearanceFlyout));

        _body.Children.Add(MenuSeparator());

        _body.Children.Add(ActionRow(UiHelpers.Icon("\uE713", 14), Strings.Get("设置…", "Settings…"), () => { HideMenu(); _openSettings(); }, "Ctrl+,"));
        _body.Children.Add(ActionRow(UiHelpers.Icon("\uE7E8", 14, UiHelpers.DangerBrush), Strings.Get("退出云匣", "Exit YunBox"), () => { HideMenu(); _exitApp(); }));
    }

    private (string Label, Color Color) GetStatusPill()
    {
        var st = _freeze.CurrentStatus;
        if (st is null)
            return (_freeze.CurrentError is null ? Strings.Get("读取中", "Loading") : Strings.Get("未知", "Unknown"), Colors.Gray);
        if (st.Check.Pause is not null)
            return (Strings.Get("已暂停", "Paused"), Color.FromArgb(255, 0xD9, 0x77, 0x06));
        if (st.Check.IsFrozen)
            return (Strings.Get("禁推中", "Frozen"), Color.FromArgb(255, 0xE5, 0x48, 0x4D));
        return (Strings.Get("可推送", "Open"), Color.FromArgb(255, 0x1F, 0x9D, 0x55));
    }

    private MenuFlyout BuildRecentReposFlyout()
    {
        var flyout = TrackFlyout(new MenuFlyout { Placement = FlyoutPlacementMode.RightEdgeAlignedTop });
        var pinned = _main.Recents.Pinned;
        var recent = _main.Recents.Paths;

        if (pinned.Count == 0 && recent.Count == 0)
        {
            flyout.Items.Add(UiHelpers.CreateMenuItem(Strings.Get("暂无最近仓库", "No recent repositories"), "\uE8B7", () => { }, isEnabled: false));
            return flyout;
        }

        foreach (var path in pinned)
        {
            var isCurrent = string.Equals(_main.Repository, path, StringComparison.OrdinalIgnoreCase);
            flyout.Items.Add(UiHelpers.CreateToggleMenuItem(Path.GetFileName(path), isCurrent, () => { HideMenu(); _selectRepoAndOpen(path); }, "\uE718"));
        }
        if (pinned.Count > 0 && recent.Count > 0)
            flyout.Items.Add(new MenuFlyoutSeparator());

        foreach (var path in recent.Take(8))
        {
            var isCurrent = string.Equals(_main.Repository, path, StringComparison.OrdinalIgnoreCase);
            flyout.Items.Add(UiHelpers.CreateToggleMenuItem(Path.GetFileName(path), isCurrent, () => { HideMenu(); _selectRepoAndOpen(path); }, "\uE8B7"));
        }
        return flyout;
    }

    private MenuFlyout BuildPauseFlyout()
    {
        var flyout = TrackFlyout(new MenuFlyout { Placement = FlyoutPlacementMode.RightEdgeAlignedTop });
        flyout.Items.Add(UiHelpers.CreateMenuItem(Strings.Get("本机所有仓库（全局）", "All repositories (global)"), "\uE774", () => { }, isEnabled: false));
        flyout.Items.Add(new MenuFlyoutSeparator());
        foreach (var opt in FreezePauseOption.All)
        {
            var captured = opt;
            flyout.Items.Add(UiHelpers.CreateMenuItem(captured.Title, "\uE916", () =>
            {
                HideMenu();
                _ = _freeze.PauseAsync("global", captured, _freeze.CurrentPath);
            }));
        }
        if (_freeze.GlobalPause is not null)
        {
            flyout.Items.Add(new MenuFlyoutSeparator());
            flyout.Items.Add(UiHelpers.CreateMenuItem(Strings.Get("恢复全局禁推时段", "Resume global freeze"), "\uE768", () =>
            {
                HideMenu();
                _ = _freeze.ResumeAsync("global", _freeze.CurrentPath);
            }));
        }
        flyout.Items.Add(new MenuFlyoutSeparator());
        flyout.Items.Add(UiHelpers.CreateMenuItem(Strings.Get("编辑禁推时段…", "Edit freeze windows…"), "\uE9E9", () =>
        {
            HideMenu();
            _openFreezeEditor(_freeze.CurrentPath);
        }));
        return flyout;
    }

    private MenuFlyout BuildAppearanceFlyout()
    {
        var flyout = TrackFlyout(new MenuFlyout { Placement = FlyoutPlacementMode.RightEdgeAlignedTop });

        var themeSub = UiHelpers.CreateSubMenu(Strings.Get("主题", "Theme"), "\uE790");
        foreach (var (id, label, glyph) in new[]
        {
            ("system", Strings.Get("跟随系统", "System"), "\uE770"),
            ("light", Strings.Get("浅色", "Light"), "\uE706"),
            ("dark", Strings.Get("深色", "Dark"), "\uE708"),
        })
        {
            var targetTheme = id;
            themeSub.Items.Add(UiHelpers.CreateToggleMenuItem(label, _main.Settings.Theme == targetTheme, () =>
            {
                _main.Settings.Theme = targetTheme;
                _main.NotifyThemeOrLanguageChanged();
                _outer.RequestedTheme = WindowBackdropHelper.ResolveElementTheme(_main.Settings.Theme);
                Render();
            }, glyph));
        }
        flyout.Items.Add(themeSub);

        var langSub = UiHelpers.CreateSubMenu(Strings.Get("语言", "Language"), "\uF2B7");
        foreach (var (id, label) in new[]
        {
            ("system", Strings.Get("跟随系统", "System")),
            ("zh-CN", "简体中文"),
            ("en-US", "English"),
        })
        {
            var targetLang = id;
            langSub.Items.Add(UiHelpers.CreateToggleMenuItem(label, _main.Settings.Language == targetLang, () =>
            {
                _main.Settings.Language = targetLang;
                _main.NotifyThemeOrLanguageChanged();
                Render();
            }));
        }
        flyout.Items.Add(langSub);
        return flyout;
    }

    private MenuFlyout TrackFlyout(MenuFlyout flyout)
    {
        flyout.Opening += (_, _) => _openFlyoutCount++;
        flyout.Closed += (_, _) => _openFlyoutCount = Math.Max(0, _openFlyoutCount - 1);
        return flyout;
    }

    private Button ActionRow(UIElement icon, string text, Action onClick, string? shortcut = null)
    {
        var row = new Grid { ColumnSpacing = 10 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var iconHost = new Grid { Width = 18, Height = 18, VerticalAlignment = VerticalAlignment.Center };
        iconHost.Children.Add(icon);
        row.Children.Add(iconHost);

        var label = new TextBlock { Text = text, FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(label, 1);
        row.Children.Add(label);

        if (!string.IsNullOrEmpty(shortcut))
        {
            var sc = new TextBlock { Text = shortcut, FontSize = 11, Foreground = UiHelpers.TertiaryTextBrush, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(sc, 2);
            row.Children.Add(sc);
        }

        var btn = new Button
        {
            Content = row,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(10, 7, 10, 7),
        };
        UiHelpers.ApplyButtonStyle(btn, "FluentToolbarButtonStyle");
        btn.Click += (_, _) => onClick();
        return btn;
    }

    private Button SubMenuRow(string glyph, string text, Func<MenuFlyout> flyoutFactory)
    {
        var row = new Grid { ColumnSpacing = 10 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        row.Children.Add(UiHelpers.Icon(glyph, 14));
        var label = new TextBlock { Text = text, FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(label, 1);
        row.Children.Add(label);
        var chev = UiHelpers.Icon("\uE76C", 10, UiHelpers.SecondaryTextBrush);
        Grid.SetColumn(chev, 2);
        row.Children.Add(chev);

        var btn = new Button
        {
            Content = row,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(10, 7, 10, 7),
        };
        UiHelpers.ApplyButtonStyle(btn, "FluentToolbarButtonStyle");
        btn.Click += (_, _) =>
        {
            var flyout = flyoutFactory();
            flyout.ShowAt(btn, new FlyoutShowOptions { Placement = FlyoutPlacementMode.RightEdgeAlignedTop });
        };
        return btn;
    }

    private static Border MenuSeparator() => new()
    {
        Height = 1,
        Background = UiHelpers.DividerBrush,
        Margin = new Thickness(8, 3, 8, 3),
    };
}
