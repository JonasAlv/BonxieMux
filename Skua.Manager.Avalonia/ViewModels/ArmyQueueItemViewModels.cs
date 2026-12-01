using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Skua.Core.Interfaces;
using Skua.Core.Interfaces.ViewModels;
using Skua.Core.Models;
using System.Collections.ObjectModel;
using System.IO;

namespace Skua.Manager.Avalonia.ViewModels;

public partial class AccountPickerItemViewModel : ObservableObject
{
    public AccountPickerItemViewModel(IAccountItemViewModel account)
    {
        Account = account;
        Username = account.Username;
        DisplayName = account.DisplayOrUsername;
    }

    public IAccountItemViewModel Account { get; }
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
        string? scriptPath = null)
    {
        _username = username;
        _displayName = displayName;
        _fileDialogService = fileDialogService;
        _processService = processService;
        _scriptPath = scriptPath;
    }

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
        string initialDir = !string.IsNullOrWhiteSpace(ScriptPath) && File.Exists(ScriptPath)
            ? Path.GetDirectoryName(ScriptPath) ?? ClientFileSources.SkuaScriptsDIR
            : ClientFileSources.SkuaScriptsDIR;
        string? script = _fileDialogService.OpenFile(initialDir, "Script Files (*.cs)|*.cs|All Files (*.*)|*.*");
        if (!string.IsNullOrWhiteSpace(script))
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

    public ObservableCollection<ArmyQueueMemberViewModel> Members { get; }

    public bool HasStepScript => !string.IsNullOrWhiteSpace(StepScriptPath);

    public string DisplayStepScriptName => HasStepScript
        ? Path.GetFileName(StepScriptPath)
        : string.Empty;

    [RelayCommand]
    private void BrowseStepScript()
    {
        string initialDir = !string.IsNullOrWhiteSpace(StepScriptPath) && File.Exists(StepScriptPath)
            ? Path.GetDirectoryName(StepScriptPath) ?? ClientFileSources.SkuaScriptsDIR
            : ClientFileSources.SkuaScriptsDIR;
        string? script = _fileDialogService.OpenFile(initialDir, "Script Files (*.cs)|*.cs|All Files (*.*)|*.*");
        if (!string.IsNullOrWhiteSpace(script))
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
