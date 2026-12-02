using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Skua.Core.Interfaces;
using Skua.Core.Messaging;
using Skua.Core.Models;
using Skua.Shared.Avalonia.ViewModels;
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Skua.Manager.Avalonia.ViewModels;

public partial class ScriptUpdaterViewModel : BotControlViewModelBase
{
    public ScriptUpdaterViewModel(IGetScriptsService scriptsService)
        : base("Scripts")
    {
        _scriptsService = scriptsService;
        _progress = new Progress<string>(p => ProgressStatus = p);
        RegisterMessageHandler();
    }

    private readonly IGetScriptsService _scriptsService;
    private readonly IProgress<string> _progress;
    private bool _messageRegistered;

    [ObservableProperty]
    private string _status = "Ready to update scripts.";

    [ObservableProperty]
    private string? _progressStatus = null;

    [ObservableProperty]
    private bool _isBusy;

    protected override void OnActivated()
    {
        RegisterMessageHandler();
        base.OnActivated();
    }

    private void RegisterMessageHandler()
    {
        if (_messageRegistered)
            return;

        StrongReferenceMessenger.Default.Register<ScriptUpdaterViewModel, UpdateScriptsMessage>(this, ReceiveUpdateScriptsMessage);
        _messageRegistered = true;
    }

    private async void ReceiveUpdateScriptsMessage(ScriptUpdaterViewModel recipient, UpdateScriptsMessage message)
    {
        try
        {
            if (message.Reset)
            {
                await recipient.ResetScripts(default);
                return;
            }

            await recipient.UpdateScripts(default);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.WriteLine($"[ScriptUpdaterViewModel] ReceiveUpdateScriptsMessage failed: {ex}");
        }
    }

    [RelayCommand]
    public async Task ResetScripts(CancellationToken token)
    {
        if (IsBusy) return;
        IsBusy = true;
        Status = "Resetting scripts...";
        try
        {
            string skuaPath = ClientFileSources.SkuaScriptsDIR;
            
            await Task.Run(async () =>
            {
                int retries = 5;
                while (retries > 0)
                {
                    try
                    {
                        if (Directory.Exists(skuaPath))
                            Directory.Move(skuaPath, $"{skuaPath}-old-{DateTime.Now:yyyyMMdd-HHmmss}");
                        break;
                    }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                    {
                        retries--;
                        if (retries == 0) throw;

                        await Task.Delay(300, token);
                    }
                }

                if (!Directory.Exists(skuaPath))
                    Directory.CreateDirectory(skuaPath);

                if (File.Exists(ClientFileSources.SkuaScriptsCommitFile))
                    File.Delete(ClientFileSources.SkuaScriptsCommitFile);
            }, token);

            await UpdateScriptsCore(token);
        }
        catch (Exception ex)
        {
            Status = $"Error resetting scripts: {ex.Message}";
            IsBusy = false;
        }
    }

    [RelayCommand]
    public async Task UpdateScripts(CancellationToken token)
    {
        if (IsBusy) return;
        IsBusy = true;
        Status = "Updating scripts...";
        try
        {
            await UpdateScriptsCore(token);
        }
        catch (Exception ex)
        {
            Status = $"Error updating scripts: {ex.Message}";
            IsBusy = false;
        }
    }

    private async Task UpdateScriptsCore(CancellationToken token)
    {
        try
        {
            await _scriptsService.RefreshScriptsAsync(_progress, token);

            int count = await _scriptsService.DownloadAllWhereAsync(s => !s.Downloaded || s.Outdated, _progress, token);

            ProgressStatus = "Updating skills, quests, and junk data...";
            await Task.WhenAll(
                _scriptsService.UpdateSkillSetsFile(),
                _scriptsService.UpdateQuestDataFile(),
                _scriptsService.UpdateJunkItemsFile());

            ProgressStatus = count > 0
                ? $"Downloaded {count} script(s) and refreshed data files."
                : "All scripts and data files are up to date.";
            Status = "Scripts are up to date.";
        }
        catch (OperationCanceledException)
        {
            ProgressStatus = "Task cancelled.";
            Status = "Update cancelled.";
        }
        catch (Exception ex)
        {
            ProgressStatus = "Error occurred.";
            Status = $"Error: {ex.Message}";
        }
        finally
        {
            await Task.Delay(1000);
            IsBusy = false;
            ProgressStatus = null;
        }
    }
}
