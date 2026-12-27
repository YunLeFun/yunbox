using System.Text.RegularExpressions;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using YunBox.Core;
using YunBox.Core.Models;
using YunBox.Core.Services;
using YunBox.Desktop.ViewModels;

namespace YunBox.Desktop.Views;

public sealed class StorageDialog : ContentDialog
{
    private readonly MainViewModel _vm;
    private readonly StackPanel _body = new() { Spacing = 14 };
    private readonly TextBlock _locationText = new() { FontSize = 12, Foreground = UiHelpers.SecondaryTextBrush, IsTextSelectionEnabled = true };
    private StorageProvider _setupProvider;
    private CommandOutput? _output;
    private bool _running;
    private bool _copiedPrompt;

    private IReadOnlyList<CosBucket> _buckets = [];
    private BucketListingException? _bucketError;
    private bool _loadingBuckets;
    private bool _bucketsLoaded;
    private string _selectedBucket = "__existing__";
    private string _newBucketName = "";
    private string _newBucketRegion = "ap-guangzhou";
    private string _manualRegion = "";
    private string _cosPrefix = "";
    private readonly S3Setup _s3Setup = new();
    private string _cosSecretId = "";
    private string _cosSecretKey = "";
    private string _s3SecretId = "";
    private string _s3SecretKey = "";
    private bool _dialogClosed;

    public StorageDialog(MainViewModel vm, XamlRoot xamlRoot)
    {
        _vm = vm;
        XamlRoot = xamlRoot;
        Title = Strings.Get("存储", "Storage");
        CloseButtonText = Strings.Get("完成", "Done");
        DefaultButton = ContentDialogButton.Close;
        _setupProvider = Strings.IsEnglish ? StorageProvider.S3 : StorageProvider.Cos;

        if (_vm.Repository is not null)
        {
            var initialPrefix = SanitizePrefixName(Path.GetFileName(_vm.Repository));
            _cosPrefix = initialPrefix;
            _s3Setup.Prefix = initialPrefix;
        }

        var root = new Grid { RowSpacing = 12, MinWidth = 560, MaxHeight = 560 };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        var copyAi = UiHelpers.IconTextButton("\uE8C8", Strings.Get("复制给 AI 的接入说明", "Copy AI Prompt"), compact: true);
        copyAi.Click += (_, _) =>
        {
            if (_vm.Repository is null) return;
            try
            {
                var client = _vm.CreateClient();
                var prompt = AIOnboarding.BuildPrompt(_vm.Repository, _vm.StorageReport, _setupProvider, client.NodePath, client.CliPath);
                UiHelpers.CopyToClipboard(prompt);
            }
            catch
            {
                UiHelpers.CopyToClipboard(AIOnboarding.BuildPrompt(_vm.Repository, _vm.StorageReport, _setupProvider));
            }
            _copiedPrompt = true;
            copyAi.Content = Strings.Get("已复制", "Copied");
        };
        actions.Children.Add(copyAi);

        var recheck = UiHelpers.IconTextButton("\uE72C", Strings.Get("重新检查", "Recheck"), compact: true);
        recheck.Click += async (_, _) =>
        {
            _bucketsLoaded = false;
            await _vm.CheckStorageAsync();
            Render();
        };
        actions.Children.Add(recheck);
        root.Children.Add(actions);

        Grid.SetRow(_locationText, 1);
        root.Children.Add(_locationText);

        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _body };
        Grid.SetRow(scroll, 2);
        root.Children.Add(scroll);

        var footer = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        footer.Children.Add(new TextBlock
        {
            Text = Strings.Get("密钥仅保存在本机，仓库内只记录 bucket、地域、前缀。", "Credentials stay local; repo stores only bucket/region/prefix."),
            FontSize = 11,
            Foreground = UiHelpers.SecondaryTextBrush,
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 360,
        });
        var docsLink = new HyperlinkButton
        {
            Content = Strings.Get("接入说明", "Guide"),
            NavigateUri = new Uri((_setupProvider == StorageProvider.S3 ? DocsPage.R2 : DocsPage.QuickStart).Url()),
            FontSize = 12,
        };
        footer.Children.Add(docsLink);
        Grid.SetRow(footer, 3);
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
        _ = LoadInitialAsync();
    }

    private async Task LoadInitialAsync()
    {
        if (_vm.Repository is not null)
        {
            var suggested = await SuggestPrefixAsync(_vm.Repository);
            if (!string.IsNullOrEmpty(suggested))
            {
                _cosPrefix = suggested;
                _s3Setup.Prefix = suggested;
            }
        }
        if (_vm.StorageReport is null && !_vm.IsCheckingStorage)
            await _vm.CheckStorageAsync();
        Render();
        if (_vm.StorageReport?.Mode == "none" && !_bucketsLoaded && _setupProvider == StorageProvider.Cos)
            await LoadBucketsAsync();
    }

    private static string SanitizePrefixName(string name)
    {
        var sanitized = Regex.Replace(name, @"[^A-Za-z0-9_./-]", "-");
        return $"yunbox/{sanitized}";
    }

    private static async Task<string> SuggestPrefixAsync(string repository)
    {
        try
        {
            var env = ToolEnvironment.Build();
            var git = ToolEnvironment.ResolveGitExecutable(env);
            var res = await ProcessRunner.RunAsync(git, ["remote", "get-url", "origin"], repository, env, timeout: TimeSpan.FromSeconds(5));
            if (res.ExitCode == 0)
            {
                var url = System.Text.Encoding.UTF8.GetString(res.Data).Trim();
                var m = Regex.Match(url, @"[/:]([\w.-]+)/([\w.-]+?)(?:\.git)?/?$");
                if (m.Success)
                    return SanitizePrefixName($"{m.Groups[1].Value}/{m.Groups[2].Value}");
            }
        }
        catch { }
        return SanitizePrefixName(Path.GetFileName(repository));
    }

    private void Render()
    {
        _body.Children.Clear();
        var report = _vm.StorageReport;
        _locationText.Text = report is { Mode: "cos", Location: not null }
            ? $"{report.StorageFullName} · {report.Location.Label}"
            : "";

        if (!string.IsNullOrEmpty(_vm.StorageError))
        {
            var err = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            err.Children.Add(UiHelpers.Icon("\uE7BA", 14, UiHelpers.WarningBrush));
            err.Children.Add(new TextBlock { Text = _vm.StorageError, Foreground = UiHelpers.WarningBrush, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true });
            _body.Children.Add(err);
        }

        if (report is not null)
        {
            foreach (var step in report.Steps)
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                var (glyph, brush) = step.Status switch
                {
                    "pass" => ("\uE73E", UiHelpers.SuccessBrush),
                    "warn" => ("\uE7BA", UiHelpers.WarningBrush),
                    "fail" => ("\uE711", UiHelpers.DangerBrush),
                    _ => ("\uE738", UiHelpers.SecondaryTextBrush),
                };
                var icon = UiHelpers.Icon(glyph, 14, brush);
                icon.VerticalAlignment = VerticalAlignment.Top;
                icon.Margin = new Thickness(0, 2, 0, 0);
                row.Children.Add(icon);

                var text = new StackPanel { Spacing = 2 };
                text.Children.Add(new TextBlock { Text = step.Title, FontWeight = FontWeights.SemiBold, FontSize = 13 });
                if (!string.IsNullOrEmpty(step.Detail))
                    text.Children.Add(new TextBlock { Text = step.Detail, FontSize = 12, Foreground = UiHelpers.SecondaryTextBrush, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true });
                if (step.Fixes is not null)
                {
                    foreach (var fix in step.Fixes)
                        text.Children.Add(new TextBlock { Text = fix, FontFamily = UiHelpers.MonoFont, FontSize = 11, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true });
                }
                row.Children.Add(text);
                _body.Children.Add(row);
            }

            if (report.NeedsLogin)
            {
                _body.Children.Add(new Border { Height = 1, Background = UiHelpers.DividerBrush });
                _body.Children.Add(BuildLoginForm(report.Provider ?? StorageProvider.Cos));
            }
            else if (report.Mode == "none")
            {
                _body.Children.Add(new Border { Height = 1, Background = UiHelpers.DividerBrush });
                _body.Children.Add(BuildSetupForm());
            }
            else if (report.Mode == "server")
            {
                _body.Children.Add(new TextBlock
                {
                    Text = Strings.Get(
                        "这个仓库使用 YunBox 服务端（lfs.url）。要改成直连 COS 或 S3 兼容存储，请在终端运行 git yunbox init --force。",
                        "This repo uses a YunBox server (lfs.url). Run `git yunbox init --force` in a terminal to switch to direct storage."),
                    FontSize = 12,
                    Foreground = UiHelpers.SecondaryTextBrush,
                    TextWrapping = TextWrapping.Wrap,
                });
            }
        }
        else if (_vm.IsCheckingStorage)
        {
            _body.Children.Add(new ProgressRing { IsActive = true, Width = 24, Height = 24 });
        }

        if (_output is not null)
        {
            _body.Children.Add(new Border { Height = 1, Background = UiHelpers.DividerBrush });
            _body.Children.Add(UiHelpers.BuildCommandOutputView(_output));
        }

        _ = _copiedPrompt;
    }

    private FrameworkElement BuildLoginForm(StorageProvider provider, Func<Task>? onSaved = null)
    {
        var stack = new StackPanel { Spacing = 8 };
        stack.Children.Add(new TextBlock
        {
            Text = provider == StorageProvider.Cos
                ? Strings.Get("保存腾讯云密钥", "Save Tencent Cloud COS Credentials")
                : Strings.Get("保存 S3 密钥", "Save S3 Credentials"),
            FontWeight = FontWeights.SemiBold,
            FontSize = 14,
        });

        var isCos = provider == StorageProvider.Cos;
        var idBox = new TextBox { Header = isCos ? "SecretId" : "Access Key ID", Text = isCos ? _cosSecretId : _s3SecretId };
        var keyBox = new PasswordBox { Header = isCos ? "SecretKey" : "Secret Access Key", Password = isCos ? _cosSecretKey : _s3SecretKey };
        idBox.TextChanged += (_, _) => { if (isCos) _cosSecretId = idBox.Text; else _s3SecretId = idBox.Text; };
        keyBox.PasswordChanged += (_, _) => { if (isCos) _cosSecretKey = keyBox.Password; else _s3SecretKey = keyBox.Password; };
        stack.Children.Add(idBox);
        stack.Children.Add(keyBox);

        var saveBtn = new Button { Content = Strings.Get("保存", "Save"), HorizontalAlignment = HorizontalAlignment.Right, IsEnabled = !_running };
        saveBtn.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
        saveBtn.Click += async (_, _) =>
        {
            var curId = (isCos ? _cosSecretId : _s3SecretId).Trim();
            var curKey = (isCos ? _cosSecretKey : _s3SecretKey).Trim();
            if (_vm.Repository is null || string.IsNullOrWhiteSpace(curId) || string.IsNullOrWhiteSpace(curKey)) return;
            _running = true;
            saveBtn.IsEnabled = false;
            try
            {
                _output = await _vm.CreateClient().LoginAsync(provider, curId, curKey, _vm.Repository);
                if (_output.Succeeded)
                {
                    if (isCos) _cosSecretKey = ""; else _s3SecretKey = "";
                    await _vm.CheckStorageAsync();
                    if (onSaved is not null) await onSaved();
                }
            }
            catch (Exception ex) { _output = new CommandOutput(-1, ex.Message); }
            finally { _running = false; Render(); }
        };
        stack.Children.Add(saveBtn);
        return stack;
    }

    private FrameworkElement BuildSetupForm()
    {
        var stack = new StackPanel { Spacing = 10 };
        stack.Children.Add(new TextBlock { Text = Strings.Get("接入：把素材直传到自己的存储", "Connect direct object storage"), FontWeight = FontWeights.SemiBold, FontSize = 14 });

        var tabs = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        foreach (var (p, label) in new[]
        {
            (StorageProvider.Cos, Strings.Get("腾讯云 COS", "Tencent Cloud COS")),
            (StorageProvider.S3, Strings.Get("S3 兼容存储（R2、AWS、MinIO）", "S3-compatible (R2, AWS, MinIO)")),
        })
        {
            var btn = new Button
            {
                Content = label,
                IsEnabled = !_running,
                BorderBrush = _setupProvider == p ? UiHelpers.AccentBrush : UiHelpers.CardStrokeBrush,
            };
            btn.Click += async (_, _) =>
            {
                _setupProvider = p;
                Render();
                if (p == StorageProvider.Cos && !_bucketsLoaded) await LoadBucketsAsync();
            };
            tabs.Children.Add(btn);
        }
        stack.Children.Add(tabs);
        stack.Children.Add(_setupProvider == StorageProvider.Cos ? BuildCosSetup() : BuildS3Setup());
        return stack;
    }

    private FrameworkElement BuildCosSetup()
    {
        var stack = new StackPanel { Spacing = 8 };
        if (_loadingBuckets)
        {
            var p = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            p.Children.Add(new ProgressRing { IsActive = true, Width = 16, Height = 16 });
            p.Children.Add(new TextBlock { Text = Strings.Get("正在读取 bucket…", "Loading buckets…"), FontSize = 12, Foreground = UiHelpers.SecondaryTextBrush });
            stack.Children.Add(p);
            return stack;
        }

        if (_bucketError is { NeedsLogin: true })
        {
            stack.Children.Add(new TextBlock { Text = _bucketError.Message, FontSize = 12, Foreground = UiHelpers.SecondaryTextBrush });
            stack.Children.Add(BuildLoginForm(StorageProvider.Cos, LoadBucketsAsync));
            return stack;
        }

        if (_bucketError is not null)
            stack.Children.Add(new TextBlock { Text = _bucketError.Message, FontSize = 12, Foreground = UiHelpers.WarningBrush, TextWrapping = TextWrapping.Wrap });

        var combo = new ComboBox { Header = "Bucket", HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var b in _buckets) combo.Items.Add(new ComboBoxItem { Content = b.ToString(), Tag = b.Name });
        combo.Items.Add(new ComboBoxItem { Content = Strings.Get("填写已有 bucket…", "Existing bucket…"), Tag = "__existing__" });
        combo.Items.Add(new ComboBoxItem { Content = Strings.Get("新建私有 bucket…", "Create private bucket…"), Tag = "__new__" });
        combo.SelectedItem = combo.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (string?)i.Tag == _selectedBucket) ?? combo.Items[0];
        combo.SelectionChanged += (_, _) => { _selectedBucket = (string?)((combo.SelectedItem as ComboBoxItem)?.Tag) ?? "__existing__"; Render(); };
        stack.Children.Add(combo);

        if (_selectedBucket is "__existing__" or "__new__")
        {
            var nameBox = new TextBox { Header = Strings.Get("Bucket 名称（包含 -APPID）", "Bucket name (with -APPID)"), Text = _newBucketName };
            nameBox.TextChanged += (_, _) => _newBucketName = nameBox.Text;
            var regionBox = new TextBox { Header = Strings.Get("地域（例如 ap-guangzhou）", "Region (e.g. ap-guangzhou)"), Text = _selectedBucket == "__new__" ? _newBucketRegion : _manualRegion };
            regionBox.TextChanged += (_, _) => { if (_selectedBucket == "__new__") _newBucketRegion = regionBox.Text; else _manualRegion = regionBox.Text; };
            stack.Children.Add(nameBox);
            stack.Children.Add(regionBox);
        }

        var prefixBox = new TextBox { Header = Strings.Get("目录前缀", "Prefix"), Text = _cosPrefix };
        prefixBox.TextChanged += (_, _) => _cosPrefix = prefixBox.Text;
        stack.Children.Add(prefixBox);

        var connectBtn = new Button { Content = Strings.Get("接入", "Connect"), HorizontalAlignment = HorizontalAlignment.Right, IsEnabled = !_running };
        connectBtn.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
        connectBtn.Click += async (_, _) =>
        {
            if (_vm.Repository is null) return;
            var create = _selectedBucket == "__new__";
            var name = _selectedBucket is "__existing__" or "__new__" ? _newBucketName.Trim() : _selectedBucket;
            var region = _selectedBucket == "__new__" ? _newBucketRegion.Trim()
                : _selectedBucket == "__existing__" ? _manualRegion.Trim()
                : _buckets.FirstOrDefault(b => b.Name == _selectedBucket)?.Region ?? "";
            if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(region)) return;

            _running = true;
            connectBtn.IsEnabled = false;
            try
            {
                _output = await _vm.CreateClient().SetUpCosAsync(_vm.Repository, name, region, _cosPrefix.Trim(), create);
                await _vm.CheckStorageAsync();
            }
            catch (Exception ex) { _output = new CommandOutput(-1, ex.Message); }
            finally { _running = false; Render(); }
        };
        stack.Children.Add(connectBtn);
        return stack;
    }

    private FrameworkElement BuildS3Setup()
    {
        var stack = new StackPanel { Spacing = 8 };
        stack.Children.Add(new TextBlock
        {
            Text = Strings.Get("请先在服务控制台建好私有 bucket，再填写在这里。", "Create a private bucket in your provider console first."),
            FontSize = 12,
            Foreground = UiHelpers.SecondaryTextBrush,
        });

        var svcCombo = new ComboBox { Header = Strings.Get("服务", "Service"), HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var kind in Enum.GetValues<S3ServiceKind>())
            svcCombo.Items.Add(new ComboBoxItem { Content = kind.DisplayName(), Tag = kind });
        svcCombo.SelectedItem = svcCombo.Items.Cast<ComboBoxItem>().First(i => (S3ServiceKind)i.Tag == _s3Setup.Service);
        svcCombo.SelectionChanged += (_, _) => { _s3Setup.Service = (S3ServiceKind)((ComboBoxItem)svcCombo.SelectedItem).Tag; Render(); };
        stack.Children.Add(svcCombo);

        if (_s3Setup.Service == S3ServiceKind.R2)
        {
            var acct = new TextBox { Header = Strings.Get("Cloudflare 账户 ID（32 位十六进制）", "Cloudflare Account ID (32 hex chars)"), Text = _s3Setup.AccountId };
            acct.TextChanged += (_, _) => _s3Setup.AccountId = acct.Text;
            stack.Children.Add(acct);
        }
        else if (_s3Setup.Service is S3ServiceKind.Minio or S3ServiceKind.Custom)
        {
            var ep = new TextBox { Header = Strings.Get("服务地址（不含 bucket）", "Endpoint URL (without bucket)"), Text = _s3Setup.Endpoint, PlaceholderText = "https://minio.example.com" };
            ep.TextChanged += (_, _) => _s3Setup.Endpoint = ep.Text;
            stack.Children.Add(ep);
        }

        if (_s3Setup.Service != S3ServiceKind.R2)
        {
            var reg = new TextBox { Header = Strings.Get("地域（默认 us-east-1）", "Region (default us-east-1)"), Text = _s3Setup.Region };
            reg.TextChanged += (_, _) => _s3Setup.Region = reg.Text;
            stack.Children.Add(reg);
        }

        var bucket = new TextBox { Header = "Bucket", Text = _s3Setup.Bucket };
        bucket.TextChanged += (_, _) => _s3Setup.Bucket = bucket.Text;
        var prefix = new TextBox { Header = Strings.Get("目录前缀", "Prefix"), Text = _s3Setup.Prefix };
        prefix.TextChanged += (_, _) => _s3Setup.Prefix = prefix.Text;
        stack.Children.Add(bucket);
        stack.Children.Add(prefix);

        if (_s3Setup.Service == S3ServiceKind.R2)
            stack.Children.Add(new TextBlock
            {
                Text = Strings.Get("提示：R2 API token 只能限定到 bucket，建议每个项目一个 bucket。", "Note: R2 API tokens are bucket-scoped; one bucket per project is recommended."),
                FontSize = 11,
                Foreground = UiHelpers.WarningBrush,
                TextWrapping = TextWrapping.Wrap,
            });

        var idBox = new TextBox { Header = "Access Key ID（已保存可留空）", Text = _s3SecretId };
        var keyBox = new PasswordBox { Header = "Secret Access Key", Password = _s3SecretKey };
        idBox.TextChanged += (_, _) => _s3SecretId = idBox.Text;
        keyBox.PasswordChanged += (_, _) => _s3SecretKey = keyBox.Password;
        stack.Children.Add(idBox);
        stack.Children.Add(keyBox);

        var connectBtn = new Button { Content = Strings.Get("接入", "Connect"), HorizontalAlignment = HorizontalAlignment.Right, IsEnabled = !_running };
        connectBtn.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
        connectBtn.Click += async (_, _) =>
        {
            if (_vm.Repository is null) return;
            var problem = _s3Setup.Validate();
            if (problem is not null) { _output = new CommandOutput(-1, $"错误：{problem}"); Render(); return; }
            _running = true;
            connectBtn.IsEnabled = false;
            try
            {
                var client = _vm.CreateClient();
                var savedPrefix = "";
                if (!string.IsNullOrWhiteSpace(_s3SecretId))
                {
                    var login = await client.LoginAsync(StorageProvider.S3, _s3SecretId.Trim(), _s3SecretKey.Trim(), _vm.Repository);
                    if (!login.Succeeded) { _output = login; return; }
                    _s3SecretId = "";
                    _s3SecretKey = "";
                    savedPrefix = login.Text.Trim() + "\n";
                }
                var res = await client.SetUpS3Async(_vm.Repository, _s3Setup);
                _output = new CommandOutput(res.ExitCode, savedPrefix + res.Text);
                await _vm.CheckStorageAsync();
            }
            catch (Exception ex) { _output = new CommandOutput(-1, ex.Message); }
            finally { _running = false; Render(); }
        };
        stack.Children.Add(connectBtn);
        return stack;
    }

    private async Task LoadBucketsAsync()
    {
        if (_vm.Repository is null) return;
        _loadingBuckets = true;
        Render();
        try
        {
            _buckets = await _vm.CreateClient().BucketsAsync(_vm.Repository);
            _bucketError = null;
            _selectedBucket = _buckets.Count > 0 ? _buckets[0].Name : "__new__";
        }
        catch (BucketListingException ex)
        {
            _bucketError = ex;
            _selectedBucket = "__existing__";
        }
        catch (Exception ex)
        {
            _bucketError = new BucketListingException("REQUEST_FAILED", ex.Message);
            _selectedBucket = "__existing__";
        }
        finally
        {
            _bucketsLoaded = true;
            _loadingBuckets = false;
            Render();
        }
    }
}
