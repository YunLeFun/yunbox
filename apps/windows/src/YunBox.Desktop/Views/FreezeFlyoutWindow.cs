using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using Windows.UI;
using YunBox.Core;
using YunBox.Core.Models;
using YunBox.Desktop.Native;
using YunBox.Desktop.ViewModels;

namespace YunBox.Desktop.Views;

/// <summary>Borderless Windows 11 tray flyout showing freeze status, 24h timeline, 7-day week overview, and quick actions.</summary>
public sealed class FreezeFlyoutWindow : Window
{
    private readonly MainViewModel _main;
    private readonly FreezeViewModel _vm;
    private readonly Action _openMain;
    private readonly Action<string> _openEditor;
    private readonly Action _openSettings;
    private readonly Action _exitApp;
    private readonly StackPanel _body = new() { Spacing = 8 };
    private readonly Border _outer = new() { CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1), Padding = new Thickness(14) };
    private readonly HashSet<string> _expanded = new(StringComparer.OrdinalIgnoreCase);
    private int _openFlyoutCount;

    public FreezeFlyoutWindow(MainViewModel main, FreezeViewModel vm, Action openMain, Action<string> openEditor, Action openSettings, Action exitApp)
    {
        _main = main;
        _vm = vm;
        _openMain = openMain;
        _openEditor = openEditor;
        _openSettings = openSettings;
        _exitApp = exitApp;

        Title = "YunBox Freeze";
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
        _outer.Child = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _body };
        Content = _outer;

        Activated += (_, e) =>
        {
            if (e.WindowActivationState == WindowActivationState.Deactivated && _openFlyoutCount == 0)
                HideFlyout();
        };

        _vm.StateChanged += () => DispatcherQueue.TryEnqueue(Render);
    }

    public void ShowNearCursor(int cursorX, int cursorY)
    {
        _outer.RequestedTheme = WindowBackdropHelper.ResolveElementTheme(_main.Settings.Theme);
        var appWindow = WindowBackdropHelper.GetAppWindow(this);
        if (appWindow is not null)
        {
            var scale = WindowBackdropHelper.GetDpiScale(WindowBackdropHelper.GetHwnd(this));
            var display = DisplayArea.GetFromPoint(new PointInt32(cursorX, cursorY), DisplayAreaFallback.Primary);
            var work = display.WorkArea;
            var w = Math.Min((int)Math.Round(360 * scale), Math.Max(240, work.Width - 16));
            var h = Math.Min((int)Math.Round(560 * scale), Math.Max(200, work.Height - 16));
            appWindow.Resize(new SizeInt32(w, h));
            var x = Math.Clamp(cursorX - w / 2, work.X + 8, Math.Max(work.X + 8, work.X + work.Width - w - 8));
            var y = Math.Clamp(work.Y + work.Height - h - 8, work.Y + 8, Math.Max(work.Y + 8, work.Y + work.Height - h - 8));
            appWindow.Move(new PointInt32(x, y));
            appWindow.Show();
        }
        WindowBackdropHelper.BringToForeground(this);
        Render();
        _ = _vm.RefreshAllAsync();
    }

    public void HideFlyout()
    {
        _openFlyoutCount = 0;
        WindowBackdropHelper.GetAppWindow(this)?.Hide();
    }

    private MenuFlyout TrackFlyout(MenuFlyout flyout)
    {
        flyout.Opening += (_, _) => _openFlyoutCount++;
        flyout.Closed += (_, _) => _openFlyoutCount = Math.Max(0, _openFlyoutCount - 1);
        return flyout;
    }

    private void Render()
    {
        _body.Children.Clear();
        var st = _vm.CurrentStatus;
        var isFrozen = st?.Check.IsFrozen == true;
        var isPaused = st?.Check.Pause is not null;
        var tint = st is null ? Colors.Gray : isPaused ? Color.FromArgb(255, 0xD9, 0x77, 0x06) : isFrozen ? Color.FromArgb(255, 0xE5, 0x48, 0x4D) : Color.FromArgb(255, 0x1F, 0x9D, 0x55);

        // Header
        var header = new Grid();
        var brandRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        brandRow.Children.Add(UiHelpers.CreateBrandMark(22));
        brandRow.Children.Add(new TextBlock { Text = Strings.Get("推送时段", "Push Freeze"), FontSize = 14, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        var pillLabel = st is null ? Strings.Get("读取中", "Loading") : isPaused ? Strings.Get("已暂停", "Paused") : isFrozen ? Strings.Get("禁推中", "Frozen") : Strings.Get("可推送", "Open");
        brandRow.Children.Add(UiHelpers.CreateBadge(pillLabel, tint, 10));
        header.Children.Add(brandRow);

        var tools = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        if (_vm.IsLoading || _vm.IsApplying)
            tools.Children.Add(new ProgressRing { IsActive = true, Width = 14, Height = 14 });
        var refreshBtn = new Button { Content = UiHelpers.Icon("\uE72C", 12) };
        UiHelpers.ApplyButtonStyle(refreshBtn, "SubtleIconButtonStyle");
        refreshBtn.Click += async (_, _) => await _vm.RefreshAllAsync();
        tools.Children.Add(refreshBtn);

        var pauseBtn = new Button { Content = UiHelpers.Icon("\uE916", 12) };
        UiHelpers.ApplyButtonStyle(pauseBtn, "SubtleIconButtonStyle");
        ToolTipService.SetToolTip(pauseBtn, Strings.Get("暂停本机所有仓库的禁推时段（全局）", "Pause freeze windows for all repos on this machine (global)"));
        var pauseFlyout = TrackFlyout(new MenuFlyout());
        pauseFlyout.Items.Add(UiHelpers.CreateMenuItem(Strings.Get("本机所有仓库（全局）", "All repositories (global)"), "\uE774", () => { }, isEnabled: false));
        pauseFlyout.Items.Add(new MenuFlyoutSeparator());
        foreach (var opt in FreezePauseOption.All)
        {
            var captured = opt;
            pauseFlyout.Items.Add(UiHelpers.CreateMenuItem(captured.Title, "\uE916", () => _ = _vm.PauseAsync("global", captured, _vm.CurrentPath)));
        }
        if (_vm.GlobalPause is not null)
        {
            pauseFlyout.Items.Add(new MenuFlyoutSeparator());
            pauseFlyout.Items.Add(UiHelpers.CreateMenuItem(Strings.Get("恢复全局禁推时段", "Resume global freeze"), "\uE768", () => _ = _vm.ResumeAsync("global", _vm.CurrentPath)));
        }
        pauseBtn.Flyout = pauseFlyout;
        tools.Children.Add(pauseBtn);
        header.Children.Add(tools);
        _body.Children.Add(header);

        // Current status card
        var cardStack = new StackPanel { Spacing = 8 };
        var statusRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        statusRow.Children.Add(new Border
        {
            Width = 32,
            Height = 32,
            CornerRadius = new CornerRadius(16),
            Background = new SolidColorBrush(tint),
            Child = UiHelpers.Icon(isPaused ? "\uE769" : isFrozen ? "\uE7BA" : "\uE74A", 14, new SolidColorBrush(Colors.White)),
        });
        var titleText = st is null
            ? (_vm.CurrentError is null ? Strings.Get("正在读取…", "Loading…") : Strings.Get("无法读取禁推时段", "Unavailable"))
            : isPaused ? Strings.Get("现在可以推送（已暂停）", "Open (Paused)")
            : isFrozen ? Strings.Get("禁推中", "Frozen") : Strings.Get("现在可以推送", "Open to Push");
        var repoName = _main.Repository is not null ? Path.GetFileName(_main.Repository) : Strings.Get("未选择仓库", "No repo selected");
        var subText = st is null ? (_vm.CurrentError ?? repoName)
            : isFrozen ? $"{repoName} · {st.Check.OpensLabel}"
            : $"{repoName} · {(st.Windows.Count == 0 ? Strings.Get("未设置禁推时段", "No freeze windows") : Strings.Get("当前不在禁推时段", "Outside freeze window"))}";
        var textStack = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
        textStack.Children.Add(new TextBlock { Text = titleText, FontWeight = FontWeights.SemiBold, FontSize = 13 });
        textStack.Children.Add(new TextBlock { Text = subText, FontSize = 11, Foreground = UiHelpers.SecondaryTextBrush, TextWrapping = TextWrapping.Wrap });
        statusRow.Children.Add(textStack);
        cardStack.Children.Add(statusRow);

        if (st?.Check.Pause is { } pause)
        {
            var pr = new Grid();
            pr.Children.Add(new TextBlock { Text = $"{Strings.Get("已暂停", "Paused")} · {pause.FormatLabel()}", FontSize = 11, Foreground = UiHelpers.WarningBrush, VerticalAlignment = VerticalAlignment.Center });
            var resBtn = new Button { Content = Strings.Get("恢复", "Resume"), FontSize = 11, Padding = new Thickness(8, 2, 8, 2), HorizontalAlignment = HorizontalAlignment.Right };
            resBtn.Click += async (_, _) => await _vm.ResumeAsync(pause.Scope, _vm.CurrentPath);
            pr.Children.Add(resBtn);
            cardStack.Children.Add(pr);
        }

        if (st?.Week is { Count: > 0 } week)
        {
            cardStack.Children.Add(BuildDayBar(week[0], showNow: true, height: 8));
        }

        if (st is { IsUnenforced: true })
        {
            var warnRow = new Grid { ColumnSpacing = 6 };
            warnRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            warnRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            warnRow.Children.Add(new TextBlock { Text = Strings.Get("未安装 pre-push 包装层，规则暂不生效", "Hook not installed; rules not enforced"), FontSize = 11, Foreground = UiHelpers.WarningBrush, TextWrapping = TextWrapping.Wrap });
            if (st.Hook == "none")
            {
                var instBtn = new Button { Content = Strings.Get("安装", "Install"), FontSize = 11, Padding = new Thickness(8, 2, 8, 2) };
                instBtn.Click += async (_, _) => await _vm.InstallHookAsync(_vm.CurrentPath);
                Grid.SetColumn(instBtn, 1);
                warnRow.Children.Add(instBtn);
            }
            cardStack.Children.Add(warnRow);
        }

        _body.Children.Add(new Border
        {
            Background = UiHelpers.SubtleBgBrush,
            BorderBrush = UiHelpers.CardStrokeBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10),
            Child = cardStack,
        });

        // 7-day overview
        if (st?.Week is { } w7 && w7.Any(d => d.Spans.Count > 0))
        {
            _body.Children.Add(SectionTitle(Strings.Get("未来 7 天", "Next 7 Days")));
            for (var i = 0; i < w7.Count; i++)
            {
                var day = w7[i];
                var r = new Grid { ColumnSpacing = 8 };
                r.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(36) });
                r.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                r.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(48) });
                r.Children.Add(new TextBlock { Text = i == 0 ? Strings.Get("今天", "Today") : day.Label, FontSize = 11, FontWeight = i == 0 ? FontWeights.SemiBold : FontWeights.Normal, VerticalAlignment = VerticalAlignment.Center });
                var bar = BuildDayBar(day, showNow: i == 0, height: 6);
                Grid.SetColumn(bar, 1);
                r.Children.Add(bar);
                var hrs = day.FrozenMinutes == 0 ? "—" : $"{day.FrozenMinutes / 60.0:0.#}h";
                var ht = new TextBlock { Text = hrs, FontSize = 10, Foreground = UiHelpers.SecondaryTextBrush, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
                Grid.SetColumn(ht, 2);
                r.Children.Add(ht);
                _body.Children.Add(r);
            }
        }

        // Projects
        _body.Children.Add(new Border { Height = 1, Background = UiHelpers.DividerBrush, Margin = new Thickness(0, 4, 0, 2) });
        _body.Children.Add(SectionTitle(Strings.Get("项目", "Projects")));
        foreach (var path in _vm.ProjectPaths.Take(8))
            _body.Children.Add(BuildProjectRow(path));

        // Footer actions
        _body.Children.Add(new Border { Height = 1, Background = UiHelpers.DividerBrush, Margin = new Thickness(0, 4, 0, 2) });
        _body.Children.Add(FlyoutAction("\uE9E9", Strings.Get("编辑禁推时段…", "Edit Freeze Windows…"), () => { HideFlyout(); _openEditor(_vm.CurrentPath); }));
        _body.Children.Add(FlyoutCustomAction(UiHelpers.CreateBrandGlyph(13), Strings.Get("打开云匣", "Open YunBox"), () => { HideFlyout(); _openMain(); }));
        _body.Children.Add(FlyoutAction("\uE713", Strings.Get("设置…", "Settings…"), () => { HideFlyout(); _openSettings(); }));
        _body.Children.Add(FlyoutAction("\uE7E8", Strings.Get("退出云匣", "Exit YunBox"), () => { HideFlyout(); _exitApp(); }));
    }

    private FrameworkElement BuildProjectRow(string path)
    {
        var st = _vm.Statuses.GetValueOrDefault(path);
        var exp = _expanded.Contains(path);
        var stack = new StackPanel { Spacing = 4 };
        var btn = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Background = new SolidColorBrush(Colors.Transparent),
            BorderThickness = new Thickness(0),
            Padding = new Thickness(6, 4, 6, 4),
        };
        var row = new Grid { ColumnSpacing = 8 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var dotColor = st?.Check.IsFrozen == true ? UiHelpers.DangerBrush : st?.Check.Pause is not null ? UiHelpers.WarningBrush : st?.ProjectWindows.Count > 0 ? UiHelpers.AccentBrush : UiHelpers.SecondaryTextBrush;
        row.Children.Add(UiHelpers.Icon("\uE8B7", 13, dotColor));
        var txt = new StackPanel();
        txt.Children.Add(new TextBlock { Text = Path.GetFileName(path), FontSize = 12, FontWeight = FontWeights.Medium, TextTrimming = TextTrimming.CharacterEllipsis });
        var sub = st is null ? Strings.Get("正在读取…", "Loading…")
            : st.Check.IsFrozen ? Strings.Get("禁推中", "Frozen")
            : st.ProjectWindows.Count > 0 ? string.Join("; ", st.ProjectWindows.Select(w => w.Window))
            : Strings.Get("未设置项目规则", "No project rules");
        txt.Children.Add(new TextBlock { Text = sub, FontSize = 10, Foreground = UiHelpers.SecondaryTextBrush, TextTrimming = TextTrimming.CharacterEllipsis });
        Grid.SetColumn(txt, 1);
        row.Children.Add(txt);
        var chev = UiHelpers.Icon(exp ? "\uE70D" : "\uE76C", 10, UiHelpers.SecondaryTextBrush);
        Grid.SetColumn(chev, 2);
        row.Children.Add(chev);
        btn.Content = row;
        btn.Click += (_, _) => { if (!_expanded.Add(path)) _expanded.Remove(path); Render(); };
        stack.Children.Add(btn);

        if (exp)
        {
            var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(26, 0, 0, 4) };
            var presetBtn = new Button { Content = Strings.Get("预设", "Preset"), FontSize = 11, Padding = new Thickness(8, 2, 8, 2) };
            var fly = TrackFlyout(new MenuFlyout());
            foreach (var p in FreezePreset.All)
            {
                var captured = p;
                fly.Items.Add(UiHelpers.CreateMenuItem($"{captured.Title}　{captured.Rules}", "\uE916", () => _ = _vm.ApplyPresetAsync(captured, "local", path)));
            }
            fly.Items.Add(new MenuFlyoutSeparator());
            fly.Items.Add(UiHelpers.CreateMenuItem(Strings.Get("清除本仓库规则", "Clear local rules"), "\uE74D", () => _ = _vm.ClearAsync("local", path)));
            presetBtn.Flyout = fly;
            actions.Children.Add(presetBtn);

            var editBtn = new Button { Content = Strings.Get("编辑…", "Edit…"), FontSize = 11, Padding = new Thickness(8, 2, 8, 2) };
            editBtn.Click += (_, _) => { HideFlyout(); _openEditor(path); };
            actions.Children.Add(editBtn);
            stack.Children.Add(actions);
        }

        return stack;
    }

    private static FrameworkElement BuildDayBar(FreezeDay day, bool showNow, double height)
    {
        var canvas = new Grid { Height = height + 4, VerticalAlignment = VerticalAlignment.Center };
        canvas.Children.Add(new Border
        {
            Height = height,
            CornerRadius = new CornerRadius(height / 2),
            Background = new SolidColorBrush(Color.FromArgb(24, 128, 128, 128)),
        });

        var container = new Grid { Height = height };
        container.SizeChanged += (_, _) =>
        {
            container.Children.Clear();
            var w = container.ActualWidth;
            if (w <= 0) return;
            foreach (var span in day.Spans)
            {
                var startX = w * span.StartMinute / 1440.0;
                var segW = Math.Max(2, w * (span.EndMinute - span.StartMinute) / 1440.0);
                container.Children.Add(new Border
                {
                    Width = segW,
                    Height = height,
                    CornerRadius = new CornerRadius(height / 2),
                    Background = new SolidColorBrush(Color.FromArgb(200, 0xE5, 0x48, 0x4D)),
                    HorizontalAlignment = HorizontalAlignment.Left,
                    Margin = new Thickness(startX, 0, 0, 0),
                });
            }
            if (showNow)
            {
                var now = DateTime.Now;
                var x = w * (now.Hour * 60 + now.Minute) / 1440.0;
                container.Children.Add(new Border
                {
                    Width = 2,
                    Height = height + 4,
                    CornerRadius = new CornerRadius(1),
                    Background = UiHelpers.ResourceBrush("TextFillColorPrimaryBrush", Colors.White),
                    HorizontalAlignment = HorizontalAlignment.Left,
                    Margin = new Thickness(Math.Max(0, x - 1), -2, 0, -2),
                });
            }
        };
        canvas.Children.Add(container);
        return canvas;
    }

    private static TextBlock SectionTitle(string text) => new()
    {
        Text = text,
        FontSize = 11,
        FontWeight = FontWeights.SemiBold,
        Foreground = UiHelpers.SecondaryTextBrush,
        Margin = new Thickness(4, 2, 0, 0),
    };

    private static Button FlyoutAction(string glyph, string text, Action onClick) =>
        FlyoutCustomAction(UiHelpers.Icon(glyph, 12), text, onClick);

    private static Button FlyoutCustomAction(UIElement icon, string text, Action onClick)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        panel.Children.Add(icon);
        panel.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center, FontSize = 12 });
        var btn = new Button
        {
            Content = panel,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(8, 5, 8, 5),
        };
        UiHelpers.ApplyButtonStyle(btn, "FluentToolbarButtonStyle");
        btn.Click += (_, _) => onClick();
        return btn;
    }
}
