using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Foundation;
using Windows.UI;
using YunBox.Core;
using YunBox.Core.Models;
using YunBox.Core.Services;

namespace YunBox.Desktop.Views;

/// <summary>
/// Inline preview pane for the selected changed file:
/// image comparison (side-by-side / draggable slider / toggle),
/// text diff (unified / side-by-side SplitDiff), or external preview for other binaries.
/// </summary>
public sealed class ChangeDetailControl : UserControl
{
    private readonly ContentReader? _reader;
    private readonly Func<string, string, string> _previewPathFactory;
    private readonly string? _repositoryRoot;
    private readonly string? _lfsObjectsDirOverride;
    private readonly FileRow _row;
    private readonly InspectionChange? _change;
    private readonly AppSettings? _settings;
    private readonly Action? _onSettingsChanged;

    private readonly Grid _bodyHost = new() { VerticalAlignment = VerticalAlignment.Stretch };
    private string? _exportedAfter;
    private string? _exportedBefore;
    private CancellationTokenSource? _loadCts;
    private string _imageMode;
    private string _diffMode;
    private double _sliderFraction = 0.5;
    private bool _showingBefore;

    public ChangeDetailControl(
        FileRow row,
        InspectionChange? change,
        ContentReader? reader,
        Func<string, string, string> previewPathFactory,
        string? repositoryRoot = null,
        AppSettings? settings = null,
        Action? onSettingsChanged = null,
        string? lfsObjectsDirOverride = null)
    {
        _row = row;
        _change = change;
        _reader = reader;
        _previewPathFactory = previewPathFactory;
        _repositoryRoot = repositoryRoot;
        _settings = settings;
        _onSettingsChanged = onSettingsChanged;
        _lfsObjectsDirOverride = lfsObjectsDirOverride;
        _imageMode = settings?.ImageCompareMode ?? "sideBySide";
        _diffMode = settings?.TextDiffMode ?? "unified";

        var card = new Border
        {
            Background = UiHelpers.CardBgBrush,
            BorderBrush = UiHelpers.CardStrokeBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(14, 12, 14, 12),
        };

        var root = new Grid { RowSpacing = 10 };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        root.Children.Add(BuildHeader());
        Grid.SetRow(_bodyHost, 1);
        root.Children.Add(_bodyHost);
        card.Child = root;
        Content = card;

        _bodyHost.Children.Add(new ProgressRing { IsActive = true, Width = 22, Height = 22, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });

        Unloaded += (_, _) => _loadCts?.Cancel();
        _ = LoadAsync();
    }

    private FrameworkElement BuildHeader()
    {
        var path = _change?.Path ?? _row.DisplayPath;
        var container = new StackPanel { Spacing = 4 };

        var topRow = new Grid { ColumnSpacing = 8 };
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var left = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        if (_change is not null)
            left.Children.Add(UiHelpers.CreateBadge(_change.StatusLabel, UiHelpers.ChangeColor(_change.Status)));
        left.Children.Add(new TextBlock
        {
            Text = path,
            FontWeight = FontWeights.SemiBold,
            FontSize = 13,
            TextTrimming = TextTrimming.CharacterEllipsis,
            IsTextSelectionEnabled = true,
            VerticalAlignment = VerticalAlignment.Center,
        });
        left.Children.Add(UiHelpers.CreateTag(_row.Kind.Label()));
        topRow.Children.Add(left);

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        var openBtn = UiHelpers.IconTextButton("\uE8A7", Strings.Get("外部打开", "Open"), compact: true);
        openBtn.Click += (_, _) => { if (_exportedAfter is not null) UiHelpers.OpenFileWithDefaultApp(_exportedAfter); };
        actions.Children.Add(openBtn);

        if (_repositoryRoot is not null && _row.Object.Paths.Count > 0)
        {
            var full = Path.GetFullPath(Path.Combine(_repositoryRoot, _row.Object.Paths[0]));
            if (File.Exists(full))
            {
                var revealBtn = UiHelpers.IconTextButton("\uED25", Strings.Get("资源管理器", "Explorer"), compact: true);
                revealBtn.Click += (_, _) => UiHelpers.RevealInExplorer(full);
                actions.Children.Add(revealBtn);
            }
        }

        var copyBtn = UiHelpers.IconTextButton("\uE8C8", Strings.Get("复制路径", "Copy Path"), compact: true);
        copyBtn.IsEnabled = _row.Object.Paths.Count > 0;
        copyBtn.Click += (_, _) => UiHelpers.CopyToClipboard(string.Join("\n", _row.Object.Paths));
        actions.Children.Add(copyBtn);

        Grid.SetColumn(actions, 1);
        topRow.Children.Add(actions);
        container.Children.Add(topRow);

        var meta = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        meta.Children.Add(new TextBlock { Text = BuildSizeSummary(), FontSize = 12, Foreground = UiHelpers.SecondaryTextBrush });
        meta.Children.Add(new TextBlock { Text = "·", FontSize = 12, Foreground = UiHelpers.TertiaryTextBrush });
        meta.Children.Add(new TextBlock
        {
            Text = _row.Object.Oid,
            FontFamily = UiHelpers.MonoFont,
            FontSize = 11,
            Foreground = UiHelpers.SecondaryTextBrush,
            IsTextSelectionEnabled = true,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        container.Children.Add(meta);
        container.Children.Add(new Border { Height = 1, Background = UiHelpers.DividerBrush, Margin = new Thickness(0, 6, 0, 0) });
        return container;
    }

    private bool IsFinalPushedVersion =>
        _change is not null && string.Equals(_change.AfterOid, _row.Object.Oid, StringComparison.Ordinal);

    private string BuildSizeSummary()
    {
        if (_change is null || !IsFinalPushedVersion)
            return Strings.Get(
                $"历史版本 · {ByteFormatter.Format(_row.Object.Bytes)} · {_row.Object.Bytes:N0} B",
                $"Historical version · {ByteFormatter.Format(_row.Object.Bytes)} · {_row.Object.Bytes:N0} B");
        string Side(long? bytes, bool absent) => absent ? Strings.Get("无", "None") : bytes is { } b ? ByteFormatter.Format(b) : Strings.Get("未知", "Unknown");
        var text = $"{Side(_change.BeforeBytes, _change.Status is "added" or "transient")} → {Side(_change.AfterBytes, _change.Status is "deleted" or "transient")}";
        if (_change.BeforeBytes is { } bf && _change.AfterBytes is { } af && bf != af)
            text += $"（{(af > bf ? "+" : "−")}{ByteFormatter.Format(Math.Abs(af - bf))}）";
        if (_change.Versions > 1)
            text += Strings.Get($" · 本次上传 {_change.Versions} 个版本", $" · {_change.Versions} versions in push");
        return text;
    }

    private async Task LoadAsync()
    {
        if (_reader is null)
        {
            ShowError(Strings.Get("无法读取仓库内容。", "Repository content reader is unavailable."));
            return;
        }

        _loadCts = new CancellationTokenSource();
        var ct = _loadCts.Token;
        try
        {
            var path = _change?.Path ?? _row.DisplayPath;
            var modified = IsFinalPushedVersion && _change?.Status == "modified";
            var afterFile = _previewPathFactory(_row.Object.Oid, ContentReader.SanitizeFileName(path, modified ? Strings.Get("推送后", "after") : (!IsFinalPushedVersion && _change is not null ? Strings.Get("历史版本", "historical") : null)));
            await _reader.ExportAsync(_row.Object.Oid, afterFile, _lfsObjectsDirOverride, ct);
            _exportedAfter = afterFile;

            string? beforeFile = null;
            string? beforeNote = null;
            if (modified && _change?.BeforeOid is { } beforeOid)
            {
                var candidate = _previewPathFactory(beforeOid, ContentReader.SanitizeFileName(path, Strings.Get("推送前", "before")));
                try
                {
                    await _reader.ExportAsync(beforeOid, candidate, _lfsObjectsDirOverride, ct);
                    beforeFile = candidate;
                    _exportedBefore = candidate;
                }
                catch (OperationCanceledException) { throw; }
                catch
                {
                    beforeNote = Strings.Get("推送前的版本不在本地（LFS 旧版本可能尚未下载），只能显示推送后的版本。", "Previous version is not available locally; showing only the pushed version.");
                }
            }
            else if (modified)
            {
                beforeNote = Strings.Get("推送前的版本不在本地，只能显示推送后的版本。", "Previous version is not available locally; showing only the pushed version.");
            }

            var kind = ContentReader.DetectKind(afterFile, path);
            if (ct.IsCancellationRequested) return;

            switch (kind)
            {
                case PreviewKind.Image:
                    await ShowImageComparisonAsync(beforeFile, afterFile, beforeNote);
                    break;
                case PreviewKind.Text:
                    if (modified && beforeFile is null)
                    {
                        var text = await File.ReadAllTextAsync(afterFile, ct);
                        ShowPlainText(text, beforeNote);
                    }
                    else
                    {
                        var diff = await _reader.DiffAsync(beforeFile, afterFile, ct);
                        if (ct.IsCancellationRequested) return;
                        if (diff is null) ShowOtherPreview(afterFile, beforeNote);
                        else ShowTextDiff(diff, beforeNote);
                    }
                    break;
                default:
                    ShowOtherPreview(afterFile, beforeNote);
                    break;
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            ShowError(ex.Message);
        }
    }

    private void ShowError(string message)
    {
        _bodyHost.Children.Clear();
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        panel.Children.Add(UiHelpers.Icon("\uE7BA", 16, UiHelpers.WarningBrush));
        panel.Children.Add(new TextBlock { Text = message, Foreground = UiHelpers.SecondaryTextBrush, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true });
        _bodyHost.Children.Add(panel);
    }

    private void ShowOtherPreview(string filePath, string? note)
    {
        _bodyHost.Children.Clear();
        var stack = new StackPanel { Spacing = 10, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        stack.Children.Add(UiHelpers.Icon("\uE8A5", 40, UiHelpers.SecondaryTextBrush));
        stack.Children.Add(new TextBlock { Text = Strings.Get("这种文件没有内嵌预览，可以用系统默认程序打开。", "No inline preview for this file type. Open it with the default app."), Foreground = UiHelpers.SecondaryTextBrush });
        if (!string.IsNullOrEmpty(note))
            stack.Children.Add(new TextBlock { Text = note, FontSize = 12, Foreground = UiHelpers.SecondaryTextBrush, HorizontalAlignment = HorizontalAlignment.Center });
        var btn = UiHelpers.IconTextButton("\uE8A7", Strings.Get("打开文件", "Open File"));
        btn.HorizontalAlignment = HorizontalAlignment.Center;
        btn.Click += (_, _) => UiHelpers.OpenFileWithDefaultApp(filePath);
        stack.Children.Add(btn);
        _bodyHost.Children.Add(stack);
    }

    private async Task ShowImageComparisonAsync(string? beforeFile, string afterFile, string? beforeNote)
    {
        var afterBmp = await LoadBitmapAsync(afterFile);
        var beforeBmp = beforeFile is not null ? await LoadBitmapAsync(beforeFile) : null;

        void Render()
        {
            _bodyHost.Children.Clear();
            var root = new Grid { RowSpacing = 8 };
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            if (beforeBmp is not null)
            {
                var toolbar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                foreach (var (id, label) in new[]
                {
                    ("sideBySide", Strings.Get("并排", "Side by Side")),
                    ("slider", Strings.Get("滑块", "Slider")),
                    ("toggle", Strings.Get("切换", "Toggle")),
                })
                {
                    var btn = new ToggleButtonLike(label, _imageMode == id, () =>
                    {
                        _imageMode = id;
                        if (_settings is not null) { _settings.ImageCompareMode = id; _onSettingsChanged?.Invoke(); }
                        Render();
                    });
                    toolbar.Children.Add(btn.Element);
                }

                if (_imageMode == "toggle")
                {
                    toolbar.Children.Add(new Border { Width = 1, Height = 16, Background = UiHelpers.DividerBrush, Margin = new Thickness(4, 0, 4, 0) });
                    toolbar.Children.Add(new ToggleButtonLike(Strings.Get("推送前", "Before"), _showingBefore, () => { _showingBefore = true; Render(); }).Element);
                    toolbar.Children.Add(new ToggleButtonLike(Strings.Get("推送后", "After"), !_showingBefore, () => { _showingBefore = false; Render(); }).Element);
                }
                else if (_imageMode == "slider")
                {
                    toolbar.Children.Add(new TextBlock
                    {
                        Text = Strings.Get("拖动分隔线对比", "Drag the divider to compare"),
                        FontSize = 12,
                        Foreground = UiHelpers.SecondaryTextBrush,
                        VerticalAlignment = VerticalAlignment.Center,
                        Margin = new Thickness(8, 0, 0, 0),
                    });
                }

                root.Children.Add(toolbar);

                var stage = new Grid();
                Grid.SetRow(stage, 1);
                if (_imageMode == "sideBySide")
                {
                    var cols = new Grid { ColumnSpacing = 8 };
                    cols.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    cols.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    cols.Children.Add(BuildImagePane(beforeBmp, Strings.Get("推送前", "Before")));
                    var rightPane = BuildImagePane(afterBmp, Strings.Get("推送后", "After"));
                    Grid.SetColumn(rightPane, 1);
                    cols.Children.Add(rightPane);
                    stage.Children.Add(cols);
                }
                else if (_imageMode == "toggle")
                {
                    var pane = BuildImagePane(_showingBefore ? beforeBmp : afterBmp, _showingBefore ? Strings.Get("推送前", "Before") : Strings.Get("推送后", "After"));
                    pane.Tapped += (_, _) => { _showingBefore = !_showingBefore; Render(); };
                    stage.Children.Add(pane);
                }
                else
                {
                    stage.Children.Add(BuildSliderPane(beforeBmp, afterBmp));
                }
                root.Children.Add(stage);
            }
            else
            {
                if (!string.IsNullOrEmpty(beforeNote))
                {
                    var notePanel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
                    notePanel.Children.Add(UiHelpers.Icon("\uE946", 12, UiHelpers.SecondaryTextBrush));
                    notePanel.Children.Add(new TextBlock { Text = beforeNote, FontSize = 12, Foreground = UiHelpers.SecondaryTextBrush });
                    root.Children.Add(notePanel);
                }
                var pane = BuildImagePane(afterBmp, Strings.Get("推送后", "After"));
                Grid.SetRow(pane, 1);
                root.Children.Add(pane);
            }

            _bodyHost.Children.Add(root);
        }

        Render();
    }

    private FrameworkElement BuildSliderPane(BitmapImage before, BitmapImage after)
    {
        var container = new Grid
        {
            Background = UiHelpers.SubtleBgBrush,
            CornerRadius = new CornerRadius(6),
            MinHeight = 200,
        };

        var afterImg = new Image { Source = after, Stretch = Stretch.Uniform };
        var beforeImg = new Image { Source = before, Stretch = Stretch.Uniform };
        var clipGeom = new RectangleGeometry();
        beforeImg.Clip = clipGeom;

        var divider = new Border
        {
            Width = 2,
            Background = new SolidColorBrush(Colors.White),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Stretch,
            IsHitTestVisible = false,
        };

        void UpdateClip()
        {
            var w = container.ActualWidth;
            var h = container.ActualHeight;
            if (w <= 0 || h <= 0) return;
            var splitX = w * Math.Clamp(_sliderFraction, 0, 1);
            clipGeom.Rect = new Rect(0, 0, splitX, h);
            divider.Margin = new Thickness(splitX - 1, 0, 0, 0);
        }

        var dragging = false;
        container.SizeChanged += (_, _) => UpdateClip();
        container.PointerPressed += (_, e) =>
        {
            dragging = true;
            container.CapturePointer(e.Pointer);
            if (container.ActualWidth > 0) { _sliderFraction = e.GetCurrentPoint(container).Position.X / container.ActualWidth; UpdateClip(); }
        };
        container.PointerMoved += (_, e) =>
        {
            if (dragging && container.ActualWidth > 0)
            {
                _sliderFraction = e.GetCurrentPoint(container).Position.X / container.ActualWidth;
                UpdateClip();
            }
        };
        container.PointerReleased += (_, e) => { dragging = false; container.ReleasePointerCapture(e.Pointer); };
        container.PointerCanceled += (_, _) => dragging = false;

        container.Children.Add(afterImg);
        container.Children.Add(beforeImg);
        container.Children.Add(divider);
        container.Children.Add(BuildCaption($"{Strings.Get("推送前", "Before")} · {before.PixelWidth}×{before.PixelHeight}", HorizontalAlignment.Left));
        container.Children.Add(BuildCaption($"{Strings.Get("推送后", "After")} · {after.PixelWidth}×{after.PixelHeight}", HorizontalAlignment.Right));
        return container;
    }

    private static Border BuildImagePane(BitmapImage bmp, string label)
    {
        var grid = new Grid();
        grid.Children.Add(new Image { Source = bmp, Stretch = Stretch.Uniform, Margin = new Thickness(4) });
        grid.Children.Add(BuildCaption($"{label} · {bmp.PixelWidth}×{bmp.PixelHeight}", HorizontalAlignment.Left));
        return new Border
        {
            Background = UiHelpers.SubtleBgBrush,
            CornerRadius = new CornerRadius(6),
            MinHeight = 180,
            Child = grid,
        };
    }

    private static Border BuildCaption(string text, HorizontalAlignment alignment) => new()
    {
        Background = new SolidColorBrush(Color.FromArgb(170, 20, 20, 24)),
        CornerRadius = new CornerRadius(4),
        Padding = new Thickness(6, 2, 6, 2),
        Margin = new Thickness(8),
        HorizontalAlignment = alignment,
        VerticalAlignment = VerticalAlignment.Top,
        Child = new TextBlock { Text = text, FontSize = 11, Foreground = new SolidColorBrush(Colors.White) },
    };

    private static async Task<BitmapImage> LoadBitmapAsync(string filePath)
    {
        var bmp = new BitmapImage();
        using var stream = File.OpenRead(filePath);
        await bmp.SetSourceAsync(stream.AsRandomAccessStream());
        return bmp;
    }

    private void ShowPlainText(string content, string? beforeNote)
    {
        const int lineLimit = 3000;
        _bodyHost.Children.Clear();
        var root = new Grid { RowSpacing = 6 };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var top = new StackPanel { Spacing = 4 };
        if (!string.IsNullOrEmpty(beforeNote))
            top.Children.Add(new TextBlock { Text = beforeNote, FontSize = 12, Foreground = UiHelpers.SecondaryTextBrush, TextWrapping = TextWrapping.Wrap });
        root.Children.Add(top);

        var lines = content.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var linesPanel = new StackPanel { Spacing = 0, Padding = new Thickness(8, 4, 8, 4) };
        foreach (var line in lines.Take(lineLimit))
        {
            linesPanel.Children.Add(new TextBlock
            {
                Text = line.Length == 0 ? " " : line,
                FontFamily = UiHelpers.MonoFont,
                FontSize = 12,
                IsTextSelectionEnabled = true,
            });
        }
        if (lines.Length > lineLimit)
            linesPanel.Children.Add(new TextBlock { Text = Strings.Get($"文件过长，仅显示前 {lineLimit} 行。", $"File truncated to first {lineLimit} lines."), FontSize = 11, Foreground = UiHelpers.SecondaryTextBrush, Margin = new Thickness(0, 6, 0, 6) });

        var frame = new Border
        {
            Background = UiHelpers.SubtleBgBrush,
            BorderBrush = UiHelpers.CardStrokeBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Child = new ScrollViewer
            {
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Content = linesPanel,
            },
        };
        Grid.SetRow(frame, 1);
        root.Children.Add(frame);
        _bodyHost.Children.Add(root);
    }

    private void ShowTextDiff(string unified, string? beforeNote)
    {
        const int lineLimit = 3000;
        var split = new SplitDiff(unified);

        void Render()
        {
            _bodyHost.Children.Clear();
            var root = new Grid { RowSpacing = 6 };
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            var topStack = new StackPanel { Spacing = 6 };
            if (!string.IsNullOrEmpty(beforeNote))
                topStack.Children.Add(new TextBlock { Text = beforeNote, FontSize = 12, Foreground = UiHelpers.SecondaryTextBrush });

            if (unified.Length == 0)
            {
                topStack.Children.Add(new TextBlock { Text = Strings.Get("两个版本的内容相同。", "Both versions are identical."), Foreground = UiHelpers.SecondaryTextBrush });
                root.Children.Add(topStack);
                _bodyHost.Children.Add(root);
                return;
            }

            var bar = new Grid();
            var modePanel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            modePanel.Children.Add(new ToggleButtonLike(Strings.Get("统一", "Unified"), _diffMode == "unified", () =>
            {
                _diffMode = "unified";
                if (_settings is not null) { _settings.TextDiffMode = "unified"; _onSettingsChanged?.Invoke(); }
                Render();
            }).Element);
            modePanel.Children.Add(new ToggleButtonLike(Strings.Get("分栏", "Split"), _diffMode == "split", () =>
            {
                _diffMode = "split";
                if (_settings is not null) { _settings.TextDiffMode = "split"; _onSettingsChanged?.Invoke(); }
                Render();
            }).Element);
            bar.Children.Add(modePanel);

            var stats = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
            stats.Children.Add(new TextBlock { Text = $"+{split.Added}", FontFamily = UiHelpers.MonoFont, FontSize = 12, Foreground = UiHelpers.SuccessBrush });
            stats.Children.Add(new TextBlock { Text = $"−{split.Removed}", FontFamily = UiHelpers.MonoFont, FontSize = 12, Foreground = UiHelpers.DangerBrush });
            bar.Children.Add(stats);
            topStack.Children.Add(bar);
            root.Children.Add(topStack);

            var linesPanel = new StackPanel { Spacing = 0 };
            if (_diffMode == "unified")
            {
                var lines = unified.Replace("\r\n", "\n").Split('\n');
                foreach (var line in lines.Take(lineLimit))
                {
                    var (bg, fg) = line.Length == 0 ? (null, null) : line[0] switch
                    {
                        '+' => (UiHelpers.DiffAddedBgBrush, (Brush?)null),
                        '-' => (UiHelpers.DiffRemovedBgBrush, (Brush?)null),
                        '@' => (UiHelpers.DiffHunkBgBrush, UiHelpers.AccentBrush),
                        '\\' => ((Brush?)null, UiHelpers.SecondaryTextBrush),
                        _ => ((Brush?)null, (Brush?)null),
                    };
                    var border = new Border { Padding = new Thickness(8, 1, 8, 1) };
                    if (bg is not null) border.Background = bg;
                    var tb = new TextBlock { Text = line.Length == 0 ? " " : line, FontFamily = UiHelpers.MonoFont, FontSize = 12, IsTextSelectionEnabled = true };
                    if (fg is not null) tb.Foreground = fg;
                    border.Child = tb;
                    linesPanel.Children.Add(border);
                }
                if (lines.Length > lineLimit)
                    linesPanel.Children.Add(new TextBlock { Text = Strings.Get($"差异过长，仅显示前 {lineLimit} 行。", $"Diff truncated to first {lineLimit} lines."), FontSize = 11, Foreground = UiHelpers.SecondaryTextBrush, Margin = new Thickness(8, 6, 8, 6) });
            }
            else
            {
                foreach (var r in split.Rows.Take(lineLimit))
                {
                    if (r.Kind is SplitDiffRowKind.Hunk or SplitDiffRowKind.Note)
                    {
                        var border = new Border
                        {
                            Background = r.Kind == SplitDiffRowKind.Hunk ? UiHelpers.DiffHunkBgBrush : null,
                            Padding = new Thickness(8, 2, 8, 2),
                            Child = new TextBlock
                            {
                                Text = r.HeaderText ?? "",
                                FontFamily = UiHelpers.MonoFont,
                                FontSize = 12,
                                Foreground = r.Kind == SplitDiffRowKind.Hunk ? UiHelpers.AccentBrush : UiHelpers.SecondaryTextBrush,
                                IsTextSelectionEnabled = true,
                            },
                        };
                        linesPanel.Children.Add(border);
                    }
                    else
                    {
                        var rowGrid = new Grid();
                        rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                        rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1) });
                        rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                        rowGrid.Children.Add(BuildSplitCell(r.Left, isAdded: false));
                        var sep = new Border { Background = UiHelpers.DividerBrush };
                        Grid.SetColumn(sep, 1);
                        rowGrid.Children.Add(sep);
                        var right = BuildSplitCell(r.Right, isAdded: true);
                        Grid.SetColumn(right, 2);
                        rowGrid.Children.Add(right);
                        linesPanel.Children.Add(rowGrid);
                    }
                }
            }

            var scroller = new ScrollViewer
            {
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Content = linesPanel,
            };
            var frame = new Border
            {
                Background = UiHelpers.SubtleBgBrush,
                BorderBrush = UiHelpers.CardStrokeBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Child = scroller,
            };
            Grid.SetRow(frame, 1);
            root.Children.Add(frame);
            _bodyHost.Children.Add(root);
        }

        Render();
    }

    private static Border BuildSplitCell(DiffCell? cell, bool isAdded)
    {
        var grid = new Grid { ColumnSpacing = 8, Padding = new Thickness(6, 1, 6, 1) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(36) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        grid.Children.Add(new TextBlock
        {
            Text = cell is null ? "" : cell.Number.ToString(),
            FontFamily = UiHelpers.MonoFont,
            FontSize = 11,
            Foreground = UiHelpers.TertiaryTextBrush,
            HorizontalAlignment = HorizontalAlignment.Right,
        });

        var code = new TextBlock
        {
            Text = cell is null ? " " : cell.Text,
            FontFamily = UiHelpers.MonoFont,
            FontSize = 12,
            IsTextSelectionEnabled = true,
        };
        Grid.SetColumn(code, 1);
        grid.Children.Add(code);

        Brush? bg = cell is null
            ? UiHelpers.DiffEmptyBgBrush
            : cell.Changed
                ? (isAdded ? UiHelpers.DiffAddedBgBrush : UiHelpers.DiffRemovedBgBrush)
                : null;
        return new Border { Background = bg, Child = grid };
    }

    private sealed class ToggleButtonLike
    {
        public Button Element { get; }
        public ToggleButtonLike(string text, bool active, Action onClick)
        {
            Element = new Button
            {
                Content = text,
                FontSize = 12,
                Padding = new Thickness(10, 3, 10, 3),
                CornerRadius = new CornerRadius(6),
                Background = active ? new SolidColorBrush(Color.FromArgb(40, 0x25, 0x63, 0xEB)) : UiHelpers.SubtleBgBrush,
                BorderBrush = active ? UiHelpers.AccentBrush : UiHelpers.CardStrokeBrush,
                BorderThickness = new Thickness(1),
                Foreground = active ? UiHelpers.AccentBrush : null,
            };
            Element.Click += (_, _) => onClick();
        }
    }
}
