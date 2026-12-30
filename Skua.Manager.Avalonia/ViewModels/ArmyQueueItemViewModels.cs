using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Skua.Core.Interfaces;
using Skua.Core.Models;
using Skua.Manager.Avalonia.Services.Scripts;
using System.Collections.ObjectModel;
using System.IO;

namespace Skua.Manager.Avalonia.ViewModels;

public partial class AccountPickerItemViewModel : ObservableObject
{
    public AccountPickerItemViewModel(string username, string displayName)
    {
        Username = username;
        DisplayName = displayName;
    }

    public string Username { get; }
    public string DisplayName { get; }

    [ObservableProperty]
    private bool _isSelected;
}

public partial class ArmyQueueMemberViewModel : ObservableObject
{
    private readonly IFileDialogService _fileDialogService;
    private readonly IProcessService? _processService;

    public ArmyQueueMemberViewModel(
        string username,
        string displayName,
        IFileDialogService fileDialogService,
        IProcessService? processService = null,
        string? scriptPath = null,
        string? optionsProfile = null)
    {
        _username = username;
        _displayName = displayName;
        _fileDialogService = fileDialogService;
        _processService = processService;
        _scriptPath = scriptPath;
        OptionsProfile.SetScript(scriptPath, keepValue: optionsProfile is not null);
        if (optionsProfile is not null)
            OptionsProfile.Select(optionsProfile);
    }

    public Skua.Shared.Avalonia.ViewModels.ScriptOptionProfilePickerViewModel OptionsProfile { get; } = new("Own options");

    public string? OptionsProfileValue => OptionsProfile.Value;

    partial void OnScriptPathChanged(string? value) => OptionsProfile.SetScript(value);

    [ObservableProperty]
    private string _username;

    [ObservableProperty]
    private string _displayName;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DisplayScriptName))]
    [NotifyPropertyChangedFor(nameof(HasCustomScript))]
    private string? _scriptPath;

    [ObservableProperty]
    private string _runtimeStatus = "Idle";

    [ObservableProperty]
    private int? _processId;

    public string DisplayOrUsername => string.IsNullOrWhiteSpace(DisplayName) ? Username : DisplayName;

    public bool HasCustomScript => !string.IsNullOrWhiteSpace(ScriptPath);

    public string DisplayScriptName => HasCustomScript
        ? Path.GetFileName(ScriptPath)
        : "(Uses Squad Script)";

    [RelayCommand]
    private void BrowseScript()
    {
        if (ScriptConfigLauncher.PickScriptFile(_fileDialogService, ScriptPath) is { } script)
            ScriptPath = script;
    }

    [RelayCommand]
    private void OpenScriptsFolder()
    {
        _processService?.OpenFolder(ClientFileSources.SkuaScriptsDIR);
    }

    [RelayCommand]
    private void ClearScript()
    {
        ScriptPath = null;
    }
}

public partial class ArmyQueueStepViewModel : ObservableObject
{
    private readonly IFileDialogService _fileDialogService;
    private readonly IProcessService? _processService;

    public ArmyQueueStepViewModel(
        IFileDialogService fileDialogService,
        IProcessService? processService = null,
        string name = "Squad 1")
    {
        _fileDialogService = fileDialogService;
        _processService = processService;
        _name = name;
        Members = new ObservableCollection<ArmyQueueMemberViewModel>();
    }

    [ObservableProperty]
    private string _name;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DisplayStepScriptName))]
    [NotifyPropertyChangedFor(nameof(HasStepScript))]
    private string? _stepScriptPath;

    [ObservableProperty]
    private string _stepStatus = "Pending";

    public Skua.Shared.Avalonia.ViewModels.ScriptOptionProfilePickerViewModel OptionsProfile { get; } = new("Squad options");

    public string? OptionsProfileValue
    {
        get => OptionsProfile.Value;
        init => OptionsProfile.Select(value);
    }

    partial void OnStepScriptPathChanged(string? value) => OptionsProfile.SetScript(value);

    public ObservableCollection<ArmyQueueMemberViewModel> Members { get; }

    public bool HasStepScript => !string.IsNullOrWhiteSpace(StepScriptPath);

    public string DisplayStepScriptName => HasStepScript
        ? Path.GetFileName(StepScriptPath)
        : string.Empty;

    [RelayCommand]
    private void BrowseStepScript()
    {
        if (ScriptConfigLauncher.PickScriptFile(_fileDialogService, StepScriptPath) is { } script)
            StepScriptPath = script;
    }

    [RelayCommand]
    private void OpenScriptsFolder()
    {
        _processService?.OpenFolder(ClientFileSources.SkuaScriptsDIR);
    }

    [RelayCommand]
    private void ClearStepScript()
    {
        StepScriptPath = null;
    }
}
