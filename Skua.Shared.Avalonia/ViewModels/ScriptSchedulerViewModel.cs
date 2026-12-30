using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Skua.Core.Interfaces;
using Skua.Core.Messaging;
using Skua.Core.Models;
using Skua.Shared.Avalonia.Services.Scripts;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Skua.Shared.Avalonia.ViewModels;

public partial class ScriptSchedulerViewModel : BotControlViewModelBase, IScriptQueueObserver, IDisposable
{
    private readonly IScriptManager _manager;
    private readonly IFileDialogService _fileDialog;
    private readonly IWindowService _windowService;
    private readonly IDialogService _dialogService;
    private readonly IDispatcherService _dispatcher;
    private readonly IMessenger _messenger;
    private readonly ISchedulerAccountRouter? _accountRouter;
    private readonly ScriptQueueRunner _runner;
    private CancellationTokenSource? _queueCts;
    private DispatcherTimer? _accountTimer;
    private bool _syncingAccounts;
    private bool _disposed;

    public ScriptSchedulerViewModel(
        IScriptManager manager,
        IFileDialogService fileDialog,
        IWindowService windowService,
        IDialogService dialogService,
        IDispatcherService dispatcher,
        IScriptPlayer? player = null,
        StrongReferenceMessenger? messenger = null,
        ISchedulerAccountRouter? accountRouter = null)
        : base("Scheduler")
    {
        _manager = manager;
        _fileDialog = fileDialog;
        _windowService = windowService;
        _dialogService = dialogService;
        _dispatcher = dispatcher;
        _messenger = messenger ?? StrongReferenceMessenger.Default;
        _accountRouter = accountRouter;
        _runner = new ScriptQueueRunner(manager, player);
        _scriptQueue.CollectionChanged += ScriptQueue_CollectionChanged;

        if (_accountRouter is not null)
        {
            var self = _accountRouter.GetSelfAccount();
            _selectedAccount = self;
            Accounts.Add(self);
        }

        _messenger.Register<ScriptSchedulerViewModel, ScriptStoppedMessage, int>(
            this, (int)MessageChannels.ScriptStatus, (r, _) => r._runner.NotifyScriptStopped());
        _messenger.Register<ScriptSchedulerViewModel, QueueScriptMessage, int>(
            this, (int)MessageChannels.ScriptStatus, (r, m) => r.OnQueueScript(m));
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        _messenger.UnregisterAll(this);
        _scriptQueue.CollectionChanged -= ScriptQueue_CollectionChanged;
        _accountTimer?.Stop();
        try { _queueCts?.Cancel(); } catch { }
    }

    [ObservableProperty]
    private bool _isArmyMode;

    partial void OnIsArmyModeChanged(bool value)
    {
        Title = value ? "Army Scheduler" : "Scheduler";
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(ShowAccountSwitcher));
    }

    public bool ShowAccountSwitcher => _accountRouter is not null && !IsArmyMode;

    public ObservableCollection<SchedulerAccountChoice> Accounts { get; } = new();

    private SchedulerAccountChoice? _selectedAccount;
    public SchedulerAccountChoice? SelectedAccount
    {
        get => _selectedAccount;
        set
        {
            if (value is null || _syncingAccounts || value == _selectedAccount)
                return;
            _selectedAccount = value;
            OnPropertyChanged(nameof(SelectedAccount));
        }
    }

    public void SetAccountPolling(bool enabled)
    {
        if (_accountRouter is null || IsArmyMode)
            return;

        if (enabled)
        {
            RefreshAccounts();
            _accountTimer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
            _accountTimer.Tick -= OnAccountPollTick;
            _accountTimer.Tick += OnAccountPollTick;
            _accountTimer.Start();
        }
        else
        {
            _accountTimer?.Stop();
        }
    }

    private void OnAccountPollTick(object? sender, EventArgs e) => RefreshAccounts();

    private void RefreshAccounts()
    {
        if (_accountRouter is null)
            return;

        List<SchedulerAccountChoice> wanted = new() { _accountRouter.GetSelfAccount() };
        wanted.AddRange(_accountRouter.GetOtherAccounts());
        if (Accounts.SequenceEqual(wanted))
            return;

        _syncingAccounts = true;
        try
        {
            Accounts.Clear();
            foreach (SchedulerAccountChoice account in wanted)
                Accounts.Add(account);

            int targetPid = _selectedAccount?.ProcessId ?? Environment.ProcessId;
            _selectedAccount = wanted.FirstOrDefault(a => a.ProcessId == targetPid) ?? wanted[0];
            OnPropertyChanged(nameof(SelectedAccount));
        }
        finally
        {
            _syncingAccounts = false;
        }
    }

    private void OnQueueScript(QueueScriptMessage message)
    {
        _dispatcher.Invoke(() =>
        {
            if (_disposed)
                return;

            if (IsRunningQueue)
            {
                _dialogService.ShowMessageBox("Cannot add scripts while the playlist is running.", "Scheduler Running");
                return;
            }

            if (!string.IsNullOrEmpty(message.Path))
            {
                ScriptItemViewModel item = new(message.Path);
                int count = ScriptQueue.Count(x => x.Path == message.Path);
                if (count > 0)
                    item.Name = $"{Path.GetFileNameWithoutExtension(message.Path)} ({count + 1}){Path.GetExtension(message.Path)}";

                ScriptQueue.Add(item);
            }
        });
    }

    [ObservableProperty]
    private ObservableCollection<ScriptItemViewModel> _scriptQueue = new();

    [ObservableProperty]
    private bool _isRunningQueue;

    [ObservableProperty]
    private string _queueStartedTime = string.Empty;

    public string ToggleQueueText => IsRunningQueue ? "Stop queue" : "Start queue";

    public string QueueSummary => IsRunningQueue
        ? $"{QueueStartedTime} · running {Math.Min(CurrentIndex + 1, ScriptQueue.Count)} of {ScriptQueue.Count}"
        : ScriptQueue.Count == 1 ? "1 script" : $"{ScriptQueue.Count} scripts";

    partial void OnIsRunningQueueChanged(bool value)
    {
        OnPropertyChanged(nameof(ToggleQueueText));
        if (!value)
            QueueStartedTime = string.Empty;
        OnPropertyChanged(nameof(QueueSummary));
    }

    partial void OnQueueStartedTimeChanged(string value) => OnPropertyChanged(nameof(QueueSummary));

    partial void OnCurrentIndexChanged(int value) => OnPropertyChanged(nameof(QueueSummary));

    partial void OnScriptQueueChanged(ObservableCollection<ScriptItemViewModel>? oldValue, ObservableCollection<ScriptItemViewModel> newValue)
    {
        if (oldValue is not null)
            oldValue.CollectionChanged -= ScriptQueue_CollectionChanged;
        newValue.CollectionChanged += ScriptQueue_CollectionChanged;
        OnPropertyChanged(nameof(QueueSummary));
    }

    private void ScriptQueue_CollectionChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
        => OnPropertyChanged(nameof(QueueSummary));

    [ObservableProperty]
    private int _currentIndex;

    [RelayCommand]
    private void OpenScriptRepo() => _windowService.ShowManagedWindow("Script Repo");

    [ObservableProperty]
    private ScriptItemViewModel? _selectedScript;

    [RelayCommand]
    private void MoveScriptUp(ScriptItemViewModel item)
    {
        if (IsRunningQueue)
        {
            _dialogService.ShowMessageBox("Cannot reorder scripts while the playlist is running.", "Scheduler Running");
            return;
        }

        if (item == null) return;
        int index = ScriptQueue.IndexOf(item);
        if (index > 0)
        {
            ScriptQueue.Move(index, index - 1);
            SelectedScript = item;
        }
    }

    [RelayCommand]
    private void MoveScriptDown(ScriptItemViewModel item)
    {
        if (IsRunningQueue)
        {
            _dialogService.ShowMessageBox("Cannot reorder scripts while the playlist is running.", "Scheduler Running");
            return;
        }

        if (item == null) return;
        int index = ScriptQueue.IndexOf(item);
        if (index >= 0 && index < ScriptQueue.Count - 1)
        {
            ScriptQueue.Move(index, index + 1);
            SelectedScript = item;
        }
    }

    [RelayCommand]
    private void MoveSelectedUp()
    {
        if (SelectedScript != null)
            MoveScriptUp(SelectedScript);
    }

    [RelayCommand]
    private void MoveSelectedDown()
    {
        if (SelectedScript != null)
            MoveScriptDown(SelectedScript);
    }

    [RelayCommand]
    private void RemoveScript(ScriptItemViewModel item)
    {
        if (IsRunningQueue)
        {
            _dialogService.ShowMessageBox("Cannot remove scripts while the playlist is running.", "Scheduler Running");
            return;
        }

        ScriptQueue.Remove(item);
    }

    [RelayCommand]
    private async Task EditScriptConfig(ScriptItemViewModel item)
    {
        if (_manager.ScriptRunning)
        {
            _dialogService.ShowMessageBox("Script currently running. Stop the script to change its options.", "Script Running");
            return;
        }

        string? previousOverride = _manager.OverrideStorage;
        try
        {
            object compiled = await Task.Run(() => _manager.Compile(File.ReadAllText(item.Path))!);
            _manager.OverrideStorage = item.Storage;
            _manager.LoadScriptConfig(compiled);
            if (_manager.Config!.Options.Count > 0 || _manager.Config.MultipleOptions.Count > 0)
                _manager.Config.Configure();
            else
                _dialogService.ShowMessageBox("The loaded script has no options to configure.", "No Options");
        }
        catch (Exception ex)
        {
            _dialogService.ShowMessageBox($"Script cannot be configured as it has compilation errors:\r\n{ex}", "Script Error");
        }
        finally
        {
            _manager.OverrideStorage = previousOverride;
        }
    }

    public class ArmySchedulerMessage
    {
        public IEnumerable<ScriptItemViewModel> Queue { get; }
        public bool Handled { get; set; }
        public ArmySchedulerMessage(IEnumerable<ScriptItemViewModel> queue) { Queue = queue; }
    }

    public class ArmySchedulerStopMessage
    {
        public bool Handled { get; set; }
    }

    [RelayCommand]
    private async Task ToggleQueue()
    {
        if (IsRunningQueue)
            await StopQueue();
        else
            StartQueue();
    }

    [RelayCommand]
    private void StartQueue()
    {
        if (ScriptQueue.Count == 0 || IsRunningQueue)
            return;

        ArmySchedulerMessage msg = new(ScriptQueue);
        _messenger.Send(msg);
        if (msg.Handled)
            return;

        if (SelectedAccount is { IsSelf: false } remote && _accountRouter is not null)
        {
            List<ScriptPlaylistEntry> entries = ScriptQueue
                .Select(x => new ScriptPlaylistEntry { Path = x.Path, Id = x.Id, Name = x.Name })
                .ToList();
            _accountRouter.StartRemoteQueue(remote.ProcessId, JsonSerializer.Serialize(entries));
            return;
        }

        IsRunningQueue = true;
        QueueStartedTime = $"Started at {DateTime.Now:HH:mm:ss}";
        CurrentIndex = 0;

        foreach (ScriptItemViewModel item in ScriptQueue)
            item.Status = "Queued";

        CancellationTokenSource runCts = new();
        CancellationTokenSource? previous = Interlocked.Exchange(ref _queueCts, runCts);
        try { previous?.Cancel(); } catch { }
        List<(string Path, string Name, string? Storage)> snapshot = ScriptQueue
            .Select(x => (x.Path, x.Name, x.Storage))
            .ToList();

        _ = RunQueueLoopAsync(snapshot, runCts);
    }

    private async Task RunQueueLoopAsync(List<(string Path, string Name, string? Storage)> snapshot, CancellationTokenSource runCts)
    {
        try
        {
            await _runner.RunAsync(snapshot, this, runCts.Token);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"Script queue loop error: {ex}");
        }
        finally
        {
            _dispatcher.Invoke(() =>
            {
                if (ReferenceEquals(_queueCts, runCts))
                {
                    IsRunningQueue = false;
                    QueueStartedTime = string.Empty;
                    _queueCts = null;
                }
                try { runCts.Dispose(); } catch { }
            });
        }
    }

    [RelayCommand]
    private async Task StopQueue()
    {
        ArmySchedulerStopMessage msg = new();
        _messenger.Send(msg);
        if (msg.Handled)
            return;

        if (SelectedAccount is { IsSelf: false } remote && _accountRouter is not null)
        {
            _accountRouter.StopRemoteQueue(remote.ProcessId);
            return;
        }

        IsRunningQueue = false;
        QueueStartedTime = string.Empty;
        try { _queueCts?.Cancel(); } catch { }
        if (CurrentIndex < ScriptQueue.Count)
        {
            ScriptQueue[CurrentIndex].Status = "Stopped";
            ScriptQueue[CurrentIndex].Duration = _runner.FormattedDuration;
        }

        try
        {
            await _manager.StopScript();
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"Failed to stop the current scheduler script: {ex}");
        }
    }

    [RelayCommand]
    private void SavePlaylist()
    {
        if (ScriptQueue.Count == 0)
        {
            _dialogService.ShowMessageBox("The playlist is empty.", "Save Playlist");
            return;
        }

        string? path = _fileDialog.Save("JSON Files (*.json)|*.json|All files (*.*)|*.*");
        if (path == null)
            return;

        try
        {
            ScriptPlaylistStore.Save(path, ScriptQueue);
            _dialogService.ShowMessageBox("Playlist saved successfully.", "Save Playlist");
        }
        catch (Exception ex)
        {
            _dialogService.ShowMessageBox($"Failed to save playlist: {ex.Message}", "Save Error");
        }
    }

    [RelayCommand]
    private void LoadPlaylist()
    {
        if (IsRunningQueue)
        {
            _dialogService.ShowMessageBox("Cannot load a playlist while the queue is running.", "Scheduler Running");
            return;
        }

        string? path = _fileDialog.OpenFile("JSON Files (*.json)|*.json|All files (*.*)|*.*");
        if (path == null || !File.Exists(path))
            return;

        try
        {
            List<ScriptItemViewModel> loaded = ScriptPlaylistStore.Load(path);
            ScriptQueue.Clear();
            foreach (ScriptItemViewModel vm in loaded)
                ScriptQueue.Add(vm);
        }
        catch (Exception ex)
        {
            _dialogService.ShowMessageBox($"Failed to load playlist: {ex.Message}", "Load Error");
        }
    }

    void IScriptQueueObserver.OnIndexChanged(int index)
        => _dispatcher.Invoke(() => CurrentIndex = index);

    void IScriptQueueObserver.OnItemStatus(int index, string status, string? duration)
        => _dispatcher.Invoke(() =>
        {
            if (index < 0 || index >= ScriptQueue.Count)
                return;

            ScriptQueue[index].Status = status;
            if (duration is not null)
                ScriptQueue[index].Duration = duration;
        });
}
