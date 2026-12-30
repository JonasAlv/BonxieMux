using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.DependencyInjection;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.DependencyInjection;
using Newtonsoft.Json;
using Skua.Core.Interfaces;
using Skua.Core.Interfaces.ViewModels;
using Skua.Core.Messaging;
using Skua.Core.Models;
using Skua.Core.Models.Servers;
using Skua.Core.Utils;
using Skua.Manager.Avalonia.Services;
using Skua.Shared.Avalonia.ViewModels;
using Skua.Shared.Avalonia.ViewModels.Dialogs;
using Skua.Shared.Avalonia.ViewModels.ScriptRepo;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Threading;
using Avalonia.Threading;

namespace Skua.Manager.Avalonia.ViewModels;


public sealed partial class AccountManagerViewModel
{
    [RelayCommand]
    public async Task StartAccounts()
    {
        await StartAccountBatch(Accounts.Where(acc => acc.UseCheck).ToList(), "selected accounts", StartWithScript);
    }

    [RelayCommand]
    public async Task StartSelectedAccountsWithScript()
    {
        List<IAccountItemViewModel> selected = Accounts.Where(acc => acc.UseCheck).ToList();
        if (selected.Count == 0)
        {
            _dialogService.ShowMessageBox("No accounts selected", "Start Selected With Script");
            return;
        }
        if (string.IsNullOrEmpty(ScriptPath))
        {
            _dialogService.ShowMessageBox("No script selected. Please select a script first.", "No Script");
            return;
        }

        await StartAccountBatch(selected, "selected accounts", runScript: true);
    }

    [RelayCommand]
    public async Task StartAccountsInNewWindow()
    {
        await StartAccountBatch(Accounts.Where(acc => acc.UseCheck).ToList(), "selected accounts", StartWithScript, true);
    }

    [RelayCommand]
    public async Task StartAllAccountsInNewWindow()
    {
        await StartAccountBatch(Accounts.ToList(), "all accounts", StartWithScript, true);
    }

    [RelayCommand]
    public async Task StartAllAccounts()
    {
        await StartAccountBatch(Accounts.ToList(), "all accounts", StartWithScript);
    }

    private async Task StartAccountBatch(List<IAccountItemViewModel> accounts, string batchName, bool runScript, bool newWindow = false)
    {
        if (_isLaunching || accounts.Count == 0)
            return;

        try
        {
            _isLaunching = true;
            _launchCancellation?.Dispose();
            _launchCancellation = new CancellationTokenSource();
            string? hostInstanceId = newWindow ? Guid.NewGuid().ToString("N") : null;
            string batchId = Guid.NewGuid().ToString("N");

            foreach (IAccountItemViewModel account in accounts)
            {
                _launchCancellation.Token.ThrowIfCancellationRequested();
                _LaunchAcc(account.Username, account.Password, account.DisplayName, runScript, hostInstanceId, (accounts.Count >= 2 && _startInGridView) ? batchId : null);
                await Task.Delay(TimeSpan.FromSeconds(LaunchDelaySeconds), _launchCancellation.Token);
            }
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"Error starting {batchName}{(newWindow ? " in a new window" : string.Empty)}: {ex.Message}");
        }
        finally
        {
            _isLaunching = false;
            _launchCancellation?.Dispose();
            _launchCancellation = null;
            if (_pendingReload)
            {
                _pendingReload = false;
                ScheduleReload();
            }
        }
    }

    private void _StartAccount(IAccountItemViewModel account, bool withScript)
    {
        if (withScript && string.IsNullOrEmpty(ScriptPath))
        {
            _dialogService.ShowMessageBox("No script selected. Please select a script first.", "No Script");
            return;
        }

        bool runScript = withScript || StartWithScript;
        _LaunchAcc(account.Username, account.Password, account.DisplayName, runScript);
    }

    private async Task _StartGroupAsync(IGroupItemViewModel group, bool withScript, bool newWindow = false)
    {
        if (_isLaunching)
            return;

        if (withScript && string.IsNullOrEmpty(ScriptPath))
        {
            _dialogService.ShowMessageBox("No script selected. Please select a script first.", "No Script");
            return;
        }

        bool runScript = withScript || StartWithScript;
        await StartAccountBatch(group.Accounts.ToList(), $"group '{group.Name}'", runScript, newWindow);
    }

    private void _LaunchAcc(string username, string password, string? displayName = null, bool? withScript = null, string? hostInstanceId = null, string? gridBatchId = null)
    {
        try
        {
            bool shouldUseScript = withScript ?? StartWithScript;
            _clientProcessService.Launch(new Services.Processes.ClientLaunchRequest
            {
                Username = username,
                Password = password,
                DisplayName = displayName,
                Server = SelectedServer?.Name ?? "Twilly",
                HostInstanceId = hostInstanceId,
                GridBatchId = gridBatchId,
                RunScriptPath = shouldUseScript && !string.IsNullOrEmpty(ScriptPath) ? ScriptPath : null,
                ScriptOptionsProfile = shouldUseScript && !string.IsNullOrEmpty(ScriptPath) ? (ScriptProfile.Value ?? Skua.Shared.Avalonia.Services.ScriptOptionProfiles.DefaultValue) : null,
                LoadScriptPath = !shouldUseScript && !string.IsNullOrEmpty(ScriptPath) ? ScriptPath : null
            });
        }
        catch (Exception ex)
        {
            _dialogService.ShowMessageBox($"Error while starting process: {ex.Message}", "Launch Error");
        }
    }

}
