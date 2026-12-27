using CommunityToolkit.Mvvm.ComponentModel;
using YunBox.Core.Models;
using YunBox.Core.Services;

namespace YunBox.Desktop.ViewModels;

public sealed partial class FreezeViewModel : ObservableObject
{
    public static readonly string HomePath = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    public static readonly string[] EditableScopes = ["local", "shared", "global"];

    private readonly MainViewModel _main;
    private readonly List<string> _extraProjects = [];

    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private bool _isApplying;
    [ObservableProperty] private string? _feedback;
    [ObservableProperty] private string? _editorPath;

    public Dictionary<string, FreezeStatus> Statuses { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> Errors { get; } = new(StringComparer.OrdinalIgnoreCase);

    public event Action? StateChanged;

    public FreezeViewModel(MainViewModel main)
    {
        _main = main;
    }

    public string CurrentPath => _main.Repository ?? HomePath;

    public IReadOnlyList<string> ProjectPaths
    {
        get
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var list = new List<string>();
            if (_main.Repository is not null && seen.Add(_main.Repository)) list.Add(_main.Repository);
            foreach (var p in _main.Recents.All.Concat(_extraProjects))
            {
                if (Directory.Exists(p) && seen.Add(p)) list.Add(p);
            }
            return list;
        }
    }

    public FreezeStatus? CurrentStatus => Statuses.GetValueOrDefault(CurrentPath);
    public string? CurrentError => Errors.GetValueOrDefault(CurrentPath);
    public bool IsFrozen => CurrentStatus?.Check.IsFrozen == true;
    public FreezePause? GlobalPause => CurrentStatus?.PauseIn("global");
    public IReadOnlyList<FreezeWindow> MachineWindows => CurrentStatus?.MachineWindows ?? [];
    public string? GlobalMessage => CurrentStatus?.MessageIn("global");

    public void AddExtraProject(string path)
    {
        var root = ToolEnvironment.FindRepositoryRoot(path);
        if (!_extraProjects.Contains(root, StringComparer.OrdinalIgnoreCase))
            _extraProjects.Add(root);
        _ = RefreshAsync([root]);
    }

    public async Task RefreshAllAsync()
    {
        var targets = new List<string> { CurrentPath };
        targets.AddRange(ProjectPaths);
        await RefreshAsync(targets.Distinct(StringComparer.OrdinalIgnoreCase).ToList());
    }

    public async Task RefreshAsync(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0) return;
        IsLoading = true;
        StateChanged?.Invoke();
        try
        {
            var client = _main.CreateClient();
            foreach (var path in paths)
            {
                try
                {
                    var status = await client.FreezeStatusAsync(path);
                    Statuses[path] = status;
                    Errors.Remove(path);
                }
                catch (Exception ex)
                {
                    Statuses.Remove(path);
                    Errors[path] = ex.Message;
                }
            }
        }
        catch (Exception ex)
        {
            foreach (var path in paths)
            {
                Statuses.Remove(path);
                Errors[path] = ex.Message;
            }
        }
        finally
        {
            IsLoading = false;
            StateChanged?.Invoke();
        }
    }

    public Task ApplyPresetAsync(FreezePreset preset, string scope, string path) =>
        RunMutationAsync(path, scope, c => c.SetFreezeAsync(path, [preset.Rules], scope, null, null));

    public Task ApplyRulesAsync(IReadOnlyList<string> rules, string scope, string? message, string? timeZone, string path) =>
        RunMutationAsync(path, scope, c => c.SetFreezeAsync(path, rules, scope, message, timeZone));

    public Task ClearAsync(string scope, string path) =>
        RunMutationAsync(path, scope, c => c.ClearFreezeAsync(path, scope));

    public Task PauseAsync(string scope, FreezePauseOption option, string path) =>
        RunMutationAsync(path, scope, c => c.PauseFreezeAsync(path, scope, option));

    public Task ResumeAsync(string scope, string path) =>
        RunMutationAsync(path, scope, c => c.ResumeFreezeAsync(path, scope));

    public Task InstallHookAsync(string path) =>
        RunMutationAsync(path, "local", c => c.InstallHookAsync(path));

    private async Task RunMutationAsync(string path, string scope, Func<InspectionClient, Task<CommandOutput>> op)
    {
        IsApplying = true;
        Feedback = null;
        StateChanged?.Invoke();
        try
        {
            var result = await op(_main.CreateClient());
            if (!result.Succeeded)
                Feedback = result.Text.Trim();
            var refreshList = scope == "global"
                ? ProjectPaths.Append(CurrentPath).Append(HomePath).Distinct(StringComparer.OrdinalIgnoreCase).ToList()
                : new List<string> { path };
            await RefreshAsync(refreshList);
        }
        catch (Exception ex)
        {
            Feedback = ex.Message;
        }
        finally
        {
            IsApplying = false;
            StateChanged?.Invoke();
        }
    }
}
