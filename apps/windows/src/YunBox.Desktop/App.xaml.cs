using System.Text;
using System.Text.Json;
using Microsoft.UI.Xaml;
using YunBox.Core;
using YunBox.Core.Models;
using YunBox.Core.Services;
using YunBox.Desktop.Native;
using YunBox.Desktop.ViewModels;
using YunBox.Desktop.Views;

namespace YunBox.Desktop;

public partial class App : Application
{
    private MainWindow? _mainWindow;
    private ConfirmPushWindow? _confirmWindow;
    private MainViewModel? _mainVm;
    private TrayIconManager? _tray;
    private SingleInstanceService? _singleInstance;

    public App()
    {
        InitializeComponent();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        var cmdArgs = Environment.GetCommandLineArgs();
        if (cmdArgs.Contains("--confirm", StringComparer.OrdinalIgnoreCase))
        {
            LaunchConfirmDialog();
            return;
        }

        string? cliRepo = null;
        var repoIdx = Array.FindIndex(cmdArgs, a => string.Equals(a, "--repository", StringComparison.OrdinalIgnoreCase));
        if (repoIdx >= 0 && repoIdx + 1 < cmdArgs.Length)
            cliRepo = cmdArgs[repoIdx + 1];

        _singleInstance = new SingleInstanceService();
        if (!_singleInstance.TryAcquireOrForward(cliRepo))
        {
            Exit();
            return;
        }

        _mainVm = new MainViewModel();
        var typesVm = new AssetTypesViewModel(_mainVm);
        var freezeVm = new FreezeViewModel(_mainVm);
        _tray = new TrayIconManager();

        _mainWindow = new MainWindow(_mainVm, typesVm, freezeVm, _tray);
        _mainWindow.Closed += (_, _) =>
        {
            _tray?.Dispose();
            _singleInstance?.Dispose();
            _mainVm?.Dispose();
        };

        _singleInstance.StartListening(repo =>
        {
            _mainWindow.DispatcherQueue.TryEnqueue(() =>
            {
                if (!string.IsNullOrWhiteSpace(repo))
                    _mainWindow.SelectRepository(repo);
                WindowBackdropHelper.BringToForeground(_mainWindow);
            });
        });

        _mainWindow.Activate();
        _mainVm.InitializeStartupRepository(cliRepo);
        if (_mainVm.Repository is not null)
        {
            _ = typesVm.RefreshAsync();
            _ = freezeVm.RefreshAllAsync();
        }
    }

    private void LaunchConfirmDialog()
    {
        try
        {
            var settings = SettingsStore.Standard().Load();
            Strings.LanguageSetting = settings.Language;

            using var ms = new MemoryStream();
            Console.OpenStandardInput().CopyTo(ms);
            var json = Encoding.UTF8.GetString(ms.ToArray());
            var payload = JsonSerializer.Deserialize<ConfirmDialogPayload>(json, JsonDefaults.Options);
            if (payload is null)
            {
                Exit();
                return;
            }

            _confirmWindow = new ConfirmPushWindow(payload, settings.Theme);
            _confirmWindow.Activate();
        }
        catch
        {
            Exit();
        }
    }
}
