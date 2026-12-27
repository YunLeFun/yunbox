using CommunityToolkit.Mvvm.ComponentModel;
using YunBox.Core.Models;
using YunBox.Core.Services;

namespace YunBox.Desktop.ViewModels;

public enum HookActionKind
{
    Install,
    Repair,
    Restore,
    ClearMissing,
    RemoveGlobal,
}

public sealed partial class OnboardingViewModel : ObservableObject
{
    private readonly MainViewModel _main;

    [ObservableProperty] private HookStatus? _status;
    [ObservableProperty] private HookCoverage _coverage = new(0, 0, 0, 0, 0);
    [ObservableProperty] private IReadOnlyList<string> _attentionPaths = [];
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private bool _isScanning;
    [ObservableProperty] private string? _error;
    [ObservableProperty] private bool _confirm = true;
    [ObservableProperty] private bool _confirmAlways;
    [ObservableProperty] private bool _globally;

    public event Action? StateChanged;

    public OnboardingViewModel(MainViewModel main)
    {
        _main = main;
    }

    public async Task RefreshAsync(bool updateOptions = true)
    {
        IsBusy = true;
        Error = null;
        StateChanged?.Invoke();

        var dir = _main.Repository ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        try
        {
            var client = _main.CreateClient();
            Status = await client.HookStatusAsync(dir);
            if (updateOptions && Status is not null)
            {
                if (Status.IsProtected)
                {
                    Confirm = Status.Confirm;
                    ConfirmAlways = Status.ConfirmAlways == true;
                }
                Globally = Status.GlobalInstalled;
            }
            _ = ScanCoverageAsync(client);
        }
        catch (Exception ex)
        {
            Error = ex.Message;
        }
        finally
        {
            IsBusy = false;
            StateChanged?.Invoke();
        }
    }

    private async Task ScanCoverageAsync(InspectionClient client)
    {
        IsScanning = true;
        StateChanged?.Invoke();
        var statuses = new List<HookStatus>();
        var unavailable = 0;
        var attention = new List<string>();
        try
        {
            foreach (var path in _main.Recents.All)
            {
                if (!Directory.Exists(path))
                {
                    unavailable++;
                    attention.Add(path);
                    continue;
                }
                try
                {
                    var st = await client.HookStatusAsync(path);
                    statuses.Add(st);
                    if (!st.IsProtected) attention.Add(path);
                }
                catch
                {
                    unavailable++;
                    attention.Add(path);
                }
            }
            Coverage = HookCoverage.Compute(statuses, unavailable);
            AttentionPaths = attention;
        }
        finally
        {
            IsScanning = false;
            StateChanged?.Invoke();
        }
    }

    public async Task ExecuteActionAsync(HookActionKind action)
    {
        var dir = _main.Repository ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        IsBusy = true;
        Error = null;
        StateChanged?.Invoke();
        try
        {
            var client = _main.CreateClient();
            CommandOutput output;
            switch (action)
            {
                case HookActionKind.Install:
                    output = await client.InstallHookAsync(dir, Globally, Confirm, Status?.NeedsCompatibility == true && !Globally, ConfirmAlways);
                    if (output.Succeeded && Globally && Status is { Repository: true } st &&
                        (st.Scope is "repository" or "local" || st.NeedsCompatibility || st.IsOverridden))
                    {
                        output = st.IsOverridden
                            ? await client.RepairHookAsync(dir, Confirm, ConfirmAlways)
                            : await client.InstallHookAsync(dir, globally: false, Confirm, compatible: st.NeedsCompatibility, ConfirmAlways);
                    }
                    break;
                case HookActionKind.Repair:
                    output = await client.RepairHookAsync(dir, Confirm, ConfirmAlways);
                    break;
                case HookActionKind.Restore:
                    output = await client.UninstallHookAsync(dir);
                    break;
                case HookActionKind.ClearMissing:
                    output = await client.ClearMissingHookAsync(dir);
                    break;
                case HookActionKind.RemoveGlobal:
                    output = await client.UninstallGlobalHookAsync(dir);
                    break;
                default:
                    output = new CommandOutput(0, "");
                    break;
            }
            string? actionError = !output.Succeeded ? output.Text.Trim() : null;
            await RefreshAsync(updateOptions: false);
            if (!string.IsNullOrEmpty(actionError))
                Error = actionError;
        }
        catch (Exception ex)
        {
            Error = ex.Message;
        }
        finally
        {
            IsBusy = false;
            StateChanged?.Invoke();
        }
    }
}
