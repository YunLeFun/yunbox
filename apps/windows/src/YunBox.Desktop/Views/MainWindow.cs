using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.System;
using YunBox.Core;
using YunBox.Core.Models;
using YunBox.Core.Services;
using YunBox.Desktop.Native;
using YunBox.Desktop.ViewModels;

namespace YunBox.Desktop.Views;

public sealed class MainWindow : Window
{
    private readonly MainViewModel _vm;
    private readonly AssetTypesViewModel _types;
    private readonly FreezeViewModel _freeze;
    private readonly TrayIconManager _tray;
    private FreezeFlyoutWindow? _flyout;
    private TrayMenuWindow? _trayMenu;

    private readonly Grid _root = new();
    private readonly Grid _titleBar = new() { Height = 44 };
    private readonly Border _dragRegion = new() { Background = new SolidColorBrush(Colors.Transparent) };
    private readonly StackPanel _sidebarHost = new() { Spacing = 4 };
    private readonly Grid _detailHost = new();
    private readonly Grid _repoHeaderHost = new();
    private readonly Grid _bannerHost = new();
    private readonly StackPanel _toolbarHost = new() { Orientation = Orientation.Horizontal, Spacing = 6 };
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _freezeTimer;
    private bool _onboardingShownThisLaunch;
    private bool _dialogOpen;
    private Func<Task>? _pendingDialogAction;

    public MainWindow(MainViewModel vm, AssetTypesViewModel types, FreezeViewModel freeze, TrayIconManager tray)
    {
        _vm = vm;
        _types = types;
        _freeze = freeze;
        _tray = tray;

        Title = Strings.Get("云匣 YunBox", "YunBox");
        WindowBackdropHelper.ApplyMicaOrAcrylic(this);
        WindowBackdropHelper.SetAppIcon(this);
        WindowBackdropHelper.ResizeAndCenter(this, 1180, 780);
        WindowBackdropHelper.InstallMinSize(this, 880, 580);

        BuildLayout();
        ApplyTheme();
        WindowBackdropHelper.ConfigureTitleBar(this, _dragRegion, WindowBackdropHelper.IsEffectiveDark(_vm.Settings.Theme));

        _freezeTimer = DispatcherQueue.CreateTimer();
        _freezeTimer.Interval = TimeSpan.FromSeconds(60);
        _freezeTimer.Tick += (_, _) => _ = _freeze.RefreshAllAsync();
        _freezeTimer.Start();
        Closed += (_, _) => _freezeTimer.Stop();

        _vm.StateChanged += () => DispatcherQueue.TryEnqueue(RenderDetail);
        _vm.RepositoryListChanged += () => DispatcherQueue.TryEnqueue(RenderSidebar);
        _vm.ThemeOrLanguageChanged += () => DispatcherQueue.TryEnqueue(() =>
        {
            ApplyTheme();
            RenderAll();
        });
        _types.StateChanged += () => DispatcherQueue.TryEnqueue(RenderRepoHeader);
        _freeze.StateChanged += () => DispatcherQueue.TryEnqueue(UpdateTrayState);

        Activated += (_, e) =>
        {
            if (e.WindowActivationState != WindowActivationState.Deactivated)
            {
                _vm.RefreshBlockedPushes();
                _vm.ImportUsedRepositories();
            }
        };

        // Drag and drop folder onto window
        _root.AllowDrop = true;
        _root.DragOver += (_, e) =>
        {
            e.AcceptedOperation = DataPackageOperation.Copy;
        };
        _root.Drop += async (_, e) =>
        {
            if (e.DataView.Contains(StandardDataFormats.StorageItems))
            {
                var items = await e.DataView.GetStorageItemsAsync();
                var folder = items.OfType<StorageFolder>().FirstOrDefault();
                if (folder is not null)
                    SelectRepository(folder.Path);
            }
        };

        // Keyboard shortcuts: Ctrl+O, Ctrl+R, Ctrl+Shift+C, Ctrl+1..9
        _root.KeyDown += HandleKeyDown;

        WireTray();
        RenderAll();
        _ = _freeze.RefreshAllAsync();

        _root.Loaded += async (_, _) =>
        {
            if (!_onboardingShownThisLaunch && !_vm.Settings.HasSeenOnboarding)
            {
                _onboardingShownThisLaunch = true;
                _vm.Settings.HasSeenOnboarding = true;
                _vm.SaveSettings();
                await ShowOnboardingAsync();
            }
        };
    }

    private void WireTray()
    {
        _tray.LeftClicked += () => DispatcherQueue.TryEnqueue(ToggleFlyout);
        _tray.RightClicked += (x, y) => DispatcherQueue.TryEnqueue(() => ShowTrayMenu(x, y));
        _tray.OpenMainRequested += () => DispatcherQueue.TryEnqueue(() => WindowBackdropHelper.BringToForeground(this));
        _tray.RefreshRequested += () => DispatcherQueue.TryEnqueue(() => { _ = _freeze.RefreshAllAsync(); _ = _vm.InspectAsync(); });
        _tray.EditFreezeRequested += () => DispatcherQueue.TryEnqueue(() => OpenFreezeEditor(_freeze.CurrentPath));
        _tray.SettingsRequested += () => DispatcherQueue.TryEnqueue(async () =>
        {
            WindowBackdropHelper.BringToForeground(this);
            await ShowSettingsAsync();
        });
        _tray.ExitRequested += () => DispatcherQueue.TryEnqueue(() => Application.Current.Exit());

        if (_vm.Settings.ShowTrayIcon)
            _tray.Show();
    }

    private void ToggleFlyout()
    {
        _trayMenu?.HideMenu();
        _flyout ??= new FreezeFlyoutWindow(
            _vm, _freeze,
            () => WindowBackdropHelper.BringToForeground(this),
            OpenFreezeEditor,
            () => { WindowBackdropHelper.BringToForeground(this); _ = ShowSettingsAsync(); },
            () => Application.Current.Exit());

        var (x, y) = _tray.GetCursorPos();
        _flyout.ShowNearCursor(x, y);
    }

    private void ShowTrayMenu(int cursorX, int cursorY)
    {
        _flyout?.HideFlyout();
        _trayMenu ??= new TrayMenuWindow(
            _vm, _freeze,
            () => WindowBackdropHelper.BringToForeground(this),
            () =>
            {
                _flyout ??= new FreezeFlyoutWindow(
                    _vm, _freeze,
                    () => WindowBackdropHelper.BringToForeground(this),
                    OpenFreezeEditor,
                    () => { WindowBackdropHelper.BringToForeground(this); _ = ShowSettingsAsync(); },
                    () => Application.Current.Exit());
                _flyout.ShowNearCursor(cursorX, cursorY);
            },
            path => { SelectRepository(path); WindowBackdropHelper.BringToForeground(this); },
            OpenFreezeEditor,
            () => { _ = _freeze.RefreshAllAsync(); _ = _vm.InspectAsync(); },
            () => { WindowBackdropHelper.BringToForeground(this); _ = ShowSettingsAsync(); },
            () => Application.Current.Exit());

        _trayMenu.ShowNearCursor(cursorX, cursorY);
    }

    private void UpdateTrayState()
    {
        var frozen = _freeze.IsFrozen;
        var hasError = _freeze.CurrentStatus is null && _freeze.CurrentError is not null;
        var tip = frozen
            ? Strings.Get("云匣 YunBox — 禁推中", "YunBox — Push Frozen")
            : hasError
                ? Strings.Get("云匣 YunBox — 禁推状态未知", "YunBox — Freeze Status Unavailable")
                : Strings.Get("云匣 YunBox — 可以推送", "YunBox — Open to Push");
        _tray.UpdateState(frozen, tip);
    }

    private void BuildLayout()
    {
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // TitleBar
        _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // Body

        // Title bar drag region + branding + toolbar
        _titleBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _titleBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _titleBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _titleBar.Padding = new Thickness(16, 0, 148, 0); // Leave space for Win11 caption buttons

        var brandContent = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        brandContent.Children.Add(UiHelpers.CreateBrandMark(22));
        brandContent.Children.Add(new TextBlock { Text = Strings.Get("云匣 YunBox", "YunBox"), FontSize = 13, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        brandContent.Children.Add(UiHelpers.Icon("\uE70D", 9, UiHelpers.SecondaryTextBrush));

        var brandBtn = new Button
        {
            Content = brandContent,
            Padding = new Thickness(8, 4, 8, 4),
            VerticalAlignment = VerticalAlignment.Center,
            Flyout = BuildBrandAppMenu(),
        };
        UiHelpers.ApplyButtonStyle(brandBtn, "SubtleIconButtonStyle");
        ToolTipService.SetToolTip(brandBtn, Strings.Get("云匣菜单", "YunBox menu"));
        _titleBar.Children.Add(brandBtn);

        Grid.SetColumn(_dragRegion, 1);
        _titleBar.Children.Add(_dragRegion);

        Grid.SetColumn(_toolbarHost, 2);
        _toolbarHost.VerticalAlignment = VerticalAlignment.Center;
        _titleBar.Children.Add(_toolbarHost);

        _root.Children.Add(_titleBar);

        // Main split: Sidebar (248px on Mica BaseAlt) | Elevated Layer surface
        var body = new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(248) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var sidebarContainer = new Grid { Padding = new Thickness(10, 8, 10, 10) };
        sidebarContainer.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        sidebarContainer.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var sideScroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _sidebarHost };
        sidebarContainer.Children.Add(sideScroll);

        var sideFooter = new Grid { Padding = new Thickness(6, 10, 4, 2) };
        var footBrand = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7, VerticalAlignment = VerticalAlignment.Center };
        footBrand.Children.Add(UiHelpers.CreateBrandGlyph(14, UiHelpers.SecondaryTextBrush));
        footBrand.Children.Add(new TextBlock { Text = $"YunBox {UiHelpers.AppVersionLabel}", FontSize = 12, Foreground = UiHelpers.SecondaryTextBrush, VerticalAlignment = VerticalAlignment.Center });
        sideFooter.Children.Add(footBrand);
        var settingsIcon = new Button
        {
            Content = UiHelpers.Icon("\uE713", 14, UiHelpers.SecondaryTextBrush),
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        UiHelpers.ApplyButtonStyle(settingsIcon, "SubtleIconButtonStyle");
        ToolTipService.SetToolTip(settingsIcon, Strings.Get("设置 (Ctrl+,)", "Settings (Ctrl+,)"));
        settingsIcon.Click += async (_, _) => await ShowSettingsAsync();
        sideFooter.Children.Add(settingsIcon);
        Grid.SetRow(sideFooter, 1);
        sidebarContainer.Children.Add(sideFooter);
        body.Children.Add(sidebarContainer);

        var rightPane = new Grid();
        rightPane.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Repo header
        rightPane.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Status banner
        rightPane.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // Report / empty

        rightPane.Children.Add(_repoHeaderHost);
        Grid.SetRow(_bannerHost, 1);
        rightPane.Children.Add(_bannerHost);
        Grid.SetRow(_detailHost, 2);
        rightPane.Children.Add(_detailHost);

        var contentSurface = new Border
        {
            Background = UiHelpers.ResourceBrush("LayerFillColorDefaultBrush", Windows.UI.Color.FromArgb(14, 255, 255, 255)),
            BorderBrush = UiHelpers.CardStrokeBrush,
            BorderThickness = new Thickness(1, 1, 0, 0),
            CornerRadius = new CornerRadius(8, 0, 0, 0),
            Child = rightPane,
        };
        Grid.SetColumn(contentSurface, 1);
        body.Children.Add(contentSurface);

        Grid.SetRow(body, 1);
        _root.Children.Add(body);
        Content = _root;
    }

    private void ApplyTheme()
    {
        var theme = WindowBackdropHelper.ResolveElementTheme(_vm.Settings.Theme);
        _root.RequestedTheme = theme;
        WindowBackdropHelper.UpdateTitleBarColors(this, WindowBackdropHelper.IsEffectiveDark(_vm.Settings.Theme));
    }

    public void SelectRepository(string path)
    {
        if (_vm.SelectRepository(path))
        {
            _ = _types.RefreshAsync();
            _ = _freeze.RefreshAllAsync();
        }
    }

    private void RenderAll()
    {
        RenderToolbar();
        RenderSidebar();
        RenderRepoHeader();
        RenderDetail();
    }

    private MenuFlyout BuildBrandAppMenu()
    {
        var menu = new MenuFlyout();
        menu.Opening += (_, _) => PopulateBrandAppMenu(menu);
        return menu;
    }

    private void PopulateBrandAppMenu(MenuFlyout menu)
    {
        menu.Items.Clear();
        menu.Items.Add(UiHelpers.CreateMenuItem(Strings.Get("选择仓库…", "Open Repository…"), "\uE8DA", () => _ = PickAndOpenRepositoryAsync(), "Ctrl+O"));
        menu.Items.Add(UiHelpers.CreateMenuItem(Strings.Get("重新检查仓库", "Re-inspect Repository"), "\uE72C", () =>
        {
            _ = _vm.InspectAsync();
            _ = _types.RefreshAsync();
            _ = _vm.CheckStorageAsync();
        }, "Ctrl+R", isEnabled: _vm.Repository is not null && !_vm.IsInspecting));
        menu.Items.Add(UiHelpers.CreateMenuItem(Strings.Get("推送保护历史…", "Push Protection History…"), "\uE81C", () => OpenHistoryWindow(_vm.Repository)));
        menu.Items.Add(UiHelpers.CreateMenuItem(Strings.Get("编辑禁推时段…", "Edit Freeze Windows…"), "\uE9E9", () => OpenFreezeEditor(_freeze.CurrentPath)));

        menu.Items.Add(new MenuFlyoutSeparator());

        var recentSub = UiHelpers.CreateSubMenu(Strings.Get("最近仓库", "Recent Repos"), "\uE8B7");
        if (_vm.Recents.Pinned.Count == 0 && _vm.Recents.Paths.Count == 0)
        {
            recentSub.Items.Add(UiHelpers.CreateMenuItem(Strings.Get("暂无最近仓库", "No recent repositories"), "\uE8B7", () => { }, isEnabled: false));
        }
        else
        {
            foreach (var p in _vm.Recents.Pinned)
            {
                var path = p;
                var isCurrent = string.Equals(_vm.Repository, path, StringComparison.OrdinalIgnoreCase);
                recentSub.Items.Add(UiHelpers.CreateToggleMenuItem(Path.GetFileName(path), isCurrent, () => SelectRepository(path), "\uE718"));
            }
            if (_vm.Recents.Pinned.Count > 0 && _vm.Recents.Paths.Count > 0)
                recentSub.Items.Add(new MenuFlyoutSeparator());
            foreach (var p in _vm.Recents.Paths.Take(8))
            {
                var path = p;
                var isCurrent = string.Equals(_vm.Repository, path, StringComparison.OrdinalIgnoreCase);
                recentSub.Items.Add(UiHelpers.CreateToggleMenuItem(Path.GetFileName(path), isCurrent, () => SelectRepository(path), "\uE8B7"));
            }
        }
        menu.Items.Add(recentSub);

        var pauseSub = UiHelpers.CreateSubMenu(Strings.Get("快速暂停禁推", "Quick Pause Freeze"), "\uE916");
        pauseSub.Items.Add(UiHelpers.CreateMenuItem(Strings.Get("本机所有仓库（全局）", "All repositories (global)"), "\uE774", () => { }, isEnabled: false));
        pauseSub.Items.Add(new MenuFlyoutSeparator());
        foreach (var opt in FreezePauseOption.All)
        {
            var captured = opt;
            pauseSub.Items.Add(UiHelpers.CreateMenuItem(captured.Title, "\uE916", () => _ = _freeze.PauseAsync("global", captured, _freeze.CurrentPath)));
        }
        if (_freeze.GlobalPause is not null)
        {
            pauseSub.Items.Add(new MenuFlyoutSeparator());
            pauseSub.Items.Add(UiHelpers.CreateMenuItem(Strings.Get("恢复全局禁推时段", "Resume global freeze"), "\uE768", () => _ = _freeze.ResumeAsync("global", _freeze.CurrentPath)));
        }
        pauseSub.Items.Add(new MenuFlyoutSeparator());
        pauseSub.Items.Add(UiHelpers.CreateMenuItem(Strings.Get("编辑禁推时段…", "Edit freeze windows…"), "\uE9E9", () => OpenFreezeEditor(_freeze.CurrentPath)));
        menu.Items.Add(pauseSub);

        var lookSub = UiHelpers.CreateSubMenu(Strings.Get("外观与语言", "Appearance & Language"), "\uE790");
        var themeSub = UiHelpers.CreateSubMenu(Strings.Get("主题", "Theme"), "\uE790");
        foreach (var (id, label, glyph) in new[]
        {
            ("system", Strings.Get("跟随系统", "System"), "\uE770"),
            ("light", Strings.Get("浅色", "Light"), "\uE706"),
            ("dark", Strings.Get("深色", "Dark"), "\uE708"),
        })
        {
            var targetTheme = id;
            themeSub.Items.Add(UiHelpers.CreateToggleMenuItem(label, _vm.Settings.Theme == targetTheme, () =>
            {
                _vm.Settings.Theme = targetTheme;
                _vm.NotifyThemeOrLanguageChanged();
            }, glyph));
        }
        lookSub.Items.Add(themeSub);

        var langSub = UiHelpers.CreateSubMenu(Strings.Get("语言", "Language"), "\uF2B7");
        foreach (var (id, label) in new[]
        {
            ("system", Strings.Get("跟随系统", "System")),
            ("zh-CN", "简体中文"),
            ("en-US", "English"),
        })
        {
            var targetLang = id;
            langSub.Items.Add(UiHelpers.CreateToggleMenuItem(label, _vm.Settings.Language == targetLang, () =>
            {
                _vm.Settings.Language = targetLang;
                _vm.NotifyThemeOrLanguageChanged();
            }));
        }
        lookSub.Items.Add(langSub);
        menu.Items.Add(lookSub);

        var helpSub = UiHelpers.CreateSubMenu(Strings.Get("帮助与关于", "Help & About"), customIcon: UiHelpers.CreateBrandPathIcon());
        helpSub.Items.Add(UiHelpers.CreateMenuItem(Strings.Get("新手引导…", "Setup Guide…"), "\uE946", () => _ = ShowOnboardingAsync()));
        helpSub.Items.Add(new MenuFlyoutSeparator());
        helpSub.Items.Add(UiHelpers.CreateMenuItem(Strings.Get("云匣官网 (yunbox.yunle.fun)", "YunBox Website (yunbox.yunle.fun)"), "\uE774", () => UiHelpers.OpenUrl("https://yunbox.yunle.fun")));
        helpSub.Items.Add(UiHelpers.CreateMenuItem(Strings.Get("查看文档", "Documentation"), "\uE8A5", () => UiHelpers.OpenUrl(DocsPage.QuickStart.Url())));
        helpSub.Items.Add(UiHelpers.CreateMenuItem("GitHub Releases", "\uE896", () => UiHelpers.OpenUrl($"{DocsLinks.Repository}/releases")));
        helpSub.Items.Add(UiHelpers.CreateMenuItem(Strings.Get("意见反馈", "Send Feedback"), "\uED15", () => UiHelpers.OpenUrl("https://support.yunle.fun/feedback?product=yunbox")));
        menu.Items.Add(helpSub);

        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(UiHelpers.CreateMenuItem(Strings.Get("设置…", "Settings…"), "\uE713", () => _ = ShowSettingsAsync(), "Ctrl+,"));
    }

    private void RenderToolbar()
    {
        _toolbarHost.Children.Clear();
        var openBtn = UiHelpers.IconTextButton("\uE8DA", Strings.Get("选择仓库", "Open"), compact: true);
        UiHelpers.ApplyButtonStyle(openBtn, "FluentToolbarButtonStyle");
        ToolTipService.SetToolTip(openBtn, Strings.Get("选择 Git 仓库 (Ctrl+O)", "Open Git repository (Ctrl+O)"));
        openBtn.Click += async (_, _) => await PickAndOpenRepositoryAsync();
        _toolbarHost.Children.Add(openBtn);

        var historyBtn = UiHelpers.IconTextButton("\uE81C", Strings.Get("历史", "History"), compact: true);
        UiHelpers.ApplyButtonStyle(historyBtn, "FluentToolbarButtonStyle");
        ToolTipService.SetToolTip(historyBtn, Strings.Get("查看推送保护历史", "View push protection history"));
        historyBtn.Click += (_, _) => OpenHistoryWindow(_vm.Repository);
        _toolbarHost.Children.Add(historyBtn);

        var freezeBtn = UiHelpers.IconTextButton("\uE916", Strings.Get("禁推时段", "Freeze"), compact: true);
        UiHelpers.ApplyButtonStyle(freezeBtn, "FluentToolbarButtonStyle");
        ToolTipService.SetToolTip(freezeBtn, Strings.Get("编辑禁推时段规则", "Edit freeze windows"));
        freezeBtn.Click += (_, _) => OpenFreezeEditor(_freeze.CurrentPath);
        _toolbarHost.Children.Add(freezeBtn);

        var copyBtn = UiHelpers.IconTextButton(_vm.CopiedJson ? "\uE73E" : "\uE8C8", _vm.CopiedJson ? Strings.Get("已复制", "Copied") : Strings.Get("复制 JSON", "JSON"), compact: true);
        UiHelpers.ApplyButtonStyle(copyBtn, "FluentToolbarButtonStyle");
        ToolTipService.SetToolTip(copyBtn, Strings.Get("复制检查报告 JSON (Ctrl+Shift+C)", "Copy inspection JSON (Ctrl+Shift+C)"));
        copyBtn.IsEnabled = _vm.Result is not null;
        copyBtn.Click += (_, _) =>
        {
            var json = _vm.GetJsonText();
            if (json is not null) { UiHelpers.CopyToClipboard(json); _vm.MarkJsonCopied(); }
        };
        _toolbarHost.Children.Add(copyBtn);

        var checkBtn = UiHelpers.IconTextButton("\uE72C", Strings.Get("检查", "Inspect"), compact: true);
        UiHelpers.ApplyButtonStyle(checkBtn, _vm.Repository is not null ? "AccentButtonStyle" : "FluentToolbarButtonStyle");
        checkBtn.Padding = new Thickness(10, 5, 10, 5);
        ToolTipService.SetToolTip(checkBtn, Strings.Get("重新检查仓库 (Ctrl+R)", "Re-inspect repository (Ctrl+R)"));
        checkBtn.IsEnabled = !_vm.IsInspecting;
        checkBtn.Click += async (_, _) =>
        {
            await _vm.InspectAsync();
            _ = _types.RefreshAsync();
            _ = _vm.CheckStorageAsync();
        };
        _toolbarHost.Children.Add(checkBtn);
    }

    private void RenderSidebar()
    {
        _sidebarHost.Children.Clear();
        var parentLabels = MainViewModel.ComputeParentLabels(_vm.Recents.All);

        if (_vm.BlockedPushesList.Count > 0)
        {
            _sidebarHost.Children.Add(SidebarSectionTitle(Strings.Get("最近被拦截", "Recently Blocked"), _vm.BlockedPushesList.Count));
            foreach (var b in _vm.BlockedPushesList)
                _sidebarHost.Children.Add(BuildSidebarBlockedItem(b));
        }

        if (_vm.Recents.Pinned.Count > 0)
        {
            _sidebarHost.Children.Add(SidebarSectionTitle(Strings.Get("已固定", "Pinned"), _vm.Recents.Pinned.Count));
            foreach (var p in _vm.Recents.Pinned)
                _sidebarHost.Children.Add(BuildSidebarRepoItem(p, pinned: true, parentLabels.GetValueOrDefault(p)));
        }

        _sidebarHost.Children.Add(SidebarSectionTitle(Strings.Get("最近的仓库", "Recent Repositories"), _vm.Recents.Paths.Count > 0 ? _vm.Recents.Paths.Count : null));
        if (_vm.Recents.Paths.Count == 0 && _vm.Recents.Pinned.Count == 0)
        {
            _sidebarHost.Children.Add(new TextBlock
            {
                Text = Strings.Get("拖入文件夹或点「选择仓库」", "Drop a folder or click Open"),
                FontSize = 11,
                Foreground = UiHelpers.TertiaryTextBrush,
                Margin = new Thickness(8, 6, 8, 6),
            });
        }
        else
        {
            foreach (var p in _vm.Recents.Paths)
                _sidebarHost.Children.Add(BuildSidebarRepoItem(p, pinned: false, parentLabels.GetValueOrDefault(p)));
        }
    }

    private FrameworkElement BuildSidebarRepoItem(string path, bool pinned, string? parentLabel)
    {
        var selected = string.Equals(_vm.Repository, path, StringComparison.OrdinalIgnoreCase);
        var btn = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Background = selected ? UiHelpers.SubtleBgBrush : new SolidColorBrush(Colors.Transparent),
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(0, 6, 8, 6),
        };
        ToolTipService.SetToolTip(btn, path);

        var outerRow = new Grid { ColumnSpacing = 6 };
        outerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3) });
        outerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        outerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var indicator = new Border
        {
            Width = 3,
            Height = 16,
            CornerRadius = new CornerRadius(1.5),
            VerticalAlignment = VerticalAlignment.Center,
            Background = selected ? UiHelpers.ResourceBrush("AccentFillColorDefaultBrush", Windows.UI.Color.FromArgb(255, 0x25, 0x63, 0xEB)) : new SolidColorBrush(Colors.Transparent),
        };
        outerRow.Children.Add(indicator);

        var icon = UiHelpers.Icon(pinned ? "\uE718" : "\uE8B7", 13, selected ? UiHelpers.AccentBrush : UiHelpers.SecondaryTextBrush);
        icon.Margin = new Thickness(2, 0, 2, 0);
        Grid.SetColumn(icon, 1);
        outerRow.Children.Add(icon);

        var txt = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        txt.Children.Add(new TextBlock
        {
            Text = Path.GetFileName(path),
            FontSize = 12,
            FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        if (!string.IsNullOrEmpty(parentLabel))
            txt.Children.Add(new TextBlock { Text = parentLabel, FontSize = 10, Foreground = UiHelpers.SecondaryTextBrush, TextTrimming = TextTrimming.CharacterEllipsis });
        Grid.SetColumn(txt, 2);
        outerRow.Children.Add(txt);
        btn.Content = outerRow;
        btn.Click += (_, _) => SelectRepository(path);

        var menu = new MenuFlyout();
        menu.Items.Add(UiHelpers.CreateMenuItem(Strings.Get("查看推送保护历史…", "View Push History…"), "\uE81C", () => OpenHistoryWindow(path)));
        menu.Items.Add(UiHelpers.CreateMenuItem(Strings.Get("素材类型…", "Asset Types…"), "\uE8F1", () =>
        {
            SelectRepository(path);
            _ = ShowAssetTypesAsync();
        }));
        menu.Items.Add(UiHelpers.CreateMenuItem(Strings.Get("存储配置…", "Storage…"), "\uE753", () =>
        {
            SelectRepository(path);
            _ = ShowStorageAsync();
        }));

        var freezeSub = UiHelpers.CreateSubMenu(Strings.Get("禁推时段", "Freeze Windows"), "\uE916");
        freezeSub.Items.Add(UiHelpers.CreateMenuItem(Strings.Get("编辑规则…", "Edit Rules…"), "\uE9E9", () => OpenFreezeEditor(path)));
        var presetSub = UiHelpers.CreateSubMenu(Strings.Get("套用预设", "Apply Preset"), "\uE916");
        foreach (var preset in FreezePreset.All)
        {
            var captured = preset;
            presetSub.Items.Add(UiHelpers.CreateMenuItem($"{captured.Title}　{captured.Rules}", "\uE916", () => _ = _freeze.ApplyPresetAsync(captured, "local", path)));
        }
        freezeSub.Items.Add(presetSub);
        freezeSub.Items.Add(new MenuFlyoutSeparator());
        freezeSub.Items.Add(UiHelpers.CreateMenuItem(Strings.Get("清除本仓库规则", "Clear local rules"), "\uE74D", () => _ = _freeze.ClearAsync("local", path)));
        menu.Items.Add(freezeSub);

        menu.Items.Add(new MenuFlyoutSeparator());
        if (pinned)
        {
            menu.Items.Add(UiHelpers.CreateMenuItem(Strings.Get("取消固定", "Unpin"), "\uE77A", () => _vm.Unpin(path)));
            menu.Items.Add(UiHelpers.CreateMenuItem(Strings.Get("上移", "Move Up"), "\uE74A", () => _vm.MovePinnedUp(path)));
            menu.Items.Add(UiHelpers.CreateMenuItem(Strings.Get("下移", "Move Down"), "\uE74B", () => _vm.MovePinnedDown(path)));
        }
        else
        {
            menu.Items.Add(UiHelpers.CreateMenuItem(Strings.Get("固定", "Pin"), "\uE718", () => _vm.Pin(path)));
        }
        menu.Items.Add(UiHelpers.CreateMenuItem(Strings.Get("在资源管理器中显示", "Show in Explorer"), "\uED25", () => UiHelpers.RevealInExplorer(path)));
        menu.Items.Add(UiHelpers.CreateMenuItem(Strings.Get("复制仓库路径", "Copy Path"), "\uE8C8", () => UiHelpers.CopyToClipboard(path)));
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(UiHelpers.CreateMenuItem(Strings.Get("从列表移除", "Remove from List"), "\uE74D", () => _vm.Forget(path)));
        btn.ContextFlyout = menu;
        return btn;
    }

    private FrameworkElement BuildSidebarBlockedItem(BlockedPush b)
    {
        var btn = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Background = new SolidColorBrush(Colors.Transparent),
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(9, 6, 8, 6),
        };
        ToolTipService.SetToolTip(btn, string.IsNullOrEmpty(b.Summary) ? b.Path : $"{b.Path}\n{b.Summary}");
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        row.Children.Add(UiHelpers.Icon("\uE7BA", 13, b.Reason == BlockedPushReason.Freeze ? UiHelpers.WarningBrush : UiHelpers.DangerBrush));
        var txt = new StackPanel();
        txt.Children.Add(new TextBlock { Text = Path.GetFileName(b.Path), FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis });
        txt.Children.Add(new TextBlock { Text = $"{b.ReasonLabel} · {UiHelpers.FormatRelativeTime(b.BlockedAt)}", FontSize = 10, Foreground = UiHelpers.SecondaryTextBrush });
        row.Children.Add(txt);
        btn.Content = row;
        btn.Click += (_, _) => SelectRepository(b.Path);

        var menu = new MenuFlyout();
        menu.Items.Add(UiHelpers.CreateMenuItem(Strings.Get("在云匣中查看", "Open in YunBox"), null, () => SelectRepository(b.Path), customIcon: UiHelpers.CreateBrandPathIcon()));
        menu.Items.Add(UiHelpers.CreateMenuItem(Strings.Get("查看推送保护历史…", "View Push History…"), "\uE81C", () => OpenHistoryWindow(b.Path)));
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(UiHelpers.CreateMenuItem(Strings.Get("从列表隐藏", "Dismiss"), "\uE711", () => _vm.DismissBlockedPush(b.Path)));
        btn.ContextFlyout = menu;
        return btn;
    }

    private void RenderRepoHeader()
    {
        _repoHeaderHost.Children.Clear();
        if (_vm.Repository is null) return;

        var container = new Grid { Padding = new Thickness(24, 14, 24, 12), ColumnSpacing = 12 };
        container.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        container.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var left = new StackPanel { Spacing = 3 };
        left.Children.Add(new TextBlock { Text = Path.GetFileName(_vm.Repository), FontSize = 20, FontWeight = FontWeights.SemiBold });
        var subText = _vm.Repository + (_vm.CheckedAt is { } dt ? $"  ·  {Strings.Get("检查于", "Checked")} {UiHelpers.FormatCheckedTime(dt)}" : "");
        left.Children.Add(new TextBlock { Text = subText, FontSize = 11, Foreground = UiHelpers.SecondaryTextBrush, IsTextSelectionEnabled = true, TextTrimming = TextTrimming.CharacterEllipsis });
        container.Children.Add(left);

        var chips = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };

        // Asset types chip
        var typesChip = BuildChipButton(
            _types.Report is { } tr
                ? (tr.PlainFiles.Count == 0
                    ? Strings.Get($"素材类型 · {tr.Categories.Count(c => c.State == "lfs")}/{tr.Categories.Count} 走 LFS", $"Assets · {tr.Categories.Count(c => c.State == "lfs")}/{tr.Categories.Count} LFS")
                    : Strings.Get($"素材类型 · {tr.PlainFiles.Count} 未走 LFS", $"Assets · {tr.PlainFiles.Count} plain"))
                : Strings.Get("素材类型", "Asset Types"),
            _types.Report?.PlainFiles.Count > 0 ? "\uE7BA" : "\uE8F1",
            _types.Report?.PlainFiles.Count > 0 ? UiHelpers.WarningBrush : UiHelpers.AccentBrush);
        typesChip.Click += async (_, _) => await ShowAssetTypesAsync();
        chips.Children.Add(typesChip);

        // Storage status chip
        var st = _vm.StorageReport;
        var stLabel = st is null
            ? (_vm.StorageError is null ? Strings.Get("正在检查存储…", "Checking storage…") : Strings.Get("存储状态未知", "Storage unknown"))
            : st.Mode switch
            {
                "cos" => st.IsHealthy ? Strings.Get($"直连 {st.StorageName} · 正常", $"{st.StorageName} · OK") : Strings.Get($"直连 {st.StorageName} · 需处理", $"{st.StorageName} · Action needed"),
                "server" => st.IsHealthy ? Strings.Get("YunBox 服务端 · 正常", "Server · OK") : Strings.Get("YunBox 服务端 · 需处理", "Server · Action needed"),
                _ => Strings.Get("未接入存储", "No storage"),
            };
        var stBrush = st is null || st.Mode == "none" ? UiHelpers.SecondaryTextBrush : (st.IsHealthy ? UiHelpers.SuccessBrush : UiHelpers.WarningBrush);
        var storageChip = BuildChipButton(stLabel, st?.IsHealthy == true ? "\uE753" : "\uE7BA", stBrush);
        storageChip.Click += async (_, _) => await ShowStorageAsync();
        chips.Children.Add(storageChip);

        Grid.SetColumn(chips, 1);
        container.Children.Add(chips);

        var wrapper = new Border
        {
            BorderBrush = UiHelpers.DividerBrush,
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = container,
        };
        _repoHeaderHost.Children.Add(wrapper);
    }

    private void RenderBanner()
    {
        _bannerHost.Children.Clear();
        if (_vm.Result is null) return;

        if (_vm.IsInspecting)
        {
            _bannerHost.Children.Add(BuildBanner(InfoBarSeverity.Informational,
                _vm.IsShowingCache ? Strings.Get("正在重新检查，先显示上次的结果。", "Re-inspecting; showing cached result.") : Strings.Get("正在重新检查…", "Re-inspecting…"),
                Strings.Get("取消", "Cancel"), _vm.CancelInspect));
        }
        else if (!string.IsNullOrEmpty(_vm.Error))
        {
            _bannerHost.Children.Add(BuildBanner(InfoBarSeverity.Warning,
                Strings.Get($"重新检查未完成，显示的是上次的结果：{_vm.Error}", $"Re-inspection failed; showing cached result: {_vm.Error}"),
                Strings.Get("重试", "Retry"), () => _ = _vm.InspectAsync()));
        }
        else if (_vm.IsShowingCache)
        {
            _bannerHost.Children.Add(BuildBanner(InfoBarSeverity.Informational,
                Strings.Get("这是上次检查的结果，仓库可能已有新的提交。", "Showing cached result; repository may have new commits."),
                Strings.Get("重新检查", "Re-inspect"), () => _ = _vm.InspectAsync()));
        }
    }

    private void RenderDetail()
    {
        RenderToolbar();
        RenderRepoHeader();
        RenderBanner();
        _detailHost.Children.Clear();

        if (_vm.Result is { } res)
        {
            _detailHost.Children.Add(new ReportView(_vm, res.Report, () => _ = ShowSettingsAsync()));
        }
        else if (_vm.IsInspecting)
        {
            var stack = new StackPanel { Spacing = 14, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            stack.Children.Add(new ProgressRing { IsActive = true, Width = 36, Height = 36 });
            stack.Children.Add(new TextBlock { Text = Strings.Get("正在分析已提交的历史…", "Analyzing committed history…"), Foreground = UiHelpers.SecondaryTextBrush });
            var cancel = new Button { Content = Strings.Get("取消", "Cancel"), HorizontalAlignment = HorizontalAlignment.Center };
            cancel.Click += (_, _) => _vm.CancelInspect();
            stack.Children.Add(cancel);
            _detailHost.Children.Add(stack);
        }
        else if (!string.IsNullOrEmpty(_vm.Error))
        {
            var stack = new StackPanel { Spacing = 12, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 480 };
            stack.Children.Add(UiHelpers.Icon("\uE7BA", 36, UiHelpers.WarningBrush));
            stack.Children.Add(new TextBlock { Text = Strings.Get("检查未完成", "Inspection Failed"), FontSize = 18, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center });
            stack.Children.Add(new TextBlock { Text = _vm.Error, Foreground = UiHelpers.SecondaryTextBrush, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, IsTextSelectionEnabled = true });
            var btns = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center };
            var retry = new Button { Content = Strings.Get("重试", "Retry") };
            retry.Click += async (_, _) => await _vm.InspectAsync();
            var settings = new Button { Content = Strings.Get("打开设置", "Open Settings") };
            settings.Click += async (_, _) => await ShowSettingsAsync();
            btns.Children.Add(retry);
            btns.Children.Add(settings);
            stack.Children.Add(btns);
            _detailHost.Children.Add(stack);
        }
        else
        {
            var stack = new StackPanel { Spacing = 16, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 500 };
            var logoFrame = new Border
            {
                Width = 88,
                Height = 88,
                CornerRadius = new CornerRadius(22),
                Background = UiHelpers.CardBgBrush,
                BorderBrush = UiHelpers.CardStrokeBrush,
                BorderThickness = new Thickness(1),
                HorizontalAlignment = HorizontalAlignment.Center,
                Child = UiHelpers.CreateBrandMark(64),
            };
            stack.Children.Add(logoFrame);
            stack.Children.Add(new TextBlock { Text = Strings.Get("检查推送体积", "Inspect Push Sizes"), FontSize = 22, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center });
            stack.Children.Add(new TextBlock
            {
                Text = Strings.Get("选择 Git 仓库，查看 Git 与 LFS 用量、超限文件和差异预览。\n也可以直接把仓库文件夹拖进窗口。", "Select a Git repository to inspect Git & LFS budgets and diff previews.\nYou can also drag and drop a folder into this window."),
                Foreground = UiHelpers.SecondaryTextBrush,
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                LineHeight = 20,
            });
            var btns = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, HorizontalAlignment = HorizontalAlignment.Center };
            var choose = new Button { Content = Strings.Get("选择仓库…", "Open Repository…"), Padding = new Thickness(16, 7, 16, 7) };
            choose.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
            choose.Click += async (_, _) => await PickAndOpenRepositoryAsync();
            btns.Children.Add(choose);
            var guide = new Button { Content = Strings.Get("新手引导…", "Setup Guide…"), Padding = new Thickness(14, 7, 14, 7) };
            guide.Click += async (_, _) => await ShowOnboardingAsync();
            btns.Children.Add(guide);
            stack.Children.Add(btns);

            var hints = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 0) };
            hints.Children.Add(ShortcutHint("Ctrl+O", Strings.Get("打开", "Open")));
            hints.Children.Add(ShortcutHint("Ctrl+R", Strings.Get("检查", "Inspect")));
            hints.Children.Add(ShortcutHint("拖放", Strings.Get("导入仓库", "Drop repo")));
            stack.Children.Add(hints);
            _detailHost.Children.Add(stack);
        }
    }

    private async Task PickAndOpenRepositoryAsync()
    {
        var folder = await UiHelpers.PickFolderAsync(this);
        if (folder is not null) SelectRepository(folder);
    }

    private async Task ShowDialogAsync(Func<ContentDialog> factory)
    {
        if (_dialogOpen) return;
        _dialogOpen = true;
        try
        {
            await factory().ShowAsync();
        }
        finally
        {
            _dialogOpen = false;
        }
        if (_pendingDialogAction is { } next)
        {
            _pendingDialogAction = null;
            await next();
        }
    }

    private Task ShowStorageAsync() =>
        _vm.Repository is null ? Task.CompletedTask : ShowDialogAsync(() => new StorageDialog(_vm, _root.XamlRoot));

    private Task ShowAssetTypesAsync() =>
        _vm.Repository is null ? Task.CompletedTask : ShowDialogAsync(() => new AssetTypesDialog(_types, _root.XamlRoot));

    private Task ShowOnboardingAsync() =>
        ShowDialogAsync(() => new OnboardingDialog(
            _vm, this,
            () => _pendingDialogAction = ShowStorageAsync,
            () => _pendingDialogAction = ShowSettingsAsync,
            SelectRepository));

    private Task ShowSettingsAsync() =>
        ShowDialogAsync(() => new SettingsDialog(
            _vm, this,
            () => _pendingDialogAction = ShowOnboardingAsync,
            show =>
            {
                if (show) _tray.Show();
                else _tray.Hide();
            }));

    private void OpenHistoryWindow(string? project)
    {
        var w = new PushHistoryWindow(_vm, project);
        w.Activate();
    }

    private void OpenFreezeEditor(string? targetPath)
    {
        var w = new FreezeEditorWindow(_vm, _freeze, targetPath);
        w.Activate();
    }

    private void HandleKeyDown(object sender, KeyRoutedEventArgs e)
    {
        var ctrl = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        var shift = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        if (!ctrl) return;

        if (e.Key == VirtualKey.O) { _ = PickAndOpenRepositoryAsync(); e.Handled = true; }
        else if (e.Key == VirtualKey.R && !_vm.IsInspecting) { _ = _vm.InspectAsync(); e.Handled = true; }
        else if (e.Key == (VirtualKey)188) { _ = ShowSettingsAsync(); e.Handled = true; }
        else if (e.Key == VirtualKey.C && shift && _vm.Result is not null)
        {
            var json = _vm.GetJsonText();
            if (json is not null) { UiHelpers.CopyToClipboard(json); _vm.MarkJsonCopied(); }
            e.Handled = true;
        }
        else if (e.Key >= VirtualKey.Number1 && e.Key <= VirtualKey.Number9)
        {
            var idx = (int)(e.Key - VirtualKey.Number1);
            if (idx < _vm.Recents.All.Count)
            {
                SelectRepository(_vm.Recents.All[idx]);
                e.Handled = true;
            }
        }
    }

    private static Button BuildChipButton(string label, string glyph, Brush tint)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        panel.Children.Add(UiHelpers.Icon(glyph, 12, tint));
        panel.Children.Add(new TextBlock { Text = label, FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
        var btn = new Button { Content = panel };
        if (Application.Current.Resources.TryGetValue("ChipButtonStyle", out var style) && style is Style s)
            btn.Style = s;
        return btn;
    }

    private static FrameworkElement SidebarSectionTitle(string text, int? count = null)
    {
        var row = new Grid { Margin = new Thickness(9, 12, 8, 4) };
        row.Children.Add(new TextBlock
        {
            Text = text,
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Foreground = UiHelpers.SecondaryTextBrush,
            VerticalAlignment = VerticalAlignment.Center,
        });
        if (count is > 0)
        {
            row.Children.Add(new TextBlock
            {
                Text = count.Value.ToString(),
                FontSize = 10,
                Foreground = UiHelpers.TertiaryTextBrush,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
            });
        }
        return row;
    }

    private static FrameworkElement ShortcutHint(string key, string label)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
        row.Children.Add(new Border
        {
            Background = UiHelpers.SubtleBgBrush,
            BorderBrush = UiHelpers.CardStrokeBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(6, 1, 6, 1),
            Child = new TextBlock { Text = key, FontFamily = UiHelpers.MonoFont, FontSize = 10, Foreground = UiHelpers.SecondaryTextBrush },
        });
        row.Children.Add(new TextBlock { Text = label, FontSize = 11, Foreground = UiHelpers.TertiaryTextBrush, VerticalAlignment = VerticalAlignment.Center });
        return row;
    }

    private static FrameworkElement BuildBanner(InfoBarSeverity severity, string text, string actionLabel, Action onAction)
    {
        var btn = new Button { Content = actionLabel, FontSize = 12, Padding = new Thickness(10, 4, 10, 4) };
        btn.Click += (_, _) => onAction();
        return new InfoBar
        {
            IsOpen = true,
            IsClosable = false,
            Severity = severity,
            Message = text,
            ActionButton = btn,
            Margin = new Thickness(24, 12, 24, 0),
        };
    }
}
