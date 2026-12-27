using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using YunBox.Core;
using YunBox.Core.Models;
using YunBox.Desktop.Native;
using YunBox.Desktop.ViewModels;

namespace YunBox.Desktop.Views;

public sealed class FreezeEditorWindow : Window
{
    private readonly FreezeViewModel _vm;
    private readonly ComboBox _projectCombo = new() { Header = Strings.Get("项目", "Project"), HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly ComboBox _scopeCombo = new() { Header = Strings.Get("保存到", "Save to"), HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly TextBlock _nowText = new() { FontSize = 12, Foreground = UiHelpers.SecondaryTextBrush };
    private readonly TextBlock _scopeHint = new() { FontSize = 11, Foreground = UiHelpers.SecondaryTextBrush, TextWrapping = TextWrapping.Wrap };
    private readonly TextBox _rulesBox = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 90, FontFamily = UiHelpers.MonoFont, PlaceholderText = "Mo-Fr 09:00-18:00" };
    private readonly TextBox _messageBox = new() { Header = Strings.Get("拦截时显示", "Block message"), PlaceholderText = Strings.Get("例如：工作时间禁止推送，请在 18:00 后推送", "e.g. No pushes during work hours") };
    private readonly TextBox _tzBox = new() { Header = Strings.Get("时区", "Time zone"), PlaceholderText = Strings.Get("留空使用本机时区", "Leave blank for local time zone") };
    private readonly TextBlock _feedbackText = new() { FontSize = 12, Foreground = UiHelpers.WarningBrush, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
    private readonly Button _clearBtn = new();
    private readonly Button _revertBtn = new();
    private readonly Button _applyBtn = new();
    private string _selectedPath;
    private string _selectedScope = "local";
    private string? _loadedPath;
    private int _loadGeneration;

    public FreezeEditorWindow(MainViewModel main, FreezeViewModel vm, string? targetPath = null)
    {
        _vm = vm;
        _selectedPath = targetPath ?? vm.CurrentPath;
        if (_selectedPath == FreezeViewModel.HomePath) _selectedScope = "global";

        Title = Strings.Get("禁推时段 · 云匣", "Freeze Windows · YunBox");
        WindowBackdropHelper.ApplyMicaOrAcrylic(this);
        WindowBackdropHelper.SetAppIcon(this);
        WindowBackdropHelper.ResizeAndCenter(this, 560, 620);

        var root = new Grid
        {
            RequestedTheme = WindowBackdropHelper.ResolveElementTheme(main.Settings.Theme),
            Padding = new Thickness(24, 20, 24, 20),
            RowSpacing = 12,
        };
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var form = new StackPanel { Spacing = 12 };

        foreach (var p in _vm.ProjectPaths)
            _projectCombo.Items.Add(new ComboBoxItem { Content = Path.GetFileName(p), Tag = p });
        _projectCombo.Items.Add(new ComboBoxItem { Content = Strings.Get("不针对项目（只设置全局）", "No project (global only)"), Tag = FreezeViewModel.HomePath });
        _projectCombo.SelectedItem = _projectCombo.Items.Cast<ComboBoxItem>().FirstOrDefault(i => string.Equals((string)i.Tag, _selectedPath, StringComparison.OrdinalIgnoreCase)) ?? _projectCombo.Items[0];
        _projectCombo.SelectionChanged += async (_, _) =>
        {
            _selectedPath = (string)((ComboBoxItem)_projectCombo.SelectedItem).Tag;
            SyncScopeAvailability();
            await ReloadSelectedProjectAsync();
        };
        form.Children.Add(_projectCombo);
        form.Children.Add(_nowText);

        foreach (var sc in FreezeViewModel.EditableScopes)
            _scopeCombo.Items.Add(new ComboBoxItem { Content = FreezeStatus.ScopeShortLabel(sc), Tag = sc });
        SyncScopeAvailability();
        _scopeCombo.SelectionChanged += (_, _) =>
        {
            _selectedScope = (string)((ComboBoxItem)_scopeCombo.SelectedItem).Tag;
            LoadFields();
        };
        form.Children.Add(_scopeCombo);
        form.Children.Add(_scopeHint);

        var rulesHeader = new Grid();
        rulesHeader.Children.Add(new TextBlock { Text = Strings.Get("禁推时段（每行一组 opening_hours 规则）", "Freeze rules (one opening_hours rule per line)"), FontSize = 13, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        var presetBtn = new Button { Content = Strings.Get("插入预设", "Insert Preset"), FontSize = 12, Padding = new Thickness(10, 4, 10, 4), HorizontalAlignment = HorizontalAlignment.Right };
        var presetFlyout = new MenuFlyout();
        foreach (var preset in FreezePreset.All)
        {
            var captured = preset;
            presetFlyout.Items.Add(UiHelpers.CreateMenuItem($"{captured.Title}　{captured.Rules}", "\uE916", () =>
                _rulesBox.Text = string.IsNullOrWhiteSpace(_rulesBox.Text) ? captured.Rules : $"{_rulesBox.Text.TrimEnd()}\n{captured.Rules}"));
        }
        presetBtn.Flyout = presetFlyout;
        rulesHeader.Children.Add(presetBtn);
        form.Children.Add(rulesHeader);
        form.Children.Add(_rulesBox);

        form.Children.Add(_messageBox);

        var tzRow = new Grid { ColumnSpacing = 8 };
        tzRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        tzRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        tzRow.Children.Add(_tzBox);
        var localTz = new Button { Content = Strings.Get("使用本机时区", "Use Local"), VerticalAlignment = VerticalAlignment.Bottom };
        localTz.Click += (_, _) =>
        {
            if (TimeZoneInfo.TryConvertWindowsIdToIanaId(TimeZoneInfo.Local.Id, out var iana))
                _tzBox.Text = iana;
            else
                _tzBox.Text = "";
        };
        Grid.SetColumn(localTz, 1);
        tzRow.Children.Add(localTz);
        form.Children.Add(tzRow);

        form.Children.Add(new HyperlinkButton { Content = Strings.Get("查看时段写法和常见场景", "Freeze window syntax guide"), NavigateUri = new Uri(DocsPage.FreezeSyntax.Url()), FontSize = 12 });
        form.Children.Add(_feedbackText);

        root.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = form });

        var buttons = new Grid();
        _clearBtn.Content = Strings.Get("清除规则", "Clear Rules");
        _clearBtn.Click += async (_, _) =>
        {
            await _vm.ClearAsync(_selectedScope, _selectedPath);
            if (string.IsNullOrEmpty(_vm.Feedback)) LoadFields();
            else _feedbackText.Text = _vm.Feedback;
        };
        buttons.Children.Add(_clearBtn);

        var rightBtns = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        _revertBtn.Content = Strings.Get("还原", "Revert");
        _revertBtn.Click += (_, _) => LoadFields();
        _applyBtn.Content = Strings.Get("应用", "Apply");
        _applyBtn.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
        _applyBtn.Click += async (_, _) =>
        {
            var lines = _rulesBox.Text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
            if (lines.Count == 0)
                await _vm.ClearAsync(_selectedScope, _selectedPath);
            else
                await _vm.ApplyRulesAsync(lines, _selectedScope, _messageBox.Text.Trim(), _tzBox.Text.Trim(), _selectedPath);
            if (string.IsNullOrEmpty(_vm.Feedback)) LoadFields();
            else _feedbackText.Text = _vm.Feedback;
        };
        rightBtns.Children.Add(_revertBtn);
        rightBtns.Children.Add(_applyBtn);
        buttons.Children.Add(rightBtns);
        Grid.SetRow(buttons, 1);
        root.Children.Add(buttons);

        Content = root;
        _ = ReloadSelectedProjectAsync();
    }

    private void SyncScopeAvailability()
    {
        var globalOnly = string.Equals(_selectedPath, FreezeViewModel.HomePath, StringComparison.OrdinalIgnoreCase);
        if (globalOnly) _selectedScope = "global";
        _scopeCombo.SelectedItem = _scopeCombo.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == _selectedScope);
        _scopeCombo.IsEnabled = !globalOnly;
    }

    private async Task ReloadSelectedProjectAsync()
    {
        var generation = ++_loadGeneration;
        var target = _selectedPath;
        _loadedPath = null;
        SetFormEnabled(false);
        _rulesBox.Text = "";
        _messageBox.Text = "";
        _tzBox.Text = "";
        _nowText.Text = Strings.Get("正在读取…", "Loading…");
        _nowText.Foreground = UiHelpers.SecondaryTextBrush;
        _feedbackText.Text = "";

        await _vm.RefreshAsync([target]);
        if (generation != _loadGeneration) return;
        LoadFields();
    }

    private void SetFormEnabled(bool enabled)
    {
        _rulesBox.IsEnabled = enabled;
        _messageBox.IsEnabled = enabled;
        _tzBox.IsEnabled = enabled;
        _clearBtn.IsEnabled = enabled;
        _revertBtn.IsEnabled = enabled;
        _applyBtn.IsEnabled = enabled;
    }

    private void LoadFields()
    {
        _scopeHint.Text = _selectedScope switch
        {
            "shared" => Strings.Get("写进 .yunbox/config，提交后对团队生效。", "Saved to .yunbox/config for the whole team."),
            "global" => Strings.Get("写进 ~/.gitconfig，对本机所有仓库生效。", "Saved to ~/.gitconfig for all local repositories."),
            _ => Strings.Get("写进 .git/config，仅影响本仓库。", "Saved to .git/config for this clone only."),
        };

        if (_vm.Statuses.TryGetValue(_selectedPath, out var st) && !_vm.Errors.ContainsKey(_selectedPath))
        {
            _loadedPath = _selectedPath;
            _nowText.Text = st.Check.IsFrozen
                ? Strings.Get($"现在：禁推中 · {st.Check.OpensLabel}", $"Now: Frozen · {st.Check.OpensLabel}")
                : Strings.Get("现在：可以推送", "Now: Open to push");
            _nowText.Foreground = st.Check.IsFrozen ? UiHelpers.DangerBrush : UiHelpers.SecondaryTextBrush;

            var wins = st.WindowsIn(_selectedScope);
            _rulesBox.Text = string.Join("\n", wins.Select(w => w.Window));
            _messageBox.Text = st.MessageIn(_selectedScope) ?? "";
            _tzBox.Text = wins.FirstOrDefault()?.TimeZone ?? "";
            SetFormEnabled(true);
        }
        else
        {
            _loadedPath = null;
            _rulesBox.Text = "";
            _messageBox.Text = "";
            _tzBox.Text = "";
            SetFormEnabled(false);
            _nowText.Text = _vm.Errors.GetValueOrDefault(_selectedPath) ?? Strings.Get("正在读取…", "Loading…");
            _nowText.Foreground = _vm.Errors.ContainsKey(_selectedPath) ? UiHelpers.WarningBrush : UiHelpers.SecondaryTextBrush;
        }
        _feedbackText.Text = _vm.Feedback ?? "";
        _ = _loadedPath;
    }
}
