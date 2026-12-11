using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Skua.Core.Services;
using Skua.Shared.Avalonia.ViewModels.Options;
using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace Skua.App.Avalonia.ViewModels;

public partial class ScriptLoaderViewModel
{
    private AccountRoster? _roster;
    private string _remoteScriptPath = "";
    private bool _remoteRunning;

    private AccountRoster Roster => _roster ??= new AccountRoster(
        SelfAccountName,
        onUpdated: _ =>
        {
            OnPropertyChanged(nameof(SelectedAccount));
            RaiseShown();
        },
        onTick: () =>
        {
            if (IsOtherAccount)
            {
                RefreshRemote();
                RaiseShown();
            }
        });

    public ObservableCollection<AccountChoice> Accounts => Roster.Accounts;

    public AccountChoice SelectedAccount
    {
        get => Roster.Selected;
        set
        {
            if (value is null || Roster.IsSyncing || value == Roster.Selected)
                return;
            Roster.Selected = value;
            RefreshRemote();
            RaiseShown();
            OnPropertyChanged(nameof(SelectedAccount));
        }
    }

    public bool IsOtherAccount => !Roster.Selected.IsSelf;

    public string ShownScript => IsOtherAccount ? (string.IsNullOrWhiteSpace(_remoteScriptPath) ? "No script loaded" : Path.GetFileName(_remoteScriptPath)) : LoadedScript;
    public string ShownScriptPath => IsOtherAccount ? _remoteScriptPath : LoadedScriptPath;
    public bool ShownRunning => IsOtherAccount ? _remoteRunning : ScriptManager.ScriptRunning;
    public string ShownToggleText => ShownRunning ? "Stop Script" : "Start Script";
    public string ShownStatus => IsOtherAccount ? (_remoteRunning ? "[Running]" : string.IsNullOrWhiteSpace(_remoteScriptPath) ? "[No Script Loaded]" : "[Loaded]") : ScriptStatus;
    public bool CanPauseShown => !IsOtherAccount && ScriptManager.ScriptRunning;
    public bool CanEditOptionsShown => !IsOtherAccount && ToggleScriptEnabled;

    partial void OnLoadedScriptChanged(string value) => RaiseShownIfLocal();
    partial void OnScriptStatusChanged(string value) => RaiseShownIfLocal();
    partial void OnToggleScriptEnabledChanged(bool value) => RaiseShownIfLocal();

    private void RaiseShownIfLocal()
    {
        if (!IsOtherAccount)
            RaiseShown();
    }

    private void RaiseShown()
    {
        OnPropertyChanged(nameof(IsOtherAccount));
        OnPropertyChanged(nameof(ShownScript));
        OnPropertyChanged(nameof(ShownScriptPath));
        OnPropertyChanged(nameof(ShownRunning));
        OnPropertyChanged(nameof(ShownToggleText));
        OnPropertyChanged(nameof(ShownStatus));
        OnPropertyChanged(nameof(CanPauseShown));
        OnPropertyChanged(nameof(CanEditOptionsShown));
    }

    public void SetAccountPolling(bool on) => Roster.SetPolling(on);

    private string SelfAccountName()
    {
        try
        {
            if (_player is { LoggedIn: true } && !string.IsNullOrWhiteSpace(_player.Username))
                return _player.Username;
        }
        catch { }
        return "This client";
    }

    private void RefreshRemote()
    {
        _remoteScriptPath = "";
        _remoteRunning = false;
        if (!IsOtherAccount)
            return;
        try
        {
            string file = Path.Combine(Skua.Core.Models.ClientFileSources.TabsDIR, $"{Roster.Selected.ProcessId}.state");
            if (File.Exists(file))
            {
                string[] lines = File.ReadAllLines(file);
                _remoteScriptPath = lines.Length > 0 ? lines[0].Trim() : "";
                _remoteRunning = lines.Length > 1 && lines[1].Trim() == "1";
            }
        }
        catch { }
    }

    [RelayCommand]
    private void LoadScriptForAccount()
    {
        string? path = _fileDialog.OpenFile(_scriptPath, "Skua Scripts (*.cs)|*.cs");
        if (string.IsNullOrWhiteSpace(path))
            return;

        if (!IsOtherAccount)
        {
            LoadScript(path);
            return;
        }

        SendLoadToAccount(path);
    }

    [RelayCommand]
    private async Task ToggleScriptForAccount()
    {
        if (!IsOtherAccount)
        {
            await ToggleScript();
            return;
        }
        if (!_remoteRunning && string.IsNullOrWhiteSpace(_remoteScriptPath))
        {
            _dialogService.ShowMessageBox($"No script is loaded on {SelectedAccount.Name}. Load one first.", "Scripts");
            return;
        }
        Skua.Backend.Ipc.TabIpc.SendBusMessage(
            SelectedAccount.ProcessId,
            new Skua.Backend.Ipc.SetHostOptionMessage(Skua.Backend.Ipc.HostOptionKind.ToggleScriptRun, !_remoteRunning));
        _remoteRunning = !_remoteRunning;
        RaiseShown();
    }

    internal void SendLoadToAccount(string path)
    {
        Skua.Backend.Ipc.TabIpc.SendBusMessage(SelectedAccount.ProcessId, new Skua.Backend.Ipc.LoadScriptBusMessage(path));
        _remoteScriptPath = path;
        RaiseShown();
    }

    internal void SendStartToAccount(string path)
    {
        Skua.Backend.Ipc.TabIpc.SendBusMessage(SelectedAccount.ProcessId, new Skua.Backend.Ipc.LoadScriptBusMessage(path));
        Skua.Backend.Ipc.TabIpc.SendBusMessage(
            SelectedAccount.ProcessId,
            new Skua.Backend.Ipc.SetHostOptionMessage(Skua.Backend.Ipc.HostOptionKind.ToggleScriptRun, true));
        _remoteScriptPath = path;
        _remoteRunning = true;
        RaiseShown();
    }
}
