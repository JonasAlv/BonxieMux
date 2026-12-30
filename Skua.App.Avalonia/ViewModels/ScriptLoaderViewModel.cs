using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.DependencyInjection;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Skua.App.Avalonia.ViewModels.AppLogs;
using Skua.Core.Interfaces;
using Skua.Core.Messaging;
using Skua.Core.Models;
using Skua.Shared.Avalonia.Services;
using Skua.Shared.Avalonia.ViewModels;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Skua.Shared.Avalonia.Controls.Icons;

namespace Skua.App.Avalonia.ViewModels;

public partial class ScriptLoaderViewModel : BotControlViewModelBase
{
    private readonly IScriptPlayer _player;
    private readonly string _scriptPath;

    public ScriptLoaderViewModel(
        IProcessService processService,
        IFileDialogService fileDialog,
        IScriptManager scriptManager,
        IWindowService windowService,
        IDialogService dialogService,
        IScriptPlayer player,
        IEnumerable<LogTabViewModel> logs)
        : base("Script Loader", 370, 500)
    {
        StrongReferenceMessenger.Default.Register<ScriptLoaderViewModel, LoadScriptMessage, int>(this, (int)MessageChannels.ScriptStatus, LoadScript);
        StrongReferenceMessenger.Default.Register<ScriptLoaderViewModel, EditScriptMessage, int>(this, (int)MessageChannels.ScriptStatus, EditScript);
        StrongReferenceMessenger.Default.Register<ScriptLoaderViewModel, StartScriptMessage, int>(this, (int)MessageChannels.ScriptStatus, StartScript);
        StrongReferenceMessenger.Default.Register<ScriptLoaderViewModel, ToggleScriptMessage, int>(this, (int)MessageChannels.ScriptStatus, ToggleScript);
        StrongReferenceMessenger.Default.Register<ScriptLoaderViewModel, ScriptStartedMessage, int>(this, (int)MessageChannels.ScriptStatus, ScriptStarted);
        StrongReferenceMessenger.Default.Register<ScriptLoaderViewModel, ScriptStoppedMessage, int>(this, (int)MessageChannels.ScriptStatus, ScriptStopped);
        StrongReferenceMessenger.Default.Register<ScriptLoaderViewModel, ScriptStoppingMessage, int>(this, (int)MessageChannels.ScriptStatus, ScriptStopping);

        _scriptPath = ClientFileSources.SkuaScriptsDIR;
        _processService = processService;
        _fileDialog = fileDialog;
        _player = player;
        ScriptManager = scriptManager;
        ScriptManager.PropertyChanged += (s, e) =>
        {
            if (e.PropertyName == nameof(IScriptManager.LoadedScript))
            {
                LoadedScript = Path.GetFileName(ScriptManager.LoadedScript) ?? string.Empty;
                if (Dispatcher.UIThread.CheckAccess())
                    LoadProfilesForScript();
                else
                    Dispatcher.UIThread.Post(LoadProfilesForScript);
            }
            else if (e.PropertyName == nameof(IScriptManager.ScriptRunning))
            {
                OnPropertyChanged(nameof(ToggleScriptText));
            }
            else if (e.PropertyName == nameof(IScriptManager.ScriptPaused))
            {
                if (ScriptManager.ScriptRunning)
                    ScriptStatus = ScriptManager.ScriptPaused ? "[Paused]" : "[Running]";
                OnPropertyChanged(nameof(TogglePauseScriptText));
                OnPropertyChanged(nameof(TogglePauseScriptIcon));
            }
        };
        ScriptManager.PropertyChanged += (_, _) => RaiseShownIfLocal();
        _windowService = windowService;
        _dialogService = dialogService;
        ScriptLogs = logs.FirstOrDefault(l => l.Title == "Script") ?? logs.First();
        RefreshScriptProfiles(null);
    }

    public IScriptManager ScriptManager { get; }

    public string ToggleScriptText => ScriptManager.ScriptRunning ? "Stop Script" : "Start Script";
    public string TogglePauseScriptText => ScriptManager.ScriptPaused ? "Resume Script" : "Pause Script";
    public CodiconKind TogglePauseScriptIcon => ScriptManager.ScriptPaused ? CodiconKind.Play : CodiconKind.DebugPause;

    private readonly IWindowService _windowService;
    private readonly IProcessService _processService;
    private readonly IDialogService _dialogService;
    private readonly IFileDialogService _fileDialog;
    public LogTabViewModel ScriptLogs { get; }

    public string LoadedScriptPath => ScriptManager.LoadedScript ?? "";

    [ObservableProperty]
    private string _scriptErrorToolTip = string.Empty;

    [ObservableProperty]
    private bool _toggleScriptEnabled = true;

    [ObservableProperty]
    private string _scriptStatus = "[No Script Loaded]";

    [ObservableProperty]
    private string _loadedScript = "No script loaded";

    [RelayCommand]
    private void OpenScriptRepo()
    {
        _windowService.ShowManagedWindow("Script Repo");
    }

    [RelayCommand]
    private void OpenVSCode()
    {
        _processService.OpenVSC();
    }

    public async Task StartScriptAsync(string? path = null)
    {
        if (string.IsNullOrWhiteSpace(path))
            return;

        ScriptManager.SetLoadedScript(path);

        if (ScriptManager.ScriptRunning)
            await ScriptManager.StopScript();
        await StartScript();
    }

    [RelayCommand]
    private async Task ToggleScript()
    {
        ToggleScriptEnabled = false;
        try
        {
            if (string.IsNullOrWhiteSpace(ScriptManager.LoadedScript))
            {
                _dialogService.ShowMessageBox("No script loaded.", "Scripts");
                return;
            }

            if (ScriptManager.ScriptRunning)
            {
                await ScriptManager.StopScript();
                OnPropertyChanged(nameof(ToggleScriptText));
                return;
            }

            await StartScript();
            OnPropertyChanged(nameof(ToggleScriptText));
        }
        finally
        {
            ToggleScriptEnabled = true;
        }
    }

    [RelayCommand]
    private async Task TogglePauseScript()
    {
        if (ScriptManager.ScriptRunning)
        {
            await ScriptManager.SetPausedAsync(!ScriptManager.ScriptPaused);
            ScriptStatus = ScriptManager.ScriptPaused ? "[Paused]" : "[Running]";
            OnPropertyChanged(nameof(TogglePauseScriptText));
            OnPropertyChanged(nameof(TogglePauseScriptIcon));
        }
    }

    private async Task StartScript()
    {
        ScriptStatus = "Compiling...";
        string? profileStorage = ResolveProfileForStart();
        string? launcherStorage = ScriptManager.OverrideStorage;
        bool profileApplied = ApplyProfileOverride(profileStorage);
        Task<Exception?> start;
        try
        {
            start = ScriptManager.StartScript();
        }
        finally
        {
            if (profileApplied)
                ScriptManager.OverrideStorage = null;
        }
        LogOptionsForStart(profileStorage, launcherStorage);
        Exception? ex = await start;
        if (ex is OperationCanceledException)
        {
            ScriptStatus = "[Stopped]";
            ToggleScriptEnabled = true;
        }
        else if (ex is not null)
        {
            Ioc.Default.GetService<ILogService>()?.ScriptLog($"[Start] Error while starting script: {ex.Message}");
            if (ex is ScriptVersionException versionEx)
            {
                _dialogService.ShowMessageBox($"Error while starting script:\r\n{ex.Message}", "Version Error");
                _processService.OpenLink(versionEx.UpdateUrl);
            }
            else
            {
                _dialogService.ShowMessageBox($"Error while starting script:\r\n{ex.Message}", "Script Error");
            }
            ScriptStatus = "[Error]";
            ScriptErrorToolTip = $"Error while starting script:\r\n{ex}";
            ToggleScriptEnabled = true;
        }
        else
        {
            ScriptStatus = "[Running]";
        }
        OnPropertyChanged(nameof(ToggleScriptText));
    }

    [RelayCommand]
    public void LoadScript(string? path = null)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            path = _fileDialog.OpenFile(_scriptPath, "Skua Scripts (*.cs)|*.cs");
            if (string.IsNullOrWhiteSpace(path))
                return;
        }

        ScriptManager.SetLoadedScript(path);
        LoadedScript = Path.GetFileName(path) ?? string.Empty;
        ScriptStatus = "[Script loaded]";
    }

    [RelayCommand]
    private void EditScript(string? path = null)
    {
        string? target = path;
        if (string.IsNullOrWhiteSpace(target))
            target = IsOtherAccount ? _remoteScriptPath : ScriptManager.LoadedScript;

        if (string.IsNullOrWhiteSpace(target))
        {
            _dialogService.ShowMessageBox("No script is currently loaded to edit. Please load a script first.", "No Script Loaded");
            return;
        }

        _processService.OpenVSC(target);
    }

    [RelayCommand]
    private async Task EditScriptConfig()
    {
        if (string.IsNullOrWhiteSpace(ScriptManager.LoadedScript))
        {
            _dialogService.ShowMessageBox("No script is currently loaded. Please load a script to edit its options.", "No Script Loaded");
            return;
        }

        if (ScriptManager.ScriptRunning)
        {
            _dialogService.ShowMessageBox("Script currently running. Stop the script to change its options.", "Script Running");
            return;
        }

        try
        {
            await ConfigureProfileAsync(CheckedSelectedStorage(out _));
        }
        catch (Exception ex)
        {
            _dialogService.ShowMessageBox($"Script cannot be configured as it has compilation errors:\r\n{ex}", "Script Error");
        }
    }

    #region Option profiles

    public ObservableCollection<ScriptOptionProfiles.Profile> ScriptProfiles { get; } = new();

    [ObservableProperty]
    private ScriptOptionProfiles.Profile? _selectedScriptProfile;

    public bool CanChangeScriptProfile => SelectedScriptProfile is { Storage.Length: > 0 };

    private bool _applyingProfileSelection;
    private sealed record ManualChoice(string ScriptPath, string? Account);
    private ManualChoice? _manualChoice;
    private sealed record LaunchProfile(string ScriptPath, string? Storage, bool Remember);
    private LaunchProfile? _launchProfile;

    private string ScriptKey => ScriptOptionProfiles.ScriptKey(ScriptManager.LoadedScript);

    public void UseProfileForNextStart(string scriptPath, string? storage, bool remember = true) =>
        _launchProfile = new(scriptPath, storage, remember);

    partial void OnSelectedScriptProfileChanged(ScriptOptionProfiles.Profile? value)
    {
        OnPropertyChanged(nameof(CanChangeScriptProfile));
        if (_applyingProfileSelection || value is null || string.IsNullOrWhiteSpace(ScriptManager.LoadedScript))
            return;

        ScriptManager.OverrideStorage = null;
        string? username = CurrentUsername();
        _manualChoice = new(ScriptManager.LoadedScript, username);
        if (username is not null)
            SaveSelection(username, NullIfEmpty(value.Storage));
    }

    private void SaveSelection(string username, string? storage)
    {
        try
        {
            ScriptOptionProfiles.SetSelection(username, ScriptKey, storage);
        }
        catch (Exception ex)
        {
            Ioc.Default.GetService<ILogService>()?.ScriptLog($"[Options] Could not remember the options profile for this account: {ex.Message}");
        }
    }

    private void LoadProfilesForScript()
    {
        _manualChoice = null;
        string? username = CurrentUsername();
        string? storage = username is not null && !string.IsNullOrWhiteSpace(ScriptManager.LoadedScript)
            ? ScriptOptionProfiles.GetSelection(username, ScriptKey)
            : null;
        RefreshScriptProfiles(storage);
    }

    private void RefreshScriptProfiles(string? selectStorage)
    {
        _applyingProfileSelection = true;
        try
        {
            ScriptProfiles.Clear();
            ScriptProfiles.Add(new ScriptOptionProfiles.Profile { Name = ScriptOptionProfiles.DefaultProfileName });
            if (!string.IsNullOrWhiteSpace(ScriptManager.LoadedScript))
            {
                foreach (ScriptOptionProfiles.Profile profile in ScriptOptionProfiles.GetProfiles(ScriptKey))
                    ScriptProfiles.Add(profile);
            }
            SelectedScriptProfile = ScriptProfiles.FirstOrDefault(p => p.Storage == (selectStorage ?? string.Empty)) ?? ScriptProfiles[0];
        }
        finally
        {
            _applyingProfileSelection = false;
        }
    }

    private string? ResolveProfileForStart()
    {
        if (string.IsNullOrWhiteSpace(ScriptManager.LoadedScript))
            return null;

        string? username = CurrentUsername();
        LaunchProfile? launch = _launchProfile;
        _launchProfile = null;
        if (launch is not null && string.Equals(launch.ScriptPath, ScriptManager.LoadedScript, StringComparison.OrdinalIgnoreCase))
        {
            RefreshScriptProfiles(launch.Storage);
            _manualChoice = launch.Remember ? new(launch.ScriptPath, username) : null;
            if (username is not null && launch.Remember)
                SaveSelection(username, launch.Storage);
            return launch.Storage;
        }

        if (_manualChoice is { } choice
            && string.Equals(choice.ScriptPath, ScriptManager.LoadedScript, StringComparison.OrdinalIgnoreCase)
            && string.Equals(choice.Account, username, StringComparison.OrdinalIgnoreCase))
        {
            string? storage = CheckedSelectedStorage(out bool fellBack);
            if (fellBack)
                _manualChoice = null;
            else if (username is not null)
                SaveSelection(username, storage);
            return storage;
        }

        _manualChoice = null;
        if (username is null)
            return CheckedSelectedStorage(out _);
        RefreshScriptProfiles(ScriptOptionProfiles.GetSelection(username, ScriptKey));
        return NullIfEmpty(SelectedScriptProfile?.Storage);
    }

    private void LogOptionsForStart(string? profileStorage, string? launcherStorage)
    {
        ILogService? log = Ioc.Default.GetService<ILogService>();
        if (log is null)
            return;

        if (launcherStorage is not null)
        {
            log.ScriptLog(profileStorage is null || profileStorage == launcherStorage
                ? $"[Options] Using the options storage \"{launcherStorage}\" set by the launcher."
                : $"[Options] Profile \"{ProfileName(profileStorage)}\" not used: the launcher set the options storage \"{launcherStorage}\".");
            return;
        }

        if (profileStorage is null)
        {
            log.ScriptLog("[Options] Using the Default options.");
            return;
        }

        log.ScriptLog($"[Options] Using profile \"{ProfileName(profileStorage)}\".");
        if (!File.Exists(ScriptOptionProfiles.OptionsFile(profileStorage)))
            log.ScriptLog($"[Options] Profile \"{ProfileName(profileStorage)}\" has no saved options ({profileStorage}.cfg): the script's default values are used.");
    }

    private string? CheckedSelectedStorage(out bool fellBack)
    {
        string? storage = ScriptOptionProfiles.Resolve(ScriptManager.LoadedScript, NullIfEmpty(SelectedScriptProfile?.Storage), out string? problem);
        fellBack = problem is not null;
        if (fellBack)
        {
            Ioc.Default.GetService<ILogService>()?.ScriptLog($"[Options] {problem}");
            RefreshScriptProfiles(null);
        }
        return storage;
    }

    private string ProfileName(string storage) =>
        ScriptProfiles.FirstOrDefault(p => p.Storage == storage)?.Name ?? storage;

    private bool ApplyProfileOverride(string? storage)
    {
        if (storage is null || ScriptManager.OverrideStorage is not null)
            return false;
        ScriptManager.OverrideStorage = storage;
        return true;
    }

    private Task ConfigureProfileAsync(string? storage, bool copyFromSelected = false, string? sourceStorage = null) =>
        ScriptOptionProfiles.ConfigureStorageAsync(ScriptManager, _dialogService, ScriptManager.LoadedScript,
            copyFromSelected ? storage : ScriptManager.OverrideStorage ?? storage,
            copyFromSelected, sourceStorage);

    [RelayCommand]
    private async Task NewScriptProfile()
    {
        if (!CanEditProfiles())
            return;

        string? name = AskProfileName("New Options Profile", string.Empty);
        if (name is null)
            return;

        string? sourceStorage = ScriptManager.OverrideStorage ?? CheckedSelectedStorage(out _);
        ScriptOptionProfiles.Profile? created = ScriptOptionProfiles.Create(ScriptKey, name);
        if (created is null)
        {
            _dialogService.ShowMessageBox($"A profile named \"{name}\" already exists for this script.", "Options Profiles");
            return;
        }

        RefreshScriptProfiles(created.Storage);
        OnSelectedScriptProfileChanged(SelectedScriptProfile);

        try
        {
            await ConfigureProfileAsync(created.Storage, copyFromSelected: true, sourceStorage);
        }
        catch (Exception ex)
        {
            _dialogService.ShowMessageBox($"Script cannot be configured as it has compilation errors:\r\n{ex}", "Script Error");
        }
    }

    [RelayCommand]
    private void RenameScriptProfile()
    {
        if (!CanEditProfiles() || SelectedScriptProfile is not { Storage.Length: > 0 } profile)
            return;

        string? name = AskProfileName("Rename Options Profile", profile.Name);
        if (name is null || name == profile.Name)
            return;

        if (!ScriptOptionProfiles.Rename(ScriptKey, profile.Storage, name))
        {
            _dialogService.ShowMessageBox($"A profile named \"{name}\" already exists for this script.", "Options Profiles");
            return;
        }
        RefreshScriptProfiles(profile.Storage);
    }

    [RelayCommand]
    private void DeleteScriptProfile()
    {
        if (!CanEditProfiles() || SelectedScriptProfile is not { Storage.Length: > 0 } profile)
            return;

        if (_dialogService.ShowMessageBox($"Delete the options profile \"{profile.Name}\"?", "Options Profiles", true) != true)
            return;

        ScriptOptionProfiles.Delete(ScriptKey, profile.Storage);
        RefreshScriptProfiles(null);
        OnSelectedScriptProfileChanged(SelectedScriptProfile);
    }

    private bool CanEditProfiles()
    {
        if (string.IsNullOrWhiteSpace(ScriptManager.LoadedScript))
        {
            _dialogService.ShowMessageBox("No script is currently loaded. Please load a script to manage its options profiles.", "No Script Loaded");
            return false;
        }
        if (ScriptManager.ScriptRunning)
        {
            _dialogService.ShowMessageBox("Script currently running. Stop the script to change its options profiles.", "Script Running");
            return false;
        }
        return true;
    }

    private string? AskProfileName(string title, string current)
    {
        var dialog = new Skua.Shared.Avalonia.ViewModels.Dialogs.InputDialogViewModel(title, "Profile name:", "e.g., Group A", numericInputOnly: false) { DialogTextInput = current };
        if (_dialogService.ShowDialog(dialog) != true)
            return null;

        string name = dialog.DialogTextInput?.Trim() ?? string.Empty;
        if (name.Length == 0)
            return null;
        if (name.Equals(ScriptOptionProfiles.DefaultProfileName, StringComparison.OrdinalIgnoreCase))
        {
            _dialogService.ShowMessageBox($"\"{ScriptOptionProfiles.DefaultProfileName}\" is reserved for the script's own options.", "Options Profiles");
            return null;
        }
        return name;
    }

    private static string? CurrentUsername()
    {
        try
        {
            return Ioc.Default.GetService<IScriptOptionProfileResolver>()?.CurrentAccount;
        }
        catch
        {
            return null;
        }
    }

    private static string? NullIfEmpty(string? value) => string.IsNullOrEmpty(value) ? null : value;

    #endregion Option profiles

    private async void ToggleScript(ScriptLoaderViewModel recipient, ToggleScriptMessage message)
    {
        try
        {
            await recipient.ToggleScript();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.WriteLine($"ToggleScript failed: {ex}");
        }
    }

    private async void StartScript(ScriptLoaderViewModel recipient, StartScriptMessage message)
    {
        if (recipient.IsOtherAccount)
        {
            recipient.SendStartToAccount(message.Path);
            return;
        }

        ToggleScriptEnabled = false;

        try
        {
            bool startNew = false;
            string msgPathFileName = Path.GetFileName(message.Path) ?? string.Empty;
            string runningScriptMessage = $"Script {LoadedScript} is already running. Do you want to stop it?";

            if (ScriptManager.ScriptRunning)
            {
                if (!string.Equals(Path.GetFileName(ScriptManager.LoadedScript), msgPathFileName, StringComparison.OrdinalIgnoreCase))
                {
                    runningScriptMessage = $"{LoadedScript} is running. Do you want to stop it and start {msgPathFileName}?";
                    startNew = true;
                }

                DialogResult dialogResult = _dialogService.ShowMessageBox(runningScriptMessage, "Script Error", "No", "Yes");
                if (dialogResult.Text != "Yes")
                    return;

                await ScriptManager.StopScript();

                if (!startNew)
                    return;

                LoadedScript = msgPathFileName;
                await Task.Delay(5000);
            }
            else
            {
                LoadedScript = msgPathFileName;
            }

            await recipient.StartScriptAsync(message.Path);
        }
        catch (Exception ex)
        {
            _dialogService.ShowMessageBox($"Failed to start script: {ex.Message}", "Script Error");
        }
        finally
        {
            ToggleScriptEnabled = true;
            OnPropertyChanged(nameof(ToggleScriptText));
        }
    }

    private void EditScript(ScriptLoaderViewModel recipient, EditScriptMessage message)
    {
        recipient.EditScript(message.Path);
    }

    private void LoadScript(ScriptLoaderViewModel recipient, LoadScriptMessage message)
    {
        if (recipient.IsOtherAccount)
        {
            recipient.SendLoadToAccount(message.Path);
            return;
        }

        recipient.LoadScript(message.Path);
    }

    private void ScriptStopping(ScriptLoaderViewModel recipient, ScriptStoppingMessage message)
    {
        recipient.ToggleScriptEnabled = false;
        recipient.ScriptStatus = "Stopping...";
        OnPropertyChanged(nameof(ToggleScriptText));
    }

    private void ScriptStopped(ScriptLoaderViewModel recipient, ScriptStoppedMessage message)
    {
        recipient.ToggleScriptEnabled = true;
        recipient.ScriptStatus = "[Stopped]";
        if (!string.IsNullOrEmpty(recipient.ScriptManager.LoadedScript))
        {
            recipient.LoadedScript = Path.GetFileName(recipient.ScriptManager.LoadedScript) ?? string.Empty;
        }
        OnPropertyChanged(nameof(ToggleScriptText));
        OnPropertyChanged(nameof(TogglePauseScriptText));
        OnPropertyChanged(nameof(TogglePauseScriptIcon));
    }

    private void ScriptStarted(ScriptLoaderViewModel recipient, ScriptStartedMessage message)
    {
        recipient.ToggleScriptEnabled = true;
        recipient.ScriptStatus = "[Running]";
        if (!string.IsNullOrEmpty(recipient.ScriptManager.LoadedScript))
        {
            recipient.LoadedScript = Path.GetFileName(recipient.ScriptManager.LoadedScript) ?? string.Empty;
        }
        OnPropertyChanged(nameof(ToggleScriptText));
        OnPropertyChanged(nameof(TogglePauseScriptText));
        OnPropertyChanged(nameof(TogglePauseScriptIcon));
    }
}
