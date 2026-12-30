using Skua.Core.Interfaces;
using Skua.Core.Models;
using System;
using System.IO;
using System.Threading.Tasks;

namespace Skua.Manager.Avalonia.Services.Scripts;

/// <summary>
/// Single deep helper for picking, compiling, and configuring a script's options.
/// </summary>
public sealed class ScriptConfigLauncher : IScriptConfigLauncher
{
    private readonly IScriptManager _scriptManager;
    private readonly IDialogService _dialogService;
    private readonly IFileDialogService _fileDialogService;

    public ScriptConfigLauncher(
        IScriptManager scriptManager,
        IDialogService dialogService,
        IFileDialogService fileDialogService)
    {
        _scriptManager = scriptManager;
        _dialogService = dialogService;
        _fileDialogService = fileDialogService;
    }

    public string? PickScriptFile(string? currentPath = null) =>
        PickScriptFile(_fileDialogService, currentPath);

    public static string? PickScriptFile(IFileDialogService fileDialogService, string? currentPath = null)
    {
        string initialDir = !string.IsNullOrWhiteSpace(currentPath) && File.Exists(currentPath)
            ? Path.GetDirectoryName(currentPath) ?? ClientFileSources.SkuaScriptsDIR
            : ClientFileSources.SkuaScriptsDIR;
        string? file = fileDialogService.OpenFile(initialDir, "Script Files (*.cs)|*.cs|All Files (*.*)|*.*");
        return string.IsNullOrWhiteSpace(file) ? null : file;
    }

    public async Task ConfigureScriptAsync(string? scriptPath, string? overrideStorage = null)
    {
        if (string.IsNullOrWhiteSpace(scriptPath))
        {
            _dialogService.ShowMessageBox("Please select a script first.", "No Script Selected");
            return;
        }

        if (!File.Exists(scriptPath))
        {
            _dialogService.ShowMessageBox($"Script file not found:\n{scriptPath}", "Script Not Found");
            return;
        }

        try
        {
            _scriptManager.OverrideStorage = overrideStorage;
            _scriptManager.SetLoadedScript(scriptPath);
            object? compiled = await Task.Run(() => _scriptManager.Compile(File.ReadAllText(scriptPath)));
            if (compiled is null)
            {
                _dialogService.ShowMessageBox("Failed to compile script for configuration.", "Script Error");
                return;
            }

            _scriptManager.LoadScriptConfig(compiled);
            IScriptOptionContainer? config = _scriptManager.Config;
            if (config != null && (config.Options.Count > 0 || config.MultipleOptions.Count > 0))
            {
                config.Configure();
            }
            else
            {
                _dialogService.ShowMessageBox("The loaded script has no options to configure.", "No Options");
            }
        }
        catch (Exception ex)
        {
            _dialogService.ShowMessageBox($"Script cannot be configured as it has compilation errors:\n{ex.Message}", "Script Error");
        }
        finally
        {
            _scriptManager.OverrideStorage = null;
        }
    }

    public Task ConfigureProfileAsync(string scriptPath, string? profileValue, string? copyFromValue = null)
        => Skua.Shared.Avalonia.Services.ScriptOptionProfiles.ConfigureAsync(_scriptManager, _dialogService, scriptPath, profileValue, copyFromValue);
}
