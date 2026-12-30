using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using CommunityToolkit.Mvvm.DependencyInjection;
using Skua.App.Avalonia.Services;
using Skua.App.Avalonia.Services.Host;
using Skua.App.Avalonia.Views.Dialogs;
using Skua.Backend.Army;
using Skua.Backend.Ipc;
using Skua.Core.Interfaces;
using Skua.Shared.Avalonia.Controls.Shell;
using Skua.Shared.Avalonia.Theming;
using Skua.Shared.Avalonia.ViewModels;
using Skua.Shared.Avalonia.ViewModels.ScriptRepo;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Skua.App.Avalonia.Views;

public partial class TabbedHostWindow : IHostTabRegistry
{
    private readonly HostArmyJumpStore _armyJumpStore = new();
    private ArmyControlCoordinator? _armyCoordinator;

    private ArmyControlCoordinator ArmyCoordinator => _armyCoordinator ??= new ArmyControlCoordinator(
        _armyJumpStore,
        Ioc.Default.GetRequiredService<IDialogService>(),
        Ioc.Default.GetRequiredService<IWindowService>(),
        Ioc.Default.GetService<IScriptServers>(),
        () => Ioc.Default.GetRequiredService<ScriptSchedulerViewModel>(),
        () => Ioc.Default.GetRequiredService<ScriptRepoViewModel>(),
        this);

    IEnumerable<IntPtr> IHostTabRegistry.ChildHandles =>
        _tabs.Values.Where(i => i.ChildHwnd != IntPtr.Zero).Select(i => i.ChildHwnd);

    int IHostTabRegistry.CountUnauthenticatedChildren() =>
        _tabs.Values.Count(i => i.ChildHwnd != IntPtr.Zero && SendChildMessage(i, (uint)SkuaIpcMessages.CheckLogin, IntPtr.Zero, IntPtr.Zero).ToInt32() == 0);

    void IHostTabRegistry.PostBusMessage(IntPtr childHwnd, HostToChildMessage message) =>
        PostChildBusMessage(childHwnd, message);

    void IHostTabRegistry.PostIpcMessage(IntPtr childHwnd, uint msg, IntPtr wParam, IntPtr lParam) =>
        PostChildMessage(childHwnd, msg, wParam, lParam);

    IReadOnlyList<string> IHostTabRegistry.GetLoggedInPlayers()
    {
        SyncTabTitles();
        return _tabs
            .Select(entry => GetTabLoggedInUsername(entry.Key, entry.Value, GetTabTitle(entry.Key)))
            .Where(username => !string.IsNullOrWhiteSpace(username))
            .Select(username => username!.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(username => username, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    ArmyClientLocation? IHostTabRegistry.GetSelectedClientLocation()
    {
        if (InstancesTabControl.SelectedItem is TabItem selectedTab
            && _tabs.TryGetValue(selectedTab, out TabInfo? selectedInfo)
            && selectedInfo.Process != null
            && _armyJumpStore.LatestClientLocations.TryGetValue(selectedInfo.Process.Id, out ArmyClientLocation? location))
        {
            return location;
        }
        return null;
    }

    private void OnArmySchedulerStart(ScriptSchedulerViewModel.ArmySchedulerMessage m)
        => ArmyCoordinator.StartArmyScheduler(m);

    private void OnArmySchedulerStop(ScriptSchedulerViewModel.ArmySchedulerStopMessage m)
        => ArmyCoordinator.StopArmyScheduler(m);

    private void MenuItem_ArmyScheduler_Click(object? sender, RoutedEventArgs e)
        => ArmyCoordinator.OpenArmyScheduler();

    private async void MenuItem_StartAllScripts_Click(object? sender, RoutedEventArgs e)
    {
        if (MenuStartScripts != null) MenuStartScripts.IsEnabled = false;
        if (MenuStopScripts != null) MenuStopScripts.IsEnabled = false;

        ArmyCoordinator.SetScriptsRunning(true);
        await Task.Delay(2000);

        if (MenuStartScripts != null) MenuStartScripts.IsEnabled = true;
        if (MenuStopScripts != null) MenuStopScripts.IsEnabled = true;
    }

    private async void MenuItem_StopAllScripts_Click(object? sender, RoutedEventArgs e)
    {
        if (MenuStartScripts != null) MenuStartScripts.IsEnabled = false;
        if (MenuStopScripts != null) MenuStopScripts.IsEnabled = false;

        ArmyCoordinator.SetScriptsRunning(false);
        await Task.Delay(4000);

        if (MenuStartScripts != null) MenuStartScripts.IsEnabled = true;
        if (MenuStopScripts != null) MenuStopScripts.IsEnabled = true;
    }

    private async void MenuItem_StartAutoAttackAll_Click(object? sender, RoutedEventArgs e)
    {
        if (MenuStartAutoAttack != null) MenuStartAutoAttack.IsEnabled = false;
        if (MenuStopAutoAttack != null) MenuStopAutoAttack.IsEnabled = false;

        ArmyCoordinator.SetAutoAttack(true);
        await Task.Delay(2000);

        if (MenuStartAutoAttack != null) MenuStartAutoAttack.IsEnabled = true;
        if (MenuStopAutoAttack != null) MenuStopAutoAttack.IsEnabled = true;
    }

    private async void MenuItem_StopAutoAttackAll_Click(object? sender, RoutedEventArgs e)
    {
        if (MenuStartAutoAttack != null) MenuStartAutoAttack.IsEnabled = false;
        if (MenuStopAutoAttack != null) MenuStopAutoAttack.IsEnabled = false;

        ArmyCoordinator.SetAutoAttack(false);
        await Task.Delay(2000);

        if (MenuStartAutoAttack != null) MenuStartAutoAttack.IsEnabled = true;
        if (MenuStopAutoAttack != null) MenuStopAutoAttack.IsEnabled = true;
    }

    private void BroadcastScriptAction(string scriptPath)
        => ArmyCoordinator.BroadcastScript(scriptPath);

    private void MenuItem_LoadScriptAll_Click(object? sender, RoutedEventArgs e)
        => ArmyCoordinator.OpenScriptRepo();

    private async void MenuItem_LoginAll_Click(object? sender, RoutedEventArgs e)
    {
        var menuItem = sender as MenuItem;
        string originalHeader = menuItem?.Header?.ToString() ?? "Login All Clients";
        if (menuItem != null) menuItem.IsEnabled = false;

        await ArmyCoordinator.LoginAllAsync((count, total) =>
        {
            if (menuItem != null)
                menuItem.Header = $"Logging in... ({count}/{total})";
        });

        if (menuItem != null)
        {
            menuItem.Header = originalHeader;
            menuItem.IsEnabled = true;
        }
    }

    private void MenuItem_LogoutAll_Click(object? sender, RoutedEventArgs e)
        => ArmyCoordinator.LogoutAll();

    private async void MenuItem_SaveAllLogs_Click(object? sender, RoutedEventArgs e)
    {
        var dialogService = Ioc.Default.GetRequiredService<IDialogService>();

        static bool IsProcessRunning(System.Diagnostics.Process p)
        {
            try { return !p.HasExited; } catch { return false; }
        }

        List<(int ProcessId, int Position, System.Diagnostics.Process Process)> CollectTargets()
        {
            List<(int ProcessId, int Position, System.Diagnostics.Process Process)> found = new();
            int position = 0;
            foreach (TabItem tab in InstancesTabControl.Items.OfType<TabItem>())
            {
                if (!_tabs.TryGetValue(tab, out TabInfo? info))
                    continue;
                position++;
                if (info.Process is { } process && IsProcessRunning(process))
                    found.Add((process.Id, position, process));
            }
            return found;
        }

        int? token = null;
        if (MenuSaveAllLogs != null) MenuSaveAllLogs.IsEnabled = false;
        try
        {
            if (CollectTargets().Count == 0)
            {
                dialogService.ShowMessageBox("There are no open clients in this window.", "Save All Logs");
                return;
            }

            var folders = await StorageProvider.OpenFolderPickerAsync(new global::Avalonia.Platform.Storage.FolderPickerOpenOptions
            {
                Title = "Choose where to save the logs",
                AllowMultiple = false
            });
            var pickedFolder = folders.FirstOrDefault();
            if (pickedFolder is null)
                return;
            string? baseFolder = global::Avalonia.Platform.Storage.StorageProviderExtensions.TryGetLocalPath(pickedFolder);
            if (string.IsNullOrWhiteSpace(baseFolder))
                return;

            var clients = CollectTargets();
            if (clients.Count == 0)
            {
                dialogService.ShowMessageBox("There are no open clients in this window.", "Save All Logs");
                return;
            }

            string folder = Skua.Core.Services.ScriptLogExport.CreateExportFolder(baseFolder);
            int exportToken = Skua.Core.Services.ScriptLogExport.CreateRequest(folder);
            token = exportToken;

            foreach (var c in clients)
                TabIpc.SendBusMessage(c.ProcessId, new ExportScriptLogsMessage(exportToken, c.Position));

            var targets = clients.Select(c => new Skua.Core.Services.ScriptLogExport.Target(c.Position, () => IsProcessRunning(c.Process))).ToList();
            var result = await Skua.Core.Services.ScriptLogExport.WaitAsync(folder, targets, TimeSpan.FromSeconds(10));

            dialogService.ShowMessageBox(
                result.IsComplete
                    ? $"Saved {result.Saved} of {result.Total} logs to:\n{folder}"
                    : $"Saved {result.Saved} of {result.Total} logs (some clients did not respond or failed) to:\n{folder}",
                "Save All Logs");
        }
        catch (Exception ex)
        {
            dialogService.ShowMessageBox($"Failed to save logs: {ex.Message}", "Save All Logs");
        }
        finally
        {
            if (token is int activeToken)
                Skua.Core.Services.ScriptLogExport.DeleteRequest(activeToken);
            if (MenuSaveAllLogs != null) MenuSaveAllLogs.IsEnabled = true;
        }
    }

    private async void MenuItem_MapTravel_Click(object? sender, RoutedEventArgs e)
    {
        ModalDialogWindow dialog = new("Map Travel", 640)
        {
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            CanResize = false
        };
        ArmyMapTravelView view = new();

        void RefreshHistory() => view.RefreshHistory(_armyJumpStore.History.Select(item => item.DisplayName));
        void RefreshPresets(int selectedIndex = 0) => view.RefreshPresets(_armyJumpStore.Presets.Select(item => $"{item.Name} — {item.DisplayName}"), selectedIndex);

        view.JumpHistoryClicked += index =>
        {
            if (index >= 0 && index < _armyJumpStore.History.Count)
                ArmyCoordinator.JumpToDestination(_armyJumpStore.History[index]);
        };
        view.ClearHistoryClicked += () =>
        {
            ArmyCoordinator.ClearHistory();
            RefreshHistory();
        };
        view.JumpPresetClicked += index =>
        {
            if (index >= 0 && index < _armyJumpStore.Presets.Count)
                ArmyCoordinator.JumpToDestination(_armyJumpStore.Presets[index]);
        };
        view.CreatePresetClicked += async () =>
        {
            dialog.Hide();
            await OpenJumpMapPresetEditor(null);
            RefreshPresets(_armyJumpStore.Presets.Count - 1);
            dialog.Show();
        };
        view.EditPresetClicked += async index =>
        {
            if (index < 0 || index >= _armyJumpStore.Presets.Count)
                return;
            ArmyJumpDestination selectedPreset = _armyJumpStore.Presets[index];
            dialog.Hide();
            await OpenJumpMapPresetEditor(selectedPreset);
            RefreshPresets(index);
            dialog.Show();
        };
        view.DeletePresetClicked += index =>
        {
            ArmyCoordinator.DeletePresetAt(index);
            RefreshPresets(index);
        };

        dialog.AddButton("Jump to Map / Cell...", () =>
        {
            dialog.Hide();
            ArmyCoordinator.PromptJumpMap();
            dialog.Show();
        }, minWidth: 140);
        dialog.AddButton("Close", () => dialog.Close(), isCancel: true);

        RefreshHistory();
        RefreshPresets();
        dialog.SetBody(view);
        await dialog.ShowDialog(this);
    }

    private void MenuItem_JumpMap_Click(object? sender, RoutedEventArgs e)
        => ArmyCoordinator.PromptJumpMap();

    private async Task<(bool Confirmed, int SelectedIndex, string SelectedText)> ShowArmyComboDialogAsync(
        string title,
        string prompt,
        IReadOnlyList<string> items,
        string? selectedItem,
        bool isEditable,
        string confirmText,
        double width = 440,
        double confirmMinWidth = 84,
        string? leftActionText = null,
        Action<ModalDialogWindow>? onLeftAction = null)
    {
        ModalDialogWindow dialog = new(title, width)
        {
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            CanResize = false
        };

        ComboBox picker = new()
        {
            ItemsSource = items,
            IsEditable = isEditable,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        if (selectedItem is not null)
        {
            picker.SelectedItem = selectedItem;
            if (isEditable)
                picker.Text = selectedItem;
        }
        else if (items.Count > 0)
        {
            picker.SelectedIndex = 0;
        }

        if (!string.IsNullOrWhiteSpace(leftActionText) && onLeftAction is not null)
        {
            Button leftBtn = new() { Content = leftActionText, MinWidth = 100, Classes = { "skua-button" } };
            leftBtn.Click += (_, _) => onLeftAction(dialog);
            dialog.SetLeftFooter(leftBtn);
        }

        dialog.AddButton("Cancel", () => dialog.Close(false), isCancel: true);
        dialog.AddButton(confirmText, () => dialog.Close(true), isPrimary: true, isDefault: true, minWidth: confirmMinWidth);

        dialog.SetBody(new StackPanel
        {
            Spacing = UiTokens.GetDouble(UiTokens.UiGapLg, 12),
            Children = { ModalDialogWindow.CreateBodyText(prompt), picker }
        });

        bool? confirmed = await dialog.ShowDialog<bool?>(this);
        string text = isEditable ? (picker.Text ?? string.Empty) : (picker.SelectedItem?.ToString() ?? string.Empty);
        return (confirmed == true, picker.SelectedIndex, text.Trim());
    }

    private async void MenuItem_JumpMapHistory_Click(object? sender, RoutedEventArgs e)
    {
        if (_armyJumpStore.History.Count == 0)
        {
            ArmyCoordinator.ShowMessage("No recently visited maps yet. Maps will appear here as your open clients travel.", "Jump Map History");
            return;
        }

        List<ArmyJumpDestination> history = _armyJumpStore.History.ToList();
        var (confirmed, selectedIndex, _) = await ShowArmyComboDialogAsync(
            "Jump to Recent Destination",
            "Select a recent map, room and cell:",
            history.Select(item => item.DisplayName).ToList(),
            null,
            isEditable: false,
            confirmText: "Jump",
            leftActionText: "Clear History",
            onLeftAction: dlg =>
            {
                ArmyCoordinator.ClearHistory();
                dlg.Close(false);
            });

        if (!confirmed || selectedIndex < 0 || selectedIndex >= history.Count)
            return;

        ArmyCoordinator.JumpToDestination(history[selectedIndex]);
    }

    private async void MenuItem_SaveJumpMapPreset_Click(object? sender, RoutedEventArgs e)
        => await OpenJumpMapPresetEditor(null);

    private async Task OpenJumpMapPresetEditor(ArmyJumpDestination? existingPreset)
    {
        ModalDialogWindow dialog = new(existingPreset == null ? "Create Map Preset" : "Edit Map Preset", 460)
        {
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            CanResize = false
        };

        ArmyMapPresetEditorView view = new()
        {
            PresetName = existingPreset?.Name ?? string.Empty,
            MapName = existingPreset?.Map ?? string.Empty,
            RoomNumber = existingPreset?.Room ?? string.Empty,
            CellName = existingPreset?.Cell ?? "Enter",
            PadName = existingPreset?.Pad ?? "Spawn"
        };

        if (existingPreset == null)
        {
            ArmyClientLocation? currentLocation = ArmyCoordinator.GetRecentSelectedClientLocation();
            if (currentLocation != null)
            {
                view.MapName = currentLocation.Map;
                view.RoomNumber = currentLocation.Room;
                view.CellName = currentLocation.Cell;
                view.PadName = currentLocation.Pad;
                view.PresetName = currentLocation.Map + (string.IsNullOrWhiteSpace(currentLocation.Room) ? "" : "-" + currentLocation.Room);
            }
        }

        view.UseCurrentLocationClicked += () =>
        {
            ArmyClientLocation? location = ArmyCoordinator.GetRecentSelectedClientLocation();
            if (location == null)
            {
                ArmyCoordinator.ShowMessage("The selected client has not reported a current location yet. Log in and wait a moment, then try again.", "Current Location");
                return;
            }

            view.MapName = location.Map;
            view.RoomNumber = location.Room;
            view.CellName = location.Cell;
            view.PadName = location.Pad;
            if (string.IsNullOrWhiteSpace(view.PresetName))
                view.PresetName = location.Map + (string.IsNullOrWhiteSpace(location.Room) ? "" : "-" + location.Room);
        };

        dialog.AddButton("Cancel", () => dialog.Close(false), isCancel: true);
        dialog.AddButton("Save Preset", () =>
        {
            if (ArmyCoordinator.TrySavePreset(existingPreset, view.PresetName, view.MapName, view.RoomNumber, view.CellName, view.PadName))
                dialog.Close(true);
        }, isPrimary: true, isDefault: true, minWidth: 100);

        dialog.SetBody(view);
        await dialog.ShowDialog<bool?>(this);
    }

    private async void MenuItem_JumpMapPreset_Click(object? sender, RoutedEventArgs e)
    {
        if (_armyJumpStore.Presets.Count == 0)
        {
            ArmyCoordinator.ShowMessage("No map presets saved yet. Use Save Current Map as Preset to add one.", "Map Presets");
            return;
        }

        List<ArmyJumpDestination> presets = _armyJumpStore.Presets.ToList();
        var (confirmed, selectedIndex, _) = await ShowArmyComboDialogAsync(
            "Jump to Map Preset",
            "Select a saved map, room and cell preset:",
            presets.Select(item => $"{item.Name} — {item.DisplayName}").ToList(),
            null,
            isEditable: false,
            confirmText: "Jump");

        if (!confirmed || selectedIndex < 0 || selectedIndex >= presets.Count)
            return;

        ArmyCoordinator.JumpToDestination(presets[selectedIndex]);
    }

    private async void MenuItem_ManageJumpMapPresets_Click(object? sender, RoutedEventArgs e)
    {
        ModalDialogWindow dialog = new("Manage Map Presets", 600)
        {
            MinHeight = 280,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            CanResize = false
        };

        ArmyManagePresetsView view = new();

        void UpdateDestination(int index)
        {
            view.SetDestinationSummary(index >= 0 && index < _armyJumpStore.Presets.Count
                ? $"Destination: {_armyJumpStore.Presets[index].DisplayName}"
                : "No preset selected.");
        }

        Button? editButton = null;
        Button? deleteButton = null;

        void RefreshPresets(int selectedIndex)
        {
            view.RefreshPresets(_armyJumpStore.Presets.Select(item => $"{item.Name} — {item.DisplayName}"), selectedIndex);
            bool hasPresets = _armyJumpStore.Presets.Count > 0;
            if (editButton != null) editButton.IsEnabled = hasPresets;
            if (deleteButton != null) deleteButton.IsEnabled = hasPresets;
            UpdateDestination(view.SelectedIndex);
        }

        view.SelectionChangedIndex += UpdateDestination;

        dialog.AddButton("Create Preset...", async () =>
        {
            dialog.Hide();
            await OpenJumpMapPresetEditor(null);
            dialog.Show();
            RefreshPresets(_armyJumpStore.Presets.Count - 1);
        }, minWidth: 110);

        editButton = dialog.AddButton("Edit Selected...", async () =>
        {
            int index = view.SelectedIndex;
            if (index < 0 || index >= _armyJumpStore.Presets.Count)
                return;

            ArmyJumpDestination selectedPreset = _armyJumpStore.Presets[index];
            dialog.Hide();
            await OpenJumpMapPresetEditor(selectedPreset);
            dialog.Show();
            RefreshPresets(index);
        }, minWidth: 110);

        deleteButton = dialog.AddButton("Delete Selected", () =>
        {
            int index = view.SelectedIndex;
            ArmyCoordinator.DeletePresetAt(index);
            RefreshPresets(index);
        }, minWidth: 120);

        dialog.AddButton("Close", () => dialog.Close(), isCancel: true);

        RefreshPresets(_armyJumpStore.Presets.Count > 0 ? 0 : -1);
        dialog.SetBody(view);
        await dialog.ShowDialog(this);
    }

    private async void MenuItem_JumpPlayer_Click(object? sender, RoutedEventArgs e)
    {
        IReadOnlyList<string> players = ArmyCoordinator.GetAvailablePlayers();
        if (players.Count == 0)
        {
            ArmyCoordinator.ShowMessage("No logged-in player names were found in the open client tabs. Log in to at least one tab and try again.", "Jump All to Player");
            return;
        }

        string initialPlayer = players.FirstOrDefault(player => player.Equals(_armyJumpStore.LastJumpPlayer, StringComparison.OrdinalIgnoreCase)) ?? players[0];
        var (confirmed, _, targetPlayer) = await ShowArmyComboDialogAsync(
            "Jump Army to Player",
            "Select a player from the open client tabs:",
            players,
            initialPlayer,
            isEditable: true,
            confirmText: "Jump",
            width: 360);

        if (!confirmed || string.IsNullOrWhiteSpace(targetPlayer))
            return;

        ArmyCoordinator.JumpToPlayer(targetPlayer);
    }

    private string GetTabTitle(TabItem tab)
    {
        if (_tabs.TryGetValue(tab, out TabInfo? info) && !string.IsNullOrWhiteSpace(info.TitleBlock?.Text))
            return info.TitleBlock.Text;
        if (tab.Header is StackPanel headerPanel)
        {
            var text = headerPanel.Children.OfType<TextBlock>().FirstOrDefault(block => block.Text != "✕")?.Text;
            if (!string.IsNullOrWhiteSpace(text)) return text;
        }
        string? headerStr = tab.Header?.ToString();
        return !string.IsNullOrWhiteSpace(headerStr) ? headerStr : "Skua Client";
    }

    private void MenuItem_JumpHouse_Click(object? sender, RoutedEventArgs e)
        => ArmyCoordinator.JumpHouseAll();

    private async void MenuItem_ChangeServerAll_Click(object? sender, RoutedEventArgs e)
    {
        List<string>? serverNames = await ArmyCoordinator.LoadOnlineServerNamesAsync();
        if (serverNames == null)
            return;

        string initialServer = serverNames.FirstOrDefault(name => name.Equals("Artix", StringComparison.OrdinalIgnoreCase)) ?? serverNames[0];
        var (confirmed, _, targetServer) = await ShowArmyComboDialogAsync(
            "Change Server for All",
            "Select the server for all open clients:",
            serverNames,
            initialServer,
            isEditable: false,
            confirmText: "Change Server",
            width: 360,
            confirmMinWidth: 110);

        if (!confirmed || string.IsNullOrWhiteSpace(targetServer))
            return;

        ArmyCoordinator.BroadcastServerChange(targetServer);
    }

    private void MenuItem_AcceptQuest_Click(object? sender, RoutedEventArgs e)
        => ArmyCoordinator.PromptAcceptQuest();
}
