using CommunityToolkit.Mvvm.ComponentModel;
using YunBox.Core.Models;
using YunBox.Core.Services;

namespace YunBox.Desktop.ViewModels;

public sealed partial class PushHistoryViewModel : ObservableObject
{
    private readonly MainViewModel _main;

    [ObservableProperty] private PushHistoryReport? _report;
    [ObservableProperty] private string? _selectedProject;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string? _error;

    public event Action? StateChanged;

    public PushHistoryViewModel(MainViewModel main)
    {
        _main = main;
    }

    public IReadOnlyList<PushHistoryEntry> FilteredEntries
    {
        get
        {
            var entries = Report?.Entries ?? [];
            if (string.IsNullOrEmpty(SelectedProject)) return entries;
            return entries.Where(e => string.Equals(
                ToolEnvironment.NormalizePath(e.Root),
                ToolEnvironment.NormalizePath(SelectedProject),
                StringComparison.OrdinalIgnoreCase)).ToList();
        }
    }

    public IReadOnlyList<string> Projects
    {
        get
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var list = new List<string>();
            if (_main.Repository is not null && set.Add(_main.Repository)) list.Add(_main.Repository);
            if (Report is not null)
            {
                foreach (var entry in Report.Entries)
                {
                    var norm = ToolEnvironment.NormalizePath(entry.Root);
                    if (set.Add(norm)) list.Add(norm);
                }
            }
            return list;
        }
    }

    public async Task RefreshAsync()
    {
        IsBusy = true;
        Error = null;
        StateChanged?.Invoke();
        try
        {
            Report = await _main.CreateClient().PushHistoryAsync();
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

    public async Task ClearAsync(string? project)
    {
        IsBusy = true;
        Error = null;
        StateChanged?.Invoke();
        try
        {
            Report = await _main.CreateClient().ClearPushHistoryAsync(project);
            _main.RefreshBlockedPushes();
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
