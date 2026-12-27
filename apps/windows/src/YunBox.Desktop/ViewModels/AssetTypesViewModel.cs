using CommunityToolkit.Mvvm.ComponentModel;
using YunBox.Core.Models;
using YunBox.Core.Services;

namespace YunBox.Desktop.ViewModels;

public sealed partial class AssetTypesViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private string? _loadedPath;
    private Guid _requestId;

    [ObservableProperty] private AssetTypesReport? _report;
    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private bool _isApplying;
    [ObservableProperty] private string? _error;
    [ObservableProperty] private CommandOutput? _output;

    public event Action? StateChanged;

    public AssetTypesViewModel(MainViewModel main)
    {
        _main = main;
    }

    public async Task RefreshAsync()
    {
        var repo = _main.Repository;
        if (repo is null)
        {
            Report = null;
            Error = null;
            Output = null;
            _loadedPath = null;
            StateChanged?.Invoke();
            return;
        }

        var id = Guid.NewGuid();
        _requestId = id;
        if (!string.Equals(_loadedPath, repo, StringComparison.OrdinalIgnoreCase))
        {
            Report = null;
            Output = null;
        }
        Error = null;
        IsLoading = true;
        StateChanged?.Invoke();

        try
        {
            var next = await _main.CreateClient().AssetTypesAsync(repo);
            if (_requestId != id) return;
            Report = next;
            _loadedPath = repo;
        }
        catch (Exception ex)
        {
            if (_requestId != id) return;
            Error = ex.Message;
        }
        finally
        {
            if (_requestId == id)
            {
                IsLoading = false;
                StateChanged?.Invoke();
            }
        }
    }

    public async Task AddAsync(IReadOnlyList<string> ids, bool renormalize = false)
    {
        var repo = _main.Repository;
        if (repo is null || ids.Count == 0) return;
        IsApplying = true;
        Error = null;
        StateChanged?.Invoke();
        try
        {
            Output = await _main.CreateClient().AddAssetTypesAsync(repo, ids, renormalize);
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            Output = new CommandOutput(-1, ex.Message);
        }
        finally
        {
            IsApplying = false;
            StateChanged?.Invoke();
        }
    }

    public async Task RemoveAsync(IReadOnlyList<string> ids)
    {
        var repo = _main.Repository;
        if (repo is null || ids.Count == 0) return;
        IsApplying = true;
        Error = null;
        StateChanged?.Invoke();
        try
        {
            Output = await _main.CreateClient().RemoveAssetTypesAsync(repo, ids);
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            Output = new CommandOutput(-1, ex.Message);
        }
        finally
        {
            IsApplying = false;
            StateChanged?.Invoke();
        }
    }
}
