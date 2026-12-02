using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Skua.Core.Interfaces;
using Skua.Core.Interfaces.Services;
using Skua.Core.Messaging;
using Skua.Core.Models;
using Skua.Core.Models.GitHub;
using Skua.Core.Models.Scripts;
using Skua.Core.Utils;
using Skua.Shared.Avalonia.Services.Scripts;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Skua.Shared.Avalonia.ViewModels.ScriptRepo;

public partial class ScriptRepoViewModel : BotControlViewModelBase
{
    public ScriptRepoViewModel(
        IGetScriptsService getScripts,
        IProcessService processService,
        ICustomScriptService customScripts,
        ISettingsService settingsService,
        IFileDialogService fileDialogService,
        IDialogService dialogService,
        IDispatcherService dispatcher,
        IScriptManager? scriptManager = null,
        IMessenger? messenger = null)
        : base("Search Scripts", 969, 500)
    {
        _getScriptsService = getScripts;
        _processService = processService;
        _fileDialogService = fileDialogService;
        _dialogService = dialogService;
        _dispatcher = dispatcher;
        _scriptManager = scriptManager;
        _messenger = messenger ?? StrongReferenceMessenger.Default;
        _catalogIndex = new ScriptCatalogIndex(settingsService, customScripts);
        OpenScriptFolderCommand = new RelayCommand(_processService.OpenVSC);
    }

    private readonly IMessenger _messenger;
    private readonly IDispatcherService _dispatcher;
    private bool _isLoadingInitial;
    private bool _refreshRunning;
    private bool _refreshDirty;
    private int _busyOperations;

    private void EnterBusy()
    {
        if (Interlocked.Increment(ref _busyOperations) == 1)
            IsBusy = true;
    }

    private void ExitBusy()
    {
        if (Interlocked.Decrement(ref _busyOperations) <= 0)
        {
            Volatile.Write(ref _busyOperations, 0);
            IsBusy = false;
        }
    }

    protected override void OnActivated()
    {
        _getScriptsService.PropertyChanged -= GetScriptsService_PropertyChanged;
        _getScriptsService.PropertyChanged += GetScriptsService_PropertyChanged;
        if (!_messenger.IsRegistered<ScriptStartedMessage, int>(this, (int)MessageChannels.ScriptStatus))
            _messenger.Register<ScriptRepoViewModel, ScriptStartedMessage, int>(this, (int)MessageChannels.ScriptStatus, (r, _) => r.OnScriptStarted());

        if (IsBusy || IsAnyTaskRunning())
            return;

        if (_scripts.Count == 0 || _getScriptsService.Scripts.Count == 0)
        {
            _ = LoadInitialScripts();
        }
        else
        {
            _ = RefreshScriptsList();
        }
    }

    private async Task LoadInitialScripts()
    {
        if (_isLoadingInitial) return;
        _isLoadingInitial = true;
        IsLoadingScripts = true;
        EnterBusy();
        try
        {
            Progress<string> progress = new(ProgressHandler);
            await _getScriptsService.GetScriptsAsync(progress, default);
        }
        catch (Exception ex)
        {
            ProgressReportMessage = $"Failed to load scripts: {ex.Message}";
        }
        finally
        {
            ExitBusy();
            _isLoadingInitial = false;
        }
        await RefreshScriptsList();
    }

    protected override void OnDeactivated()
    {
        _getScriptsService.PropertyChanged -= GetScriptsService_PropertyChanged;
        _messenger.Unregister<ScriptStartedMessage, int>(this, (int)MessageChannels.ScriptStatus);

        CancellationTokenSource? searchCts = Interlocked.Exchange(ref _searchCts, null);
        try { searchCts?.Cancel(); } catch { }
        try { searchCts?.Dispose(); } catch { }

        CancellationTokenSource? datesCts = Interlocked.Exchange(ref _updateDatesCts, null);
        try { datesCts?.Cancel(); } catch { }
        try { datesCts?.Dispose(); } catch { }

        base.OnDeactivated();
    }

    private void GetScriptsService_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(IGetScriptsService.Scripts) && !_isLoadingInitial)
        {
            _ = RefreshScriptsList();
        }
    }

    private readonly IGetScriptsService _getScriptsService;
    private readonly IProcessService _processService;
    private readonly IFileDialogService _fileDialogService;
    private readonly IDialogService _dialogService;
    private readonly IScriptManager? _scriptManager;
    private readonly ScriptCatalogIndex _catalogIndex;

    [ObservableProperty]
    private bool _isManagerMode;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ScriptQuantity), nameof(PinnedQuantity))]
    private RangedObservableCollection<ScriptInfoViewModel> _scripts = new();

    [ObservableProperty]
    private RangedObservableCollection<ScriptInfoViewModel> _filteredScripts = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanDownloadSelected))]
    private ScriptInfoViewModel? _selectedItem;

    public bool CanDownloadSelected => SelectedItem is { Downloaded: false };

    [ObservableProperty]
    private int _downloadedQuantity;

    [ObservableProperty]
    private int _outdatedQuantity;

    private int _countsVersion;
    private int _messageId;

    [ObservableProperty]
    private string _searchText = string.Empty;

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    private string _progressReportMessage = string.Empty;

    [ObservableProperty]
    private bool _isLoadingScripts;

    [ObservableProperty]
    private string _sortBy = SortByName;

    [ObservableProperty]
    private bool _sortDescending = false;

    [ObservableProperty]
    private string _filterBy = "All";

    public List<string> SearchScopes { get; } = new() { "All", "Name", "Tag", "Description", "File" };

    [ObservableProperty]
    private string _searchScope = "All";

    partial void OnSearchScopeChanged(string value) => ApplySearchFilter();

    public List<string> FilterOptions { get; } = new()
    {
        "All", "Pinned", "Army", "Classes", "Dailies", "Evil", "Farm", "Good", "Legion", "Local", "Nation", "Other", "Rep", "Seasonal", "Story", "Ultras"
    };

    public int ScriptQuantity => _scripts.Count;
    public int PinnedQuantity => _scripts.Count(s => s.IsPinned);
    public bool ShowStartButton => !IsManagerMode;
    public IRelayCommand OpenScriptFolderCommand { get; }

    private const string SortByName = "Name";
    private const string SortByDate = "Date Created";

    private bool IsSortedByDate => SortBy == SortByDate;

    public string SortDirectionText => IsSortedByDate
        ? (SortDescending ? "Newest first" : "Oldest first")
        : (SortDescending ? "Name Z to A" : "Name A to Z");
    public Skua.Shared.Avalonia.Controls.Icons.CodiconKind SortDirectionIcon => IsSortedByDate
        ? Skua.Shared.Avalonia.Controls.Icons.CodiconKind.Clockface
        : (SortDescending
            ? Skua.Shared.Avalonia.Controls.Icons.CodiconKind.ArrowDown
            : Skua.Shared.Avalonia.Controls.Icons.CodiconKind.ArrowUp);

    public bool IsSortReversed => IsSortedByDate ? !SortDescending : SortDescending;

    [RelayCommand]
    private void CycleSort()
    {
        if (IsSortedByDate)
        {
            if (SortDescending)
                SortDescending = false;
            else
                SortBy = SortByName;
        }
        else if (SortDescending)
        {
            SortBy = SortByDate;
        }
        else
        {
            SortDescending = true;
        }
    }

    [RelayCommand]
    private void ClearSearch()
    {
        SearchText = string.Empty;
        SearchScope = "All";
        FilterBy = "All";
    }

    private CancellationTokenSource? _searchCts;

    partial void OnIsManagerModeChanged(bool value) => OnPropertyChanged(nameof(ShowStartButton));
    
    partial void OnSearchTextChanged(string value)
    {
        CancellationTokenSource nextCts = new();
        CancellationTokenSource? previous = Interlocked.Exchange(ref _searchCts, nextCts);
        try { previous?.Cancel(); } catch { }
        CancellationToken token = nextCts.Token;
        ScriptInfoViewModel[] snapshot = _scripts.ToArray();
        string scope = SearchScope;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(100, token);
                if (token.IsCancellationRequested) return;

                List<ScriptInfoViewModel> matches = ScriptCatalogIndex.FilterMatches(snapshot, value, scope);
                if (token.IsCancellationRequested) return;

                _dispatcher.Invoke(() =>
                {
                    if (!token.IsCancellationRequested)
                    {
                        FilteredScripts.ReplaceRange(matches);
                        if (SelectedItem != null && !matches.Contains(SelectedItem))
                            SelectedItem = null;
                    }
                });
            }
            catch (OperationCanceledException) { }
            finally
            {
                Interlocked.CompareExchange(ref _searchCts, null, nextCts);
                nextCts.Dispose();
            }
        });
    }

    partial void OnSortByChanged(string value)
    {
        OnSortOrderChanged();
    }

    partial void OnSortDescendingChanged(bool value)
    {
        OnSortOrderChanged();
    }

    private void OnSortOrderChanged()
    {
        OnPropertyChanged(nameof(SortDirectionText));
        OnPropertyChanged(nameof(SortDirectionIcon));
        OnPropertyChanged(nameof(IsSortReversed));
        ApplySort();
    }

    partial void OnFilterByChanged(string value)
    {
        _ = RefreshScriptsList();
    }

    private void ApplySort()
    {
        if (_scripts.Count == 0) return;

        List<ScriptInfoViewModel> sorted = _scripts.ToList();
        sorted.Sort(CurrentSortOrder());

        _scripts.ReplaceRange(sorted);
        ApplySearchFilter();
    }

    private Comparison<ScriptInfoViewModel> CurrentSortOrder()
    {
        bool byDate = IsSortedByDate;
        bool descending = SortDescending;
        return (a, b) => ScriptCatalogIndex.CompareScripts(a, b, byDate, descending);
    }

    [RelayCommand]
    private async Task TogglePin(ScriptInfoViewModel? script = null)
    {
        ScriptInfoViewModel? target = script ?? SelectedItem;
        if (target is null)
            return;

        target.IsPinned = !target.IsPinned;
        _catalogIndex.SetPinned(target.ScriptKey, target.IsPinned);

        OnPropertyChanged(nameof(PinnedQuantity));

        if (string.Equals(FilterBy, "Pinned", StringComparison.OrdinalIgnoreCase))
            await RefreshScriptsList();
        else
            ApplySort();
    }

    [RelayCommand]
    private async Task AddCustomFolder()
    {
        string? folder = await _fileDialogService.OpenFolderAsync(ClientFileSources.SkuaScriptsDIR);
        if (!string.IsNullOrEmpty(folder))
        {
            _catalogIndex.SetCustomFolder(folder);
            _filterBy = "Local";
            OnPropertyChanged(nameof(FilterBy));
            await RefreshScriptsList();
        }
    }

    [RelayCommand]
    private async Task ClearCustomFolder()
    {
        _catalogIndex.SetCustomFolder(string.Empty);
        await RefreshScriptsList();
    }

    [RelayCommand]
    private async Task LoadLocalScript()
    {
        string? path = _fileDialogService.OpenFile(ClientFileSources.SkuaScriptsDIR, "Skua Scripts (*.cs)|*.cs");
        if (!string.IsNullOrEmpty(path))
        {
            _catalogIndex.AddCustomScriptFile(path);
            _filterBy = "Local";
            OnPropertyChanged(nameof(FilterBy));
            await RefreshScriptsList();

            _messenger.Send<LoadScriptMessage, int>(new(path), (int)MessageChannels.ScriptStatus);
        }
    }

    [RelayCommand]
    private void OpenScript(ScriptInfoViewModel? script = null)
    {
        ScriptInfoViewModel? target = script ?? SelectedItem;
        if (target is null || !target.Downloaded)
            return;

        _processService.OpenVSC(target.LocalFile);
    }

    [RelayCommand]
    private async Task RefreshScripts(CancellationToken token)
    {
        EnterBusy();
        try
        {
            await Task.Run(async () =>
            {
                Progress<string> progress = new(ProgressHandler);
                await _getScriptsService.RefreshScriptsAsync(progress, token);
            }, token);
        }
        catch (OperationCanceledException)
        {
            ProgressReportMessage = "Refresh cancelled.";
        }
        catch (Exception ex)
        {
            ProgressReportMessage = $"Refresh failed: {ex.Message}";
        }
        finally
        {
            ExitBusy();
        }
        await RefreshScriptsList();
    }

    private CancellationTokenSource? _updateDatesCts;

    private bool IsAnyTaskRunning()
    {
        return (_updateDatesCts != null && !_updateDatesCts.IsCancellationRequested) ||
               UpdateDatesCommand.IsRunning ||
               RefreshScriptsCommand.IsRunning ||
               DownloadAllCommand.IsRunning ||
               UpdateAllCommand.IsRunning;
    }

    [RelayCommand]
    private async Task UpdateDates(CancellationToken token)
    {
        if (IsBusy)
            return;

        _updateDatesCts?.Cancel();
        _updateDatesCts?.Dispose();
        _updateDatesCts = CancellationTokenSource.CreateLinkedTokenSource(token);
        var linkedToken = _updateDatesCts.Token;

        EnterBusy();
        try
        {
            Progress<string> progress = new(s => ProgressReportMessage = s);
            await Task.Run(async () =>
            {
                await _getScriptsService.UpdateScriptDatesAsync(progress, linkedToken);
            }, linkedToken);
        }
        catch (OperationCanceledException)
        {
            ProgressReportMessage = "Update dates cancelled.";
        }
        catch (Exception ex)
        {
            ProgressReportMessage = $"Error: {ex.Message}";
        }
        finally
        {
            _updateDatesCts?.Dispose();
            _updateDatesCts = null;
            ExitBusy();
        }
        await RefreshScriptsList();
    }

    private async Task RefreshScriptsList()
    {
        if (_refreshRunning)
        {
            _refreshDirty = true;
            return;
        }

        _refreshRunning = true;
        IsLoadingScripts = true;
        try
        {
            do
            {
                _refreshDirty = false;
                string filterBy = FilterBy;
                bool sortByDate = IsSortedByDate;
                string sortBy = SortBy;
                bool sortDescending = SortDescending;

                List<ScriptInfoViewModel> scriptViewModels = await Task.Run(() =>
                    _catalogIndex.BuildCatalog(_getScriptsService?.Scripts, filterBy, sortByDate, sortDescending));

                if (sortBy != SortBy || sortDescending != SortDescending)
                    scriptViewModels.Sort(CurrentSortOrder());

                _scripts.ReplaceRange(scriptViewModels);

                ApplySearchFilter();
                OnPropertyChanged(nameof(Scripts));
                OnPropertyChanged(nameof(ScriptQuantity));
                OnPropertyChanged(nameof(PinnedQuantity));
            }
            while (_refreshDirty);
        }
        finally
        {
            _refreshRunning = false;
            IsLoadingScripts = _isLoadingInitial;
        }

        await UpdateCountsAsync();
    }

    private async Task UpdateCountsAsync()
    {
        int version = Interlocked.Increment(ref _countsVersion);
        List<ScriptInfo> scripts = _getScriptsService.Scripts.ToList();
        (int downloaded, int outdated) = await Task.Run(() => (scripts.Count(s => s.Downloaded), scripts.Count(s => s.Outdated)));

        if (version != Volatile.Read(ref _countsVersion))
            return;

        DownloadedQuantity = downloaded;
        OutdatedQuantity = outdated;
    }

    private void OnScriptStarted()
    {
        string? path = _scriptManager?.LoadedScript;
        if (_scriptManager is null || !_scriptManager.ScriptRunning || string.IsNullOrEmpty(path))
            return;

        string fullPath = Path.GetFullPath(path);
        string name = _getScriptsService.Scripts
            .FirstOrDefault(s => string.Equals(Path.GetFullPath(s.LocalFile), fullPath, StringComparison.OrdinalIgnoreCase))?.Name
            ?? Path.GetFileNameWithoutExtension(path);
        ProgressHandler($"Started {name}");
    }

    public void ProgressHandler(string message)
    {
        int id = Interlocked.Increment(ref _messageId);
        _dispatcher.Invoke(() => ProgressReportMessage = message);
        _ = Task.Delay(3000).ContinueWith(_ =>
        {
            _dispatcher.Invoke(() =>
            {
                if (Volatile.Read(ref _messageId) == id && ProgressReportMessage == message)
                    ProgressReportMessage = string.Empty;
            });
        }, TaskScheduler.Default);
    }

    [RelayCommand(IncludeCancelCommand = true)]
    private async Task Delete(ScriptInfoViewModel? script = null, CancellationToken token = default)
    {
        ScriptInfoViewModel? target = script ?? SelectedItem;
        if (target is null)
            return;

        EnterBusy();
        try
        {
            if (target.Info.Tags.Contains("Local"))
            {
                if (target.Info.Tags.Contains("Single"))
                {
                    DialogResult? result = _dialogService.ShowMessageBox(
                        $"Do you want to permanently delete {target.FileName} from your computer, or just remove it from the Custom Scripts list?",
                        "Remove Custom Script", "Cancel", "Remove from List", "Delete File");

                    if (result == null || result.Text == "Cancel" || string.IsNullOrEmpty(result.Text))
                        return;

                    if (result.Text == "Delete File")
                    {
                        token.ThrowIfCancellationRequested();
                        await _getScriptsService.DeleteScriptAsync(target.Info);
                    }

                    _catalogIndex.RemoveCustomScriptFile(target.Info.FilePath);
                }
                else
                {
                    DialogResult? result = _dialogService.ShowMessageBox(
                        $"This script is inside your Custom Scripts Folder.\r\nDo you want to permanently delete {target.FileName} from your computer?",
                        "Delete Local Script", "No", "Yes");

                    if (result != null && result.Text == "Yes")
                    {
                        token.ThrowIfCancellationRequested();
                        await _getScriptsService.DeleteScriptAsync(target.Info);
                    }
                    else
                        return;
                }

                target.Downloaded = false;
                await RefreshScriptsList();
                return;
            }

            DialogResult? repoResult = _dialogService.ShowMessageBox(
                $"Are you sure you want to delete {target.FileName} from your downloaded scripts?",
                "Delete Script", "No", "Yes");

            if (repoResult == null || repoResult.Text != "Yes")
                return;

            token.ThrowIfCancellationRequested();
            ProgressReportMessage = $"Deleting {target.FileName}.";
            await _getScriptsService.DeleteScriptAsync(target.Info);
            ProgressReportMessage = $"Deleted {target.FileName}.";
            target.Downloaded = false;
            target.LocalSize = 0;
            target.Info.CachedDownloaded = false;
            target.Info.CachedLocalSize = 0;
            OnPropertyChanged(nameof(ScriptQuantity));
            await UpdateCountsAsync();
        }
        catch (OperationCanceledException)
        {
            ProgressReportMessage = "Delete cancelled.";
        }
        catch (Exception ex)
        {
            ProgressReportMessage = $"Error deleting {target.FileName}: {ex.Message}";
            System.Diagnostics.Trace.WriteLine($"[ScriptRepoViewModel] Delete failed: {ex}");
        }
        finally
        {
            ExitBusy();
        }
    }

    [RelayCommand]
    private async Task Download(ScriptInfoViewModel? script = null, CancellationToken token = default)
    {
        ScriptInfoViewModel? target = script ?? SelectedItem;
        if (target is null)
            return;

        EnterBusy();
        try
        {
            ProgressReportMessage = $"Downloading {target.FileName}...";
            await _getScriptsService.DownloadScriptAsync(target.Info, token);
            ProgressReportMessage = $"Downloaded {target.FileName}.";
            int localSize = File.Exists(target.LocalFile) ? (int)new FileInfo(target.LocalFile).Length : target.Info.Size;
            await target.RefreshDownloadStateAsync(true, localSize);
        }
        catch (OperationCanceledException)
        {
            ProgressReportMessage = "Download cancelled.";
        }
        catch (Exception ex)
        {
            ProgressReportMessage = $"Failed to download {target.FileName}: {ex.Message}";
        }
        finally
        {
            ExitBusy();
        }
        OnPropertyChanged(nameof(ScriptQuantity));
        await UpdateCountsAsync();
    }

    [RelayCommand]
    private async Task UpdateAll(CancellationToken token)
    {
        EnterBusy();
        try
        {
            IProgress<string> progress = new Progress<string>(ProgressHandler);
            progress.Report("Checking for script updates...");
            await _getScriptsService.RefreshScriptsAsync(progress, token);

            progress.Report("Downloading updated scripts...");
            int count = await _getScriptsService.DownloadAllWhereAsync(s => s.Outdated, progress, token);
            ProgressReportMessage = count > 0 ? $"Updated {count} scripts." : "All scripts are up to date.";
        }
        catch (OperationCanceledException)
        {
            ProgressReportMessage = "Update cancelled.";
        }
        catch (Exception ex)
        {
            ProgressReportMessage = $"Update failed: {ex.Message}";
        }
        finally
        {
            ExitBusy();
        }
        await RefreshScriptsList();
    }

    [RelayCommand]
    private async Task DownloadAll(CancellationToken token)
    {
        EnterBusy();
        try
        {
            IProgress<string> progress = new Progress<string>(ProgressHandler);
            progress.Report("Syncing script catalog...");
            await _getScriptsService.RefreshScriptsAsync(progress, token);

            progress.Report("Downloading scripts...");
            int count = await _getScriptsService.DownloadAllWhereAsync(s => !s.Downloaded || s.Outdated, progress, token);
            ProgressReportMessage = count > 0 ? $"Downloaded {count} scripts." : "All scripts are already downloaded.";
        }
        catch (OperationCanceledException)
        {
            ProgressReportMessage = "Download cancelled.";
        }
        catch (Exception ex)
        {
            ProgressReportMessage = $"Download failed: {ex.Message}";
        }
        finally
        {
            ExitBusy();
        }
        await RefreshScriptsList();
    }

    [RelayCommand]
    public void CancelTask()
    {
        bool wasRunning = false;

        if (_updateDatesCts != null)
        {
            _updateDatesCts.Cancel();
            wasRunning = true;
        }

        if (UpdateDatesCommand.IsRunning)
        {
            UpdateDatesCommand.Cancel();
            wasRunning = true;
        }

        if (RefreshScriptsCommand.IsRunning)
        {
            RefreshScriptsCommand.Cancel();
            wasRunning = true;
        }

        if (DownloadAllCommand.IsRunning)
        {
            DownloadAllCommand.Cancel();
            wasRunning = true;
        }

        if (UpdateAllCommand.IsRunning)
        {
            UpdateAllCommand.Cancel();
            wasRunning = true;
        }

        if (DownloadCommand.IsRunning)
        {
            DownloadCommand.Cancel();
            wasRunning = true;
        }

        if (DeleteCommand.IsRunning)
        {
            DeleteCommand.Cancel();
            wasRunning = true;
        }

        if (wasRunning)
            ProgressReportMessage = "Task cancelled.";
        else
            ProgressReportMessage = string.Empty;

        // Running commands decrement _busyOperations in their own finally blocks;
        // only clear IsBusy here when nothing is unwinding.
        if (!wasRunning && Volatile.Read(ref _busyOperations) <= 0)
            IsBusy = false;
    }

    private List<ScriptInfoViewModel> FindMatches(string? text, string scope)
        => ScriptCatalogIndex.FilterMatches(_scripts, text, scope);

    private void ApplySearchFilter()
    {
        List<ScriptInfoViewModel> matches = FindMatches(SearchText, SearchScope);

        FilteredScripts.ReplaceRange(matches);

        if (SelectedItem is not null && !matches.Contains(SelectedItem))
            SelectedItem = null;
    }
}
