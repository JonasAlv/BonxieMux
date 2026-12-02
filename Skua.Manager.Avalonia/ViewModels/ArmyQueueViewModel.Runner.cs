using Avalonia.Threading;
using CommunityToolkit.Mvvm.Input;
using Skua.Core.Models;
using Skua.Manager.Avalonia.Services.ArmyQueue;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Skua.Manager.Avalonia.ViewModels;

public partial class ArmyQueueViewModel
{
    [RelayCommand]
    public Task StartQueue() => StartQueueAsync(false);

    public async Task StartQueueAsync(bool isAutomated = false)
    {
        if (IsRunning)
            return;

        if (Steps.Count == 0 || Steps.All(s => s.Members.Count == 0))
        {
            if (!isAutomated)
                _dialogService.ShowMessageBox("Please add at least one squad with accounts to the queue.", "Empty Queue");
            else
                throw new InvalidOperationException("Please add at least one squad with accounts to the queue.");
            return;
        }

        IsRunning = true;
        _queueCts = new CancellationTokenSource();
        CancellationToken token = _queueCts.Token;

        try
        {
            ArmyQueueConfig config = BuildCurrentConfig();
            UiRunObserver observer = new(this);
            await _armyQueueRunner.RunAsync(config, observer, WaitIfPausedAsync, token);

            if (!isAutomated)
                _dialogService.ShowMessageBox("All scheduled Army Queue squads have completed their runs!", "Army Queue Finished");
        }
        catch (OperationCanceledException)
        {
            StatusText = "Army Queue was stopped.";
            if (isAutomated)
                throw;
        }
        catch (Exception ex)
        {
            StatusText = $"Queue Error: {ex.Message}";
            if (!isAutomated)
                _dialogService.ShowMessageBox($"Queue encountered an error: {ex.Message}", "Queue Execution Error");
            else
                throw;
        }
        finally
        {
            IsRunning = false;
            IsPaused = false;
            _queueCts?.Dispose();
            _queueCts = null;
            Interlocked.Exchange(ref _pauseTcs, null)?.TrySetCanceled();
        }
    }

    [RelayCommand]
    public void StopQueue()
    {
        if (!IsRunning || _queueCts == null)
            return;

        if (_dialogService.ShowMessageBox("Are you sure you want to stop the running Army Queue?", "Stop Queue", true) == true)
            StopQueueDirect();
    }

    public void StopQueueDirect()
    {
        if (!IsRunning || _queueCts == null)
            return;

        Interlocked.Exchange(ref _pauseTcs, null)?.TrySetCanceled();
        _queueCts?.Cancel();
        IsPaused = false;
        StatusText = "Stopping Army Queue...";
    }

    private async Task WaitIfPausedAsync(string completedSquad, string nextSquad, CancellationToken token)
    {
        TaskCompletionSource<bool>? pauseTcs = Volatile.Read(ref _pauseTcs);
        if (!IsPaused || pauseTcs == null)
            return;

        Dispatcher.UIThread.Post(() =>
            StatusText = $"Squad '{completedSquad}' completed. Queue is PAUSED. Click 'Resume Queue' to start {nextSquad}.");
        using CancellationTokenRegistration reg = token.Register(() => pauseTcs.TrySetCanceled());
        try
        {
            await pauseTcs.Task;
        }
        catch (TaskCanceledException)
        {
            token.ThrowIfCancellationRequested();
        }
    }

    private sealed class UiRunObserver(ArmyQueueViewModel vm) : IArmyQueueRunObserver
    {
        public void OnQueueStarted(int totalSteps)
        {
            Dispatcher.UIThread.Post(() =>
            {
                vm.ActiveStepIndex = 0;
                vm.ProgressValue = 0;
                foreach (ArmyQueueStepViewModel step in vm.Steps)
                {
                    step.StepStatus = "Pending";
                    foreach (ArmyQueueMemberViewModel member in step.Members)
                    {
                        member.RuntimeStatus = "Waiting";
                        member.ProcessId = null;
                    }
                }
            });
        }

        public void OnStepStatusChanged(int stepIndex, string status)
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (stepIndex >= 0 && stepIndex < vm.Steps.Count)
                    vm.Steps[stepIndex].StepStatus = status;
            });
        }

        public void OnMemberStatusChanged(int stepIndex, int memberIndex, string status, int? processId = null)
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (stepIndex < 0 || stepIndex >= vm.Steps.Count)
                    return;
                ArmyQueueStepViewModel step = vm.Steps[stepIndex];
                if (memberIndex < 0 || memberIndex >= step.Members.Count)
                    return;
                step.Members[memberIndex].RuntimeStatus = status;
                if (processId.HasValue)
                    step.Members[memberIndex].ProcessId = processId.Value;
            });
        }

        public void OnProgressChanged(int activeStepOneBased, string statusText, double progressPercent)
        {
            Dispatcher.UIThread.Post(() =>
            {
                vm.ActiveStepIndex = activeStepOneBased;
                vm.StatusText = statusText;
                vm.ProgressValue = progressPercent;
            });
        }
    }
}
