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
        _flyout ??= new FreezeFlyoutWindow(
            _vm, _freeze,
            () => WindowBackdropHelper.BringToForeground(this),
            OpenFreezeEditor,
            () => { WindowBackdropHelper.BringToForeground(this); _ = ShowSettingsAsync(); },
            () => Application.Current.Exit());

        var (x, y) = _tray.GetCursorPos();
        _flyout.ShowNearCursor(x, y);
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

        var brand = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        brand.Children.Add(UiHelpers.CreateBrandMark(20));
        brand.Children.Add(new TextBlock { Text = Strings.Get("云匣 YunBox", "YunBox"), FontSize = 13, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        _titleBar.Children.Add(brand);

        Grid.SetColumn(_dragRegion, 1);
        _titleBar.Children.Add(_dragRegion);

        Grid.SetColumn(_toolbarHost, 2);
        _toolbarHost.VerticalAlignment = VerticalAlignment.Center;
        _titleBar.Children.Add(_toolbarHost);

        _root.Children.Add(_titleBar);

        // Main split: Sidebar (240px) | Detail
        var body = new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(240) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var sidebarContainer = new Grid { Padding = new Thickness(10, 8, 10, 10) };
        sidebarContainer.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        sidebarContainer.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var sideScroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _sidebarHost };
        sidebarContainer.Children.Add(sideScroll);

        var sideFooter = new Grid { Padding = new Thickness(6, 10, 4, 2) };
        var footBrand = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        footBrand.Children.Add(UiHelpers.Icon("\uE7B8", 13, UiHelpers.SecondaryTextBrush));
        footBrand.Children.Add(new TextBlock { Text = "YunBox 0.1.14", FontSize = 12, Foreground = UiHelpers.SecondaryTextBrush });
        sideFooter.Children.Add(footBrand);
        var settingsIcon = new Button
        {
            Content = UiHelpers.Icon("\uE713", 14, UiHelpers.SecondaryTextBrush),
            Background = new SolidColorBrush(Colors.Transparent),
            BorderThickness = new Thickness(0),
            Padding = new Thickness(6),
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        settingsIcon.Click += async (_, _) => await ShowSettingsAsync();
        sideFooter.Children.Add(settingsIcon);
        Grid.SetRow(sideFooter, 1);
        sidebarContainer.Children.Add(sideFooter);
        body.Children.Add(sidebarContainer);

        var divider = new Border { Background = UiHelpers.DividerBrush };
        Grid.SetColumn(divider, 1);
        body.Children.Add(divider);

        var rightPane = new Grid();
        rightPane.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Repo header
        rightPane.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Status banner
        rightPane.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // Report / empty

        rightPane.Children.Add(_repoHeaderHost);
        Grid.SetRow(_bannerHost, 1);
        rightPane.Children.Add(_bannerHost);
        Grid.SetRow(_detailHost, 2);
        rightPane.Children.Add(_detailHost);
        Grid.SetColumn(rightPane, 2);
        body.Children.Add(rightPane);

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

    private void RenderToolbar()
    {
        _toolbarHost.Children.Clear();
        var openBtn = UiHelpers.IconTextButton("\uE8DA", Strings.Get("选择仓库", "Open"), compact: true);
        openBtn.Click += async (_, _) => await PickAndOpenRepositoryAsync();
        _toolbarHost.Children.Add(openBtn);

        var historyBtn = UiHelpers.IconTextButton("\uE81C", Strings.Get("历史", "History"), compact: true);
        historyBtn.Click += (_, _) => OpenHistoryWindow(_vm.Repository);
        _toolbarHost.Children.Add(historyBtn);

        var freezeBtn = UiHelpers.IconTextButton("\uE916", Strings.Get("禁推时段", "Freeze"), compact: true);
        freezeBtn.Click += (_, _) => OpenFreezeEditor(_freeze.CurrentPath);
        _toolbarHost.Children.Add(freezeBtn);

        var copyBtn = UiHelpers.IconTextButton(_vm.CopiedJson ? "\uE73E" : "\uE8C8", _vm.CopiedJson ? Strings.Get("已复制", "Copied") : Strings.Get("复制 JSON", "JSON"), compact: true);
        copyBtn.IsEnabled = _vm.Result is not null;
        copyBtn.Click += (_, _) =>
        {
            var json = _vm.GetJsonText();
            if (json is not null) { UiHelpers.CopyToClipboard(json); _vm.MarkJsonCopied(); }
        };
        _toolbarHost.Children.Add(copyBtn);

        var checkBtn = UiHelpers.IconTextButton("\uE72C", Strings.Get("检查", "Inspect"), compact: true);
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
            _sidebarHost.Children.Add(SidebarSectionTitle(Strings.Get("最近被拦截", "Recently Blocked")));
            foreach (var b in _vm.BlockedPushesList)
            {
                var btn = BuildSidebarBlockedItem(b);
                _sidebarHost.Children.Add(btn);
            }
        }

        if (_vm.Recents.Pinned.Count > 0)
        {
            _sidebarHost.Children.Add(SidebarSectionTitle(Strings.Get("已固定", "Pinned")));
            foreach (var p in _vm.Recents.Pinned)
                _sidebarHost.Children.Add(BuildSidebarRepoItem(p, pinned: true, parentLabels.GetValueOrDefault(p)));
        }

        _sidebarHost.Children.Add(SidebarSectionTitle(Strings.Get("最近的仓库", "Recent Repositories")));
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
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Background = selected ? new SolidColorBrush(Windows.UI.Color.FromArgb(30, 0x25, 0x63, 0xEB)) : new SolidColorBrush(Colors.Transparent),
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(8, 6, 8, 6),
        };
        ToolTipService.SetToolTip(btn, path);

        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        row.Children.Add(UiHelpers.Icon(pinned ? "\uE718" : "\uE8B7", 13, selected ? UiHelpers.AccentBrush : UiHelpers.SecondaryTextBrush));
        var txt = new StackPanel();
        txt.Children.Add(new TextBlock
        {
            Text = Path.GetFileName(path),
            FontSize = 12,
            FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        if (!string.IsNullOrEmpty(parentLabel))
            txt.Children.Add(new TextBlock { Text = parentLabel, FontSize = 10, Foreground = UiHelpers.SecondaryTextBrush, TextTrimming = TextTrimming.CharacterEllipsis });
        row.Children.Add(txt);
        btn.Content = row;
        btn.Click += (_, _) => SelectRepository(path);

        var menu = new MenuFlyout();
        var histItem = new MenuFlyoutItem { Text = Strings.Get("查看推送保护历史…", "View Push History…") };
        histItem.Click += (_, _) => OpenHistoryWindow(path);
        menu.Items.Add(histItem);
        menu.Items.Add(new MenuFlyoutSeparator());
        if (pinned)
        {
            var unpin = new MenuFlyoutItem { Text = Strings.Get("取消固定", "Unpin") };
            unpin.Click += (_, _) => _vm.Unpin(path);
            var up = new MenuFlyoutItem { Text = Strings.Get("上移", "Move Up") };
            up.Click += (_, _) => _vm.MovePinnedUp(path);
            var down = new MenuFlyoutItem { Text = Strings.Get("下移", "Move Down") };
            down.Click += (_, _) => _vm.MovePinnedDown(path);
            menu.Items.Add(unpin);
            menu.Items.Add(up);
            menu.Items.Add(down);
        }
        else
        {
            var pin = new MenuFlyoutItem { Text = Strings.Get("固定", "Pin") };
            pin.Click += (_, _) => _vm.Pin(path);
            menu.Items.Add(pin);
        }
        var exp = new MenuFlyoutItem { Text = Strings.Get("在资源管理器中显示", "Show in Explorer") };
        exp.Click += (_, _) => UiHelpers.RevealInExplorer(path);
        menu.Items.Add(exp);
        menu.Items.Add(new MenuFlyoutSeparator());
        var rm = new MenuFlyoutItem { Text = Strings.Get("从列表移除", "Remove from List") };
        rm.Click += (_, _) => _vm.Forget(path);
        menu.Items.Add(rm);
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
            Padding = new Thickness(8, 6, 8, 6),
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
        var hide = new MenuFlyoutItem { Text = Strings.Get("从列表隐藏", "Dismiss") };
        hide.Click += (_, _) => _vm.DismissBlockedPush(b.Path);
        menu.Items.Add(hide);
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
            _bannerHost.Children.Add(BuildBanner("\uE72C", UiHelpers.SecondaryTextBrush,
                _vm.IsShowingCache ? Strings.Get("正在重新检查，先显示上次的结果。", "Re-inspecting; showing cached result.") : Strings.Get("正在重新检查…", "Re-inspecting…"),
                Strings.Get("取消", "Cancel"), _vm.CancelInspect));
        }
        else if (!string.IsNullOrEmpty(_vm.Error))
        {
            _bannerHost.Children.Add(BuildBanner("\uE7BA", UiHelpers.WarningBrush,
                Strings.Get($"重新检查未完成，显示的是上次的结果：{_vm.Error}", $"Re-inspection failed; showing cached result: {_vm.Error}"),
                Strings.Get("重试", "Retry"), () => _ = _vm.InspectAsync()));
        }
        else if (_vm.IsShowingCache)
        {
            _bannerHost.Children.Add(BuildBanner("\uE81C", UiHelpers.SecondaryTextBrush,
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
            var stack = new StackPanel { Spacing = 14, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 480 };
            stack.Children.Add(UiHelpers.CreateBrandMark(56));
            stack.Children.Add(new TextBlock { Text = Strings.Get("检查推送体积", "Inspect Push Sizes"), FontSize = 20, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center });
            stack.Children.Add(new TextBlock
            {
                Text = Strings.Get("选择 Git 仓库，查看 Git 与 LFS 用量、超限文件和差异预览。\n也可以直接把仓库文件夹拖进窗口。", "Select a Git repository to inspect Git & LFS budgets and diff previews.\nYou can also drag and drop a folder into this window."),
                Foreground = UiHelpers.SecondaryTextBrush,
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
            });
            var btns = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, HorizontalAlignment = HorizontalAlignment.Center };
            var choose = new Button { Content = Strings.Get("选择仓库…", "Open Repository…") };
            choose.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
            choose.Click += async (_, _) => await PickAndOpenRepositoryAsync();
            btns.Children.Add(choose);
            var guide = new Button { Content = Strings.Get("新手引导…", "Setup Guide…") };
            guide.Click += async (_, _) => await ShowOnboardingAsync();
            btns.Children.Add(guide);
            stack.Children.Add(btns);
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

    private static TextBlock SidebarSectionTitle(string text) => new()
    {
        Text = text,
        FontSize = 11,
        FontWeight = FontWeights.SemiBold,
        Foreground = UiHelpers.SecondaryTextBrush,
        Margin = new Thickness(8, 10, 8, 4),
    };

    private static Border BuildBanner(string glyph, Brush tint, string text, string actionLabel, Action onAction)
    {
        var g = new Grid { ColumnSpacing = 10, Padding = new Thickness(24, 8, 24, 8) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.Children.Add(UiHelpers.Icon(glyph, 13, tint));
        var tb = new TextBlock { Text = text, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        Grid.SetColumn(tb, 1);
        g.Children.Add(tb);
        var btn = new Button { Content = actionLabel, FontSize = 12, Padding = new Thickness(10, 3, 10, 3) };
        btn.Click += (_, _) => onAction();
        Grid.SetColumn(btn, 2);
        g.Children.Add(btn);
        return new Border
        {
            Background = UiHelpers.SubtleBgBrush,
            BorderBrush = UiHelpers.DividerBrush,
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = g,
        };
    }
}
