using Skua.Core.Interfaces;
using System;
using System.IO;
using System.Threading.Tasks;

namespace Skua.Manager.Avalonia.Services.Scripts;

/// <summary>
/// Single deep helper for compiling and configuring a script's options.
/// </summary>
public sealed class ScriptConfigLauncher : IScriptConfigLauncher
{
    private readonly IScriptManager _scriptManager;
    private readonly IDialogService _dialogService;

    public ScriptConfigLauncher(IScriptManager scriptManager, IDialogService dialogService)
    {
        _scriptManager = scriptManager;
        _dialogService = dialogService;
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
}
