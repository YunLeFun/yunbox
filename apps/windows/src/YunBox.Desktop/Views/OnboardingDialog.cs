using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using YunBox.Core;
using YunBox.Desktop.ViewModels;

namespace YunBox.Desktop.Views;

public sealed class OnboardingDialog : ContentDialog
{
    private readonly MainViewModel _main;
    private readonly OnboardingViewModel _vm;
    private readonly Window _owner;
    private readonly Action _openStorage;
    private readonly Action _openSettings;
    private readonly Action<string> _selectRepository;
    private readonly StackPanel _body = new() { Spacing = 14 };
    private readonly ProgressBar _progress = new() { Maximum = 4, Value = 1 };
    private readonly TextBlock _stepLabel = new() { FontSize = 12, Foreground = UiHelpers.SecondaryTextBrush };
    private readonly Button _backBtn = new();
    private readonly Button _nextBtn = new();
    private int _step;

    public OnboardingDialog(MainViewModel main, Window owner, Action openStorage, Action openSettings, Action<string> selectRepository)
    {
        _main = main;
        _vm = new OnboardingViewModel(main);
        _owner = owner;
        _openStorage = openStorage;
        _openSettings = openSettings;
        _selectRepository = selectRepository;

        XamlRoot = owner.Content.XamlRoot;
        Title = Strings.Get("开始使用云匣", "Get Started with YunBox");
        CloseButtonText = Strings.Get("稍后设置", "Later");

        var root = new Grid { RowSpacing = 14, MinWidth = 540, MinHeight = 360 };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var top = new Grid();
        top.Children.Add(new TextBlock { Text = Strings.Get("检查推送体积，让素材上传更安心。", "Inspect push sizes before large assets leave your machine."), FontSize = 13, Foreground = UiHelpers.SecondaryTextBrush });
        _stepLabel.HorizontalAlignment = HorizontalAlignment.Right;
        top.Children.Add(_stepLabel);
        root.Children.Add(top);

        Grid.SetRow(_progress, 1);
        root.Children.Add(_progress);

        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _body };
        Grid.SetRow(scroll, 2);
        root.Children.Add(scroll);

        var nav = new Grid();
        _backBtn.Content = Strings.Get("上一步", "Back");
        _backBtn.Click += (_, _) => { if (_step > 0) { _step--; Render(); } };
        nav.Children.Add(_backBtn);

        _nextBtn.HorizontalAlignment = HorizontalAlignment.Right;
        _nextBtn.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
        _nextBtn.Click += (_, _) =>
        {
            if (_step < 3) { _step++; Render(); }
            else
            {
                _main.Settings.OnboardingCompleted = true;
                _main.SaveSettings();
                Hide();
            }
        };
        nav.Children.Add(_nextBtn);
        Grid.SetRow(nav, 3);
        root.Children.Add(nav);

        Content = root;
        Render();
        _ = LoadAsync();
    }

    private async Task LoadAsync()
    {
        await _vm.RefreshAsync();
        Render();
    }

    private void Render()
    {
        _stepLabel.Text = $"{_step + 1} / 4";
        _progress.Value = _step + 1;
        _backBtn.Visibility = _step > 0 ? Visibility.Visible : Visibility.Collapsed;
        _nextBtn.Content = _step == 3
            ? Strings.Get("开始使用", "Finish")
            : (_step == 2 && _vm.Status?.IsProtected != true ? Strings.Get("暂不启用，继续", "Skip & Continue") : Strings.Get("下一步", "Next"));

        _nextBtn.IsEnabled = !_vm.IsBusy && _step switch
        {
            0 => _vm.Status?.Ready == true,
            1 => _vm.Status?.Repository == true,
            _ => true,
        };

        _body.Children.Clear();
        switch (_step)
        {
            case 0: RenderEnvironment(); break;
            case 1: RenderRepository(); break;
            case 2: RenderProtection(); break;
            default: RenderStorage(); break;
        }

        if (!string.IsNullOrEmpty(_vm.Error))
            _body.Children.Add(new TextBlock { Text = _vm.Error, Foreground = UiHelpers.WarningBrush, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true });
    }

    private void RenderEnvironment()
    {
        _body.Children.Add(new TextBlock { Text = Strings.Get("检查运行环境", "Environment Check"), FontWeight = FontWeights.SemiBold, FontSize = 15 });
        _body.Children.Add(new TextBlock { Text = Strings.Get("云匣内置命令行组件，需要本机的 Node.js、Git 和 Git LFS。", "YunBox bundles the CLI and uses your local Node.js, Git, and Git LFS."), FontSize = 13, TextWrapping = TextWrapping.Wrap });
        if (_vm.Status is { } st)
        {
            _body.Children.Add(ToolRow("Node.js", st.Node, st.NodeReady));
            _body.Children.Add(ToolRow("Git", st.Git.Version ?? st.Git.Reason ?? "—", st.Git.Found));
            _body.Children.Add(ToolRow("Git LFS", st.Lfs.Version ?? st.Lfs.Reason ?? "—", st.Lfs.Found));
            if (!st.Ready)
                _body.Children.Add(new TextBlock { Text = Strings.Get("需要 Node.js 22.18+、24.11+ 或 26+，Git 2.30+ 和 Git LFS 3.2+。", "Requires Node.js 22.18+, 24.11+ or 26+, Git 2.30+, and Git LFS 3.2+."), Foreground = UiHelpers.WarningBrush, FontSize = 12, TextWrapping = TextWrapping.Wrap });
        }
        else if (_vm.IsBusy)
        {
            _body.Children.Add(new ProgressRing { IsActive = true, Width = 24, Height = 24 });
        }

        var btns = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var recheck = new Button { Content = Strings.Get("重新检查", "Recheck"), IsEnabled = !_vm.IsBusy };
        recheck.Click += async (_, _) => { await _vm.RefreshAsync(); Render(); };
        btns.Children.Add(recheck);
        var settingsBtn = new Button { Content = Strings.Get("打开设置", "Settings") };
        settingsBtn.Click += (_, _) => { Hide(); _openSettings(); };
        btns.Children.Add(settingsBtn);
        _body.Children.Add(btns);
    }

    private void RenderRepository()
    {
        _body.Children.Add(new TextBlock { Text = Strings.Get("选择一个 Git 仓库", "Choose a Git Repository"), FontWeight = FontWeights.SemiBold, FontSize = 15 });
        _body.Children.Add(new TextBlock { Text = Strings.Get("推送保护可以单独使用，无需配置云存储。", "Push protection works standalone without configuring cloud storage."), FontSize = 13 });
        if (_main.Repository is not null)
        {
            _body.Children.Add(new Border
            {
                Background = UiHelpers.SubtleBgBrush,
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(12, 8, 12, 8),
                Child = new TextBlock { Text = _main.Repository, FontFamily = UiHelpers.MonoFont, FontSize = 12, IsTextSelectionEnabled = true },
            });
        }
        var choose = new Button { Content = Strings.Get("选择仓库…", "Choose Folder…") };
        choose.Click += async (_, _) =>
        {
            var folder = await UiHelpers.PickFolderAsync(_owner);
            if (folder is not null)
            {
                _selectRepository(folder);
                await _vm.RefreshAsync();
                Render();
            }
        };
        _body.Children.Add(choose);
    }

    private void RenderProtection()
    {
        _body.Children.Add(new TextBlock { Text = Strings.Get("启用推送保护", "Enable Push Protection"), FontWeight = FontWeights.SemiBold, FontSize = 15 });
        _body.Children.Add(new TextBlock { Text = Strings.Get("每次推送先检查体积和禁推时段，关闭云匣后仍然生效。超限时弹出原生 Windows 确认窗。", "Checks sizes and freeze windows before every push, even when YunBox is closed. Shows a native Windows confirmation dialog when needed."), FontSize = 12, Foreground = UiHelpers.SecondaryTextBrush, TextWrapping = TextWrapping.Wrap });

        var confirmChk = new CheckBox { Content = Strings.Get("超限时询问是否继续", "Ask for confirmation when over budget"), IsChecked = _vm.Confirm };
        var alwaysChk = new CheckBox { Content = Strings.Get("每次推送都弹出确认界面", "Confirm every push"), IsChecked = _vm.ConfirmAlways, IsEnabled = _vm.Confirm };
        var globalChk = new CheckBox { Content = Strings.Get("启用全局保护（普通仓库）", "Enable global protection (standard repos)"), IsChecked = _vm.Globally };

        confirmChk.Checked += (_, _) => { _vm.Confirm = true; alwaysChk.IsEnabled = true; };
        confirmChk.Unchecked += (_, _) => { _vm.Confirm = false; alwaysChk.IsEnabled = false; };
        alwaysChk.Checked += (_, _) => _vm.ConfirmAlways = true;
        alwaysChk.Unchecked += (_, _) => _vm.ConfirmAlways = false;
        globalChk.Checked += (_, _) => _vm.Globally = true;
        globalChk.Unchecked += (_, _) => _vm.Globally = false;

        _body.Children.Add(confirmChk);
        _body.Children.Add(alwaysChk);
        _body.Children.Add(globalChk);

        if (_vm.Status is { } st)
        {
            var statusRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            statusRow.Children.Add(UiHelpers.Icon(st.IsProtected ? "\uE73E" : "\uE7BA", 14, st.IsProtected ? UiHelpers.SuccessBrush : UiHelpers.SecondaryTextBrush));
            statusRow.Children.Add(new TextBlock
            {
                Text = st.IsProtected
                    ? (st.Scope == "global" ? Strings.Get("当前仓库已受全局保护", "Protected globally") : Strings.Get("当前仓库已启用推送保护", "Protected locally"))
                    : Strings.Get("当前仓库尚未启用推送保护", "Not protected yet"),
                FontSize = 12,
                Foreground = st.IsProtected ? UiHelpers.SuccessBrush : UiHelpers.SecondaryTextBrush,
            });
            _body.Children.Add(statusRow);
        }

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var apply = new Button
        {
            Content = _vm.Status?.IsOverridden == true
                ? Strings.Get("修复兼容接入", "Repair Compatibility")
                : (_vm.Status?.NeedsCompatibility == true ? Strings.Get("兼容接入当前仓库", "Attach Compatible Hook") : Strings.Get("应用保护设置", "Apply Protection")),
            IsEnabled = !_vm.IsBusy && _vm.Status?.Repository == true,
        };
        apply.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
        apply.Click += async (_, _) =>
        {
            var kind = _vm.Status?.IsOverridden == true ? HookActionKind.Repair : HookActionKind.Install;
            await _vm.ExecuteActionAsync(kind);
            Render();
        };
        actions.Children.Add(apply);

        if (_vm.Status?.GlobalInstalled == true)
        {
            var removeGlobal = new Button { Content = Strings.Get("移除全局保护", "Remove Global"), IsEnabled = !_vm.IsBusy };
            removeGlobal.Click += async (_, _) => { await _vm.ExecuteActionAsync(HookActionKind.RemoveGlobal); Render(); };
            actions.Children.Add(removeGlobal);
        }
        _body.Children.Add(actions);

        _body.Children.Add(new TextBlock
        {
            Text = Strings.Get(
                $"已知仓库：已保护 {_vm.Coverage.Protected}，待兼容接入 {_vm.Coverage.Pending}，未启用 {_vm.Coverage.Unprotected}，无法读取 {_vm.Coverage.Unavailable}",
                $"Known repos: {_vm.Coverage.Protected} protected, {_vm.Coverage.Pending} pending, {_vm.Coverage.Unprotected} unprotected, {_vm.Coverage.Unavailable} unavailable"),
            FontSize = 11,
            Foreground = UiHelpers.SecondaryTextBrush,
        });
    }

    private void RenderStorage()
    {
        _body.Children.Add(new TextBlock { Text = Strings.Get("接入素材存储（可选）", "Connect Asset Storage (Optional)"), FontWeight = FontWeights.SemiBold, FontSize = 15 });
        _body.Children.Add(new TextBlock { Text = Strings.Get("把 Git LFS 素材存入自己的 COS、R2 或 S3 兼容存储。也可以稍后从右上角的「存储」入口配置。", "Store Git LFS assets in your own COS, R2, or S3-compatible bucket. You can also configure this later via the Storage button."), FontSize = 13, TextWrapping = TextWrapping.Wrap });
        var btn = new Button { Content = Strings.Get("配置素材存储…", "Configure Storage…") };
        btn.Click += (_, _) =>
        {
            _main.Settings.OnboardingCompleted = true;
            _main.SaveSettings();
            Hide();
            _openStorage();
        };
        _body.Children.Add(btn);
    }

    private static Grid ToolRow(string name, string value, bool ok)
    {
        var g = new Grid { ColumnSpacing = 8 };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.Children.Add(UiHelpers.Icon(ok ? "\uE73E" : "\uE7BA", 14, ok ? UiHelpers.SuccessBrush : UiHelpers.WarningBrush));
        var nt = new TextBlock { Text = name, FontWeight = FontWeights.SemiBold, FontSize = 13 };
        Grid.SetColumn(nt, 1);
        g.Children.Add(nt);
        var vt = new TextBlock { Text = value, FontSize = 12, Foreground = UiHelpers.SecondaryTextBrush, HorizontalAlignment = HorizontalAlignment.Right, TextTrimming = TextTrimming.CharacterEllipsis };
        Grid.SetColumn(vt, 2);
        g.Children.Add(vt);
        return g;
    }
}
