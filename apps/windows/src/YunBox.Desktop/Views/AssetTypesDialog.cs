using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using YunBox.Core;
using YunBox.Core.Models;
using YunBox.Desktop.ViewModels;

namespace YunBox.Desktop.Views;

public sealed class AssetTypesDialog : ContentDialog
{
    private readonly AssetTypesViewModel _vm;
    private readonly StackPanel _body = new() { Spacing = 14 };
    private readonly HashSet<string> _expanded = new(StringComparer.Ordinal);
    private bool _autoExpanded;
    private bool _dialogClosed;

    public AssetTypesDialog(AssetTypesViewModel vm, XamlRoot xamlRoot)
    {
        _vm = vm;
        XamlRoot = xamlRoot;
        Title = Strings.Get("素材类型", "Asset Types");
        CloseButtonText = Strings.Get("完成", "Done");
        DefaultButton = ContentDialogButton.Close;

        var root = new Grid { RowSpacing = 12, MinWidth = 640, MaxHeight = 580 };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var header = new Grid();
        header.Children.Add(new TextBlock
        {
            Text = Strings.Get("按仓库根目录的规则判断每种素材是否走 LFS；只增删 YunBox 生成的 .gitattributes 规则，不会自动提交。", "Checks repo-root LFS rules; only adds or removes YunBox-managed .gitattributes entries without committing."),
            FontSize = 12,
            Foreground = UiHelpers.SecondaryTextBrush,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 100, 0),
        });
        var refreshBtn = UiHelpers.IconTextButton("\uE72C", Strings.Get("重新读取", "Refresh"), compact: true);
        refreshBtn.HorizontalAlignment = HorizontalAlignment.Right;
        refreshBtn.Click += async (_, _) => { await _vm.RefreshAsync(); Render(); };
        header.Children.Add(refreshBtn);
        root.Children.Add(header);

        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _body };
        Grid.SetRow(scroll, 1);
        root.Children.Add(scroll);

        var footer = new HyperlinkButton
        {
            Content = Strings.Get("素材类型说明", "Asset Types Docs"),
            NavigateUri = new Uri(DocsPage.AssetTypes.Url()),
            FontSize = 12,
        };
        Grid.SetRow(footer, 2);
        root.Children.Add(footer);

        Content = root;
        Action onStateChanged = () =>
        {
            if (!_dialogClosed)
                DispatcherQueue.TryEnqueue(Render);
        };
        _vm.StateChanged += onStateChanged;
        Closed += (_, _) =>
        {
            _dialogClosed = true;
            _vm.StateChanged -= onStateChanged;
        };
        Render();
        _ = LoadAsync();
    }

    private async Task LoadAsync()
    {
        if (_vm.Report is null && !_vm.IsLoading)
            await _vm.RefreshAsync();
        Render();
    }

    private void Render()
    {
        _body.Children.Clear();
        if (!string.IsNullOrEmpty(_vm.Error))
        {
            _body.Children.Add(new TextBlock { Text = _vm.Error, Foreground = UiHelpers.WarningBrush, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true });
        }

        if (_vm.Report is { } report)
        {
            if (!_autoExpanded)
            {
                _autoExpanded = true;
                foreach (var c in report.Categories.Where(c => c.State == "partial"))
                    _expanded.Add(c.Id);
            }

            // Presets
            var presetSection = new StackPanel { Spacing = 8 };
            presetSection.Children.Add(new TextBlock { Text = Strings.Get("预置组合", "Presets"), FontWeight = FontWeights.SemiBold, FontSize = 14 });
            var presetRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            foreach (var preset in report.Presets)
            {
                var applied = report.IsApplied(preset);
                var btn = UiHelpers.IconTextButton(applied ? "\uE73E" : "\uE710", preset.Title, compact: true);
                btn.IsEnabled = !applied && !_vm.IsApplying;
                btn.Click += async (_, _) => { await _vm.AddAsync([preset.Id]); Render(); };
                presetRow.Children.Add(btn);
            }
            presetSection.Children.Add(new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, Content = presetRow });
            _body.Children.Add(presetSection);

            // Categories
            var catSection = new StackPanel { Spacing = 8 };
            catSection.Children.Add(new TextBlock { Text = Strings.Get("类型", "Categories"), FontWeight = FontWeights.SemiBold, FontSize = 14 });
            var card = new StackPanel { Spacing = 0 };
            for (var i = 0; i < report.Categories.Count; i++)
            {
                if (i > 0) card.Children.Add(new Border { Height = 1, Background = UiHelpers.DividerBrush });
                card.Children.Add(BuildCategoryRow(report.Categories[i]));
            }
            catSection.Children.Add(new Border
            {
                Background = UiHelpers.SubtleBgBrush,
                BorderBrush = UiHelpers.CardStrokeBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12, 4, 12, 4),
                Child = card,
            });
            _body.Children.Add(catSection);

            // Plain files
            if (report.PlainFiles.Count > 0)
            {
                var plainSection = new StackPanel { Spacing = 10 };
                var titleRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
                titleRow.Children.Add(UiHelpers.Icon("\uE7BA", 14, UiHelpers.WarningBrush));
                titleRow.Children.Add(new TextBlock
                {
                    Text = Strings.Get($"作为普通文件提交的素材（{report.PlainFiles.Count} 个）", $"Assets committed as regular Git files ({report.PlainFiles.Count})"),
                    FontWeight = FontWeights.SemiBold,
                    FontSize = 14,
                });
                plainSection.Children.Add(titleRow);

                foreach (var group in report.PlainFileGroups)
                {
                    plainSection.Children.Add(BuildPlainGroup(group));
                }
                _body.Children.Add(plainSection);
            }
        }
        else if (_vm.IsLoading)
        {
            _body.Children.Add(new ProgressRing { IsActive = true, Width = 24, Height = 24 });
        }

        if (_vm.Output is not null)
        {
            _body.Children.Add(new Border { Height = 1, Background = UiHelpers.DividerBrush });
            _body.Children.Add(UiHelpers.BuildCommandOutputView(_vm.Output));
        }
    }

    private FrameworkElement BuildCategoryRow(AssetCategory cat)
    {
        var expanded = _expanded.Contains(cat.Id);
        var container = new StackPanel { Spacing = 6, Padding = new Thickness(0, 8, 0, 8) };

        var header = new Grid { ColumnSpacing = 10 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var expandBtn = new Button
        {
            Content = UiHelpers.Icon(expanded ? "\uE70D" : "\uE76C", 10, UiHelpers.SecondaryTextBrush),
            Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            Padding = new Thickness(4),
        };
        expandBtn.Click += (_, _) =>
        {
            if (!_expanded.Add(cat.Id)) _expanded.Remove(cat.Id);
            Render();
        };
        header.Children.Add(expandBtn);

        var (glyph, brush) = cat.State switch
        {
            "lfs" => ("\uE73E", UiHelpers.SuccessBrush),
            "partial" => ("\uE915", UiHelpers.WarningBrush),
            _ => ("\uEA3A", UiHelpers.SecondaryTextBrush),
        };
        var stateIcon = UiHelpers.Icon(glyph, 14, brush);
        stateIcon.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(stateIcon, 1);
        header.Children.Add(stateIcon);

        var info = new StackPanel { Spacing = 2 };
        var nameRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        nameRow.Children.Add(new TextBlock { Text = cat.Title, FontWeight = FontWeights.SemiBold, FontSize = 13 });
        nameRow.Children.Add(new TextBlock { Text = cat.Id, FontFamily = UiHelpers.MonoFont, FontSize = 11, Foreground = UiHelpers.TertiaryTextBrush, VerticalAlignment = VerticalAlignment.Center });
        info.Children.Add(nameRow);

        var stateText = cat.State switch
        {
            "lfs" => Strings.Get("全部走 LFS", "All tracked by LFS"),
            "partial" => Strings.Get($"{cat.TrackedCount}/{cat.Extensions.Count} 走 LFS", $"{cat.TrackedCount}/{cat.Extensions.Count} tracked"),
            _ => Strings.Get("未走 LFS", "Not tracked"),
        };
        var filesText = cat.Files > 0
            ? Strings.Get($"文件 {cat.Files} 个，LFS 指针 {cat.LfsFiles} 个", $"{cat.Files} files, {cat.LfsFiles} LFS pointers")
            : Strings.Get("没有文件", "No files");
        info.Children.Add(new TextBlock { Text = $"{stateText} · {filesText}", FontSize = 11, Foreground = UiHelpers.SecondaryTextBrush });
        Grid.SetColumn(info, 2);
        header.Children.Add(info);

        var btns = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        if (cat.State != "lfs")
        {
            var addBtn = new Button { Content = Strings.Get("添加", "Add"), FontSize = 12, Padding = new Thickness(10, 4, 10, 4), IsEnabled = !_vm.IsApplying };
            addBtn.Click += async (_, _) => { await _vm.AddAsync([cat.Id]); Render(); };
            btns.Children.Add(addBtn);
        }
        if (cat.HasManagedRules)
        {
            var removeBtn = new Button { Content = Strings.Get("移除", "Remove"), FontSize = 12, Padding = new Thickness(10, 4, 10, 4), IsEnabled = !_vm.IsApplying };
            removeBtn.Click += async (_, _) => { await _vm.RemoveAsync([cat.Id]); Render(); };
            btns.Children.Add(removeBtn);
        }
        Grid.SetColumn(btns, 3);
        header.Children.Add(btns);
        container.Children.Add(header);

        if (expanded)
        {
            var extStack = new StackPanel { Spacing = 4, Margin = new Thickness(44, 0, 0, 0) };
            foreach (var ext in cat.Extensions)
            {
                var r = new Grid { ColumnSpacing = 12 };
                r.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(80) });
                r.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(30) });
                r.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                r.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(70) });
                r.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(70) });

                r.Children.Add(new TextBlock { Text = ext.Pattern, FontFamily = UiHelpers.MonoFont, FontSize = 12 });
                var chk = UiHelpers.Icon(ext.Lfs ? "\uE73E" : "\uE738", 11, ext.Lfs ? UiHelpers.SuccessBrush : UiHelpers.SecondaryTextBrush);
                Grid.SetColumn(chk, 1);
                r.Children.Add(chk);
                var src = new TextBlock
                {
                    Text = ext.Managed ? "YunBox" : ext.Lfs ? Strings.Get("其他规则", "Other rule") : "—",
                    FontSize = 11,
                    Foreground = ext.Lfs && !ext.Managed ? UiHelpers.WarningBrush : UiHelpers.SecondaryTextBrush,
                };
                Grid.SetColumn(src, 2);
                r.Children.Add(src);
                var fc = new TextBlock { Text = ext.Files.ToString(), FontSize = 12, HorizontalAlignment = HorizontalAlignment.Right, Foreground = ext.Files > 0 ? null : UiHelpers.TertiaryTextBrush };
                Grid.SetColumn(fc, 3);
                r.Children.Add(fc);
                var lc = new TextBlock { Text = ext.LfsFiles.ToString(), FontSize = 12, HorizontalAlignment = HorizontalAlignment.Right, Foreground = ext.Files == 0 ? UiHelpers.TertiaryTextBrush : (ext.LfsFiles < ext.Files ? UiHelpers.WarningBrush : null) };
                Grid.SetColumn(lc, 4);
                r.Children.Add(lc);
                extStack.Children.Add(r);
            }
            container.Children.Add(extStack);
        }

        return container;
    }

    private FrameworkElement BuildPlainGroup(PlainFileGroup group)
    {
        var title = group.Reason switch
        {
            "case" => Strings.Get("扩展名大小写不同", "Extension case mismatch"),
            "not-renormalized" => Strings.Get("已有 LFS 规则，但提交时还没有", "Committed before LFS rule was added"),
            _ => Strings.Get("没有 LFS 规则", "No LFS rule"),
        };

        var stack = new StackPanel { Spacing = 8 };
        stack.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, FontSize = 13 });

        foreach (var part in group.Parts)
        {
            var partStack = new StackPanel { Spacing = 4 };
            var head = new Grid();
            head.Children.Add(new TextBlock { Text = $"{part.Category.Title} · {part.Files.Count}", FontSize = 12, FontWeight = FontWeights.Medium, VerticalAlignment = VerticalAlignment.Center });
            if (group.Reason != "case")
            {
                var btn = new Button
                {
                    Content = Strings.Get("从下一次提交起改用 LFS", "Convert on next commit"),
                    FontSize = 12,
                    Padding = new Thickness(10, 4, 10, 4),
                    HorizontalAlignment = HorizontalAlignment.Right,
                    IsEnabled = !_vm.IsApplying,
                };
                btn.Click += async (_, _) => { await _vm.AddAsync([part.Category.Id], renormalize: true); Render(); };
                head.Children.Add(btn);
            }
            partStack.Children.Add(head);

            foreach (var file in part.Files.Take(6))
                partStack.Children.Add(new TextBlock { Text = file.Path, FontFamily = UiHelpers.MonoFont, FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis, IsTextSelectionEnabled = true });
            if (part.Files.Count > 6)
                partStack.Children.Add(new TextBlock { Text = Strings.Get($"还有 {part.Files.Count - 6} 个", $"{part.Files.Count - 6} more"), FontSize = 11, Foreground = UiHelpers.SecondaryTextBrush });

            if (group.Reason == "case")
            {
                var patterns = string.Join(" ", part.Files.Select(f => $"'*.{f.Extension}'").Distinct().Order());
                var cmd = $"git lfs track {patterns}\ngit add .gitattributes && git add --renormalize -- {patterns}";
                partStack.Children.Add(new Border
                {
                    Background = UiHelpers.CardBgBrush,
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(8, 6, 8, 6),
                    Child = new TextBlock { Text = cmd, FontFamily = UiHelpers.MonoFont, FontSize = 11, IsTextSelectionEnabled = true, TextWrapping = TextWrapping.Wrap },
                });
            }
            stack.Children.Add(partStack);
        }

        return new Border
        {
            Background = UiHelpers.SubtleBgBrush,
            BorderBrush = UiHelpers.CardStrokeBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12),
            Child = stack,
        };
    }
}
