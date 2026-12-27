using CommunityToolkit.Mvvm.ComponentModel;
using YunBox.Core;
using YunBox.Core.Models;
using YunBox.Core.Services;

namespace YunBox.Desktop.ViewModels;

public sealed partial class MainViewModel : ObservableObject, IDisposable
{
    private readonly SettingsStore _settingsStore;
    private readonly InspectionCache _cache;
    private CancellationTokenSource? _inspectCts;
    private CancellationTokenSource? _storageCts;
    private CancellationTokenSource? _copyFeedbackCts;
    private Guid _requestId;
    private Guid _storageRequestId;
    private string? _resultPath;
    private string? _storageReportPath;
    private string? _previewRoot;

    public AppSettings Settings { get; }
    public RecentRepositories Recents { get; }
    public Dictionary<string, InspectionChange?> ChangeIndex { get; private set; } = new(StringComparer.Ordinal);

    [ObservableProperty] private string? _repository;
    [ObservableProperty] private IReadOnlyList<BlockedPush> _blockedPushesList = [];
    [ObservableProperty] private InspectionResult? _result;
    [ObservableProperty] private bool _isShowingCache;
    [ObservableProperty] private IReadOnlyList<FileRow> _rows = [];
    [ObservableProperty] private IReadOnlyList<FileRow> _visibleRows = [];
    [ObservableProperty] private bool _isInspecting;
    [ObservableProperty] private string? _error;
    [ObservableProperty] private DateTimeOffset? _checkedAt;
    [ObservableProperty] private string _query = "";
    [ObservableProperty] private string _kindFilter = "all";
    [ObservableProperty] private bool _onlyExceeded;
    [ObservableProperty] private FileRow? _selectedRow;
    [ObservableProperty] private bool _copiedJson;
    [ObservableProperty] private DoctorReport? _storageReport;
    [ObservableProperty] private bool _isCheckingStorage;
    [ObservableProperty] private string? _storageError;

    public event Action? StateChanged;
    public event Action? FilterChanged;
    public event Action? RepositoryListChanged;
    public event Action? ThemeOrLanguageChanged;

    public MainViewModel(SettingsStore? settingsStore = null, InspectionCache? cache = null)
    {
        _settingsStore = settingsStore ?? SettingsStore.Standard();
        _cache = cache ?? InspectionCache.Standard();
        Settings = _settingsStore.Load();
        Strings.LanguageSetting = Settings.Language;
        Recents = new RecentRepositories(Settings.RecentRepositories, Settings.PinnedRepositories);

        ImportUsedRepositories();
        _cache.Prune(Recents.All);
        RefreshBlockedPushes();
    }

    partial void OnQueryChanged(string value) { UpdateVisibleRows(); FilterChanged?.Invoke(); }
    partial void OnKindFilterChanged(string value) { UpdateVisibleRows(); FilterChanged?.Invoke(); }
    partial void OnOnlyExceededChanged(bool value) { UpdateVisibleRows(); FilterChanged?.Invoke(); }

    public void InitializeStartupRepository(string? cliRepository)
    {
        if (!string.IsNullOrWhiteSpace(cliRepository) && Directory.Exists(cliRepository))
        {
            SelectRepository(cliRepository);
            return;
        }

        var first = Recents.Paths.FirstOrDefault() ?? Recents.Pinned.FirstOrDefault();
        if (first is not null && Directory.Exists(first))
        {
            Repository = first;
            ShowCachedResult(first);
            _ = InspectAsync();
            _ = CheckStorageAsync();
        }
    }

    public bool SelectRepository(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
        {
            Error = Strings.Get("请选择本机的 Git 仓库文件夹。", "Please select a local Git repository folder.");
            return false;
        }

        var root = ToolEnvironment.FindRepositoryRoot(path);
        if (string.Equals(root, Repository, StringComparison.OrdinalIgnoreCase) && (Result is not null || IsInspecting))
            return true;

        Repository = root;
        RemovePreviews();
        foreach (var dropped in Recents.Open(root))
            _cache.Remove(dropped);
        SaveRecents();
        RepositoryListChanged?.Invoke();

        ShowCachedResult(root);
        _ = InspectAsync();
        _ = CheckStorageAsync();
        return true;
    }

    public void RefreshBlockedPushes()
    {
        var latest = BlockedPushes.Recent(BlockedPushes.Load(), DateTimeOffset.Now, Settings.DismissedBlockedPushes);
        if (!latest.SequenceEqual(BlockedPushesList))
        {
            BlockedPushesList = latest;
            RepositoryListChanged?.Invoke();
        }
    }

    public void DismissBlockedPush(string path)
    {
        var now = DateTimeOffset.Now;
        Settings.DismissedBlockedPushes[path] = now;
        var expired = Settings.DismissedBlockedPushes.Where(kv => now - kv.Value > BlockedPushes.MaxAge).Select(kv => kv.Key).ToList();
        foreach (var key in expired) Settings.DismissedBlockedPushes.Remove(key);
        SaveSettings();
        BlockedPushesList = BlockedPushesList.Where(b => !string.Equals(b.Path, path, StringComparison.OrdinalIgnoreCase)).ToList();
        RepositoryListChanged?.Invoke();
    }

    public void ImportUsedRepositories()
    {
        var (paths, latest) = UsedRepositories.Load(since: Settings.UsedRepositoriesImportedAt);
        var changed = false;
        if (latest is not null && latest != Settings.UsedRepositoriesImportedAt)
        {
            Settings.UsedRepositoriesImportedAt = latest;
            changed = true;
        }
        if (paths.Count > 0)
        {
            var dropped = Recents.Merge(paths).ToList();
            if (Repository is not null && dropped.Contains(Repository, StringComparer.OrdinalIgnoreCase))
            {
                dropped.RemoveAll(p => string.Equals(p, Repository, StringComparison.OrdinalIgnoreCase));
                dropped.AddRange(Recents.Open(Repository));
            }
            foreach (var d in dropped) _cache.Remove(d);
            SaveRecents();
            RepositoryListChanged?.Invoke();
            changed = false;
        }
        if (changed) SaveSettings();
    }

    public void Forget(string path)
    {
        Recents.Remove(path);
        _cache.Remove(path);
        SaveRecents();
        RepositoryListChanged?.Invoke();
    }

    public void ClearRecents()
    {
        var toRemove = Recents.Paths.Where(p => !string.Equals(p, Repository, StringComparison.OrdinalIgnoreCase)).ToList();
        foreach (var p in toRemove)
        {
            Recents.Remove(p);
            _cache.Remove(p);
        }
        SaveRecents();
        RepositoryListChanged?.Invoke();
    }

    public void Pin(string path)
    {
        Recents.Pin(path);
        SaveRecents();
        RepositoryListChanged?.Invoke();
    }

    public void Unpin(string path)
    {
        foreach (var dropped in Recents.Unpin(path)) _cache.Remove(dropped);
        SaveRecents();
        RepositoryListChanged?.Invoke();
    }

    public void MovePinnedUp(string path)
    {
        if (Recents.MovePinnedUp(path))
        {
            SaveRecents();
            RepositoryListChanged?.Invoke();
        }
    }

    public void MovePinnedDown(string path)
    {
        if (Recents.MovePinnedDown(path))
        {
            SaveRecents();
            RepositoryListChanged?.Invoke();
        }
    }

    public void SaveSettings()
    {
        Strings.LanguageSetting = Settings.Language;
        _settingsStore.Save(Settings);
    }

    public void NotifyThemeOrLanguageChanged()
    {
        SaveSettings();
        ThemeOrLanguageChanged?.Invoke();
        StateChanged?.Invoke();
    }

    private void SaveRecents()
    {
        Settings.RecentRepositories = [.. Recents.Paths];
        Settings.PinnedRepositories = [.. Recents.Pinned];
        SaveSettings();
    }

    public InspectionClient CreateClient() => InspectionClient.ResolveBundled(Settings.NodePath);

    public ContentReader? CreateContentReader()
    {
        if (Repository is null) return null;
        try { return CreateClient().CreateContentReader(Repository); }
        catch { return new ContentReader(Repository); }
    }

    public string GetPreviewFilePath(string oid, string fileName)
    {
        _previewRoot ??= Path.Combine(Path.GetTempPath(), $"YunBoxPreview-{Guid.NewGuid():N}");
        var folder = Path.Combine(_previewRoot, oid);
        Directory.CreateDirectory(folder);
        return Path.Combine(folder, fileName);
    }

    public InspectionChange? ChangeFor(FileRow row) =>
        ChangeIndex.TryGetValue(row.Id, out var change) ? change : null;

    private void ShowCachedResult(string path)
    {
        CancelInspect();
        Error = null;
        CopiedJson = false;
        var cached = _cache.Load(path);
        if (cached is not null)
        {
            Result = cached.Result;
            ChangeIndex = cached.Result.Report.ChangeIndex();
            Rows = cached.Result.Report.Files;
            CheckedAt = cached.CheckedAt;
            _resultPath = path;
            IsShowingCache = true;
        }
        else
        {
            Result = null;
            ChangeIndex = new(StringComparer.Ordinal);
            Rows = [];
            CheckedAt = null;
            _resultPath = null;
            IsShowingCache = false;
        }
        SelectedRow = null;
        UpdateVisibleRows();
    }

    public async Task InspectAsync()
    {
        if (Repository is null) return;
        _inspectCts?.Cancel();
        var cts = new CancellationTokenSource();
        _inspectCts = cts;
        var id = Guid.NewGuid();
        _requestId = id;
        var repo = Repository;

        if (!string.Equals(_resultPath, repo, StringComparison.OrdinalIgnoreCase))
        {
            Result = null;
            ChangeIndex = new(StringComparer.Ordinal);
            Rows = [];
            SelectedRow = null;
            CheckedAt = null;
            IsShowingCache = false;
            UpdateVisibleRows();
        }

        Error = null;
        CopiedJson = false;
        IsInspecting = true;
        StateChanged?.Invoke();

        try
        {
            var client = CreateClient();
            var limits = BudgetSettings.BuildArguments(Settings);
            var next = await client.InspectAsync(repo, limits, cts.Token);
            if (_requestId != id) return;

            var now = DateTimeOffset.Now;
            var prevId = SelectedRow?.Id;
            Result = next;
            ChangeIndex = next.Report.ChangeIndex();
            Rows = next.Report.Files;
            CheckedAt = now;
            _resultPath = repo;
            IsShowingCache = false;
            UpdateVisibleRows();
            if (prevId is not null)
                SelectedRow = VisibleRows.FirstOrDefault(r => r.Id == prevId);

            try { _cache.Store(next, repo, now); } catch { }
        }
        catch (OperationCanceledException)
        {
            // Superseded or cancelled by user.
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
                IsInspecting = false;
                _inspectCts = null;
                StateChanged?.Invoke();
            }
        }
    }

    public void CancelInspect()
    {
        _requestId = Guid.NewGuid();
        _inspectCts?.Cancel();
        _inspectCts = null;
        IsInspecting = false;
        StateChanged?.Invoke();
    }

    public async Task CheckStorageAsync()
    {
        if (Repository is null) return;
        _storageCts?.Cancel();
        var cts = new CancellationTokenSource();
        _storageCts = cts;
        var id = Guid.NewGuid();
        _storageRequestId = id;
        var repo = Repository;

        if (!string.Equals(_storageReportPath, repo, StringComparison.OrdinalIgnoreCase))
            StorageReport = null;
        StorageError = null;
        IsCheckingStorage = true;
        StateChanged?.Invoke();

        try
        {
            var report = await CreateClient().DoctorAsync(repo, cts.Token);
            if (_storageRequestId != id) return;
            StorageReport = report;
            _storageReportPath = repo;
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            if (_storageRequestId != id) return;
            StorageError = ex.Message;
        }
        finally
        {
            if (_storageRequestId == id)
            {
                IsCheckingStorage = false;
                _storageCts = null;
                StateChanged?.Invoke();
            }
        }
    }

    public string? GetJsonText() =>
        Result is null ? null : System.Text.Encoding.UTF8.GetString(Result.Json);

    public void MarkJsonCopied()
    {
        CopiedJson = true;
        _copyFeedbackCts?.Cancel();
        var cts = new CancellationTokenSource();
        _copyFeedbackCts = cts;
        StateChanged?.Invoke();
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(2), cts.Token);
                CopiedJson = false;
                StateChanged?.Invoke();
            }
            catch { }
        });
    }

    private void UpdateVisibleRows()
    {
        var q = Query.Trim();
        VisibleRows = Rows.Where(r =>
            (KindFilter == "all" || string.Equals(r.Kind.Label(), KindFilter, StringComparison.OrdinalIgnoreCase))
            && (!OnlyExceeded || r.Object.ExceedsFileLimit)
            && r.Matches(q)).ToList();
    }

    public static Dictionary<string, string> ComputeParentLabels(IEnumerable<string> paths)
    {
        var distinct = paths.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var groups = distinct.GroupBy(p => Path.GetFileName(p), StringComparer.OrdinalIgnoreCase);
        var labels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in groups)
        {
            var items = group.ToList();
            if (items.Count <= 1) continue;
            var parents = items.Select(p => Path.GetDirectoryName(p) ?? "").ToList();
            var parentNameCounts = parents.GroupBy(p => Path.GetFileName(p), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < items.Count; i++)
            {
                var parentName = Path.GetFileName(parents[i]);
                labels[items[i]] = parentNameCounts.GetValueOrDefault(parentName) > 1 ? parents[i] : parentName;
            }
        }
        return labels;
    }

    private void RemovePreviews()
    {
        if (_previewRoot is not null && Directory.Exists(_previewRoot))
        {
            try { Directory.Delete(_previewRoot, recursive: true); } catch { }
        }
        _previewRoot = null;
    }

    public void Dispose()
    {
        _inspectCts?.Cancel();
        _storageCts?.Cancel();
        _copyFeedbackCts?.Cancel();
        RemovePreviews();
    }
}
