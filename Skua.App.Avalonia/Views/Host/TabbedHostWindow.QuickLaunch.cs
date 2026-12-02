using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Skua.App.Avalonia.Services.Host;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Skua.App.Avalonia.Views;

public partial class TabbedHostWindow : IQuickLaunchHost
{
    private QuickLaunchPopupController? _quickLaunchController;

    private QuickLaunchPopupController EnsureQuickLaunchController()
    {
        return _quickLaunchController ??= new QuickLaunchPopupController(
            this,
            new QuickLaunchPopupViewRefs(
                AccountLaunchToggle,
                AccountQuickLaunchSearch,
                AccountQuickLaunchGroupCombo,
                AccountQuickLaunchGroupButton,
                AccountQuickLaunchGroupNewWindowButton,
                AccountQuickLaunchCountText,
                AccountQuickLaunchRows,
                AccountQuickLaunchEmptyText,
                AccountQuickLaunchSelectionText,
                AccountQuickLaunchLaunchButton,
                AccountQuickLaunchNewWindowButton,
                AccountQuickLaunchRetryButton,
                AccountQuickLaunchProgressPanel,
                AccountQuickLaunchProgressBar,
                AccountQuickLaunchProgressText),
            this,
            CommunityToolkit.Mvvm.DependencyInjection.Ioc.Default.GetService<Skua.Core.Interfaces.ISettingsService>());
    }

    IReadOnlyList<(TabItem Tab, string Title, int Pid)> IQuickLaunchHost.GetOpenTabs() =>
        _tabs.Select(kvp => (kvp.Key, GetTabTitle(kvp.Key), kvp.Value.Process?.Id ?? 0)).ToList();

    bool IQuickLaunchHost.IsAccountOpenInHost(string username) => IsAccountOpenInCurrentHost(username);

    void IQuickLaunchHost.SelectTab(TabItem tab)
    {
        if (InstancesTabControl != null)
            InstancesTabControl.SelectedItem = tab;
    }

    void IQuickLaunchHost.AddNewInstance(string[] args) => AddNewInstance(args);

    private bool IsAccountOpenInCurrentHost(string username)
    {
        foreach (KeyValuePair<TabItem, TabInfo> kvp in _tabs)
        {
            string title = GetTabTitle(kvp.Key);
            string? loggedIn = GetTabLoggedInUsername(kvp.Key, kvp.Value, title);
            if (!string.IsNullOrWhiteSpace(loggedIn) &&
                string.Equals(loggedIn, username, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    public void OpenQuickLaunchFromHotkey() => EnsureQuickLaunchController().OpenFromHotkey();
    private void AccountLaunchToggle_Click(object? sender, RoutedEventArgs e) => EnsureQuickLaunchController().OnToggleClicked();
    private void AccountQuickLaunchSearch_TextChanged(object? sender, TextChangedEventArgs e) => EnsureQuickLaunchController().RebuildRows();
    private void AccountQuickLaunchPopup_KeyDown(object? sender, KeyEventArgs e) => EnsureQuickLaunchController().OnPopupKeyDown(e);
    private void AccountQuickLaunchSearch_KeyDown(object? sender, KeyEventArgs e) => EnsureQuickLaunchController().OnSearchKeyDown(e);
    private void AccountQuickLaunchSelectAll_Click(object? sender, RoutedEventArgs e) => EnsureQuickLaunchController().SelectAllFiltered();
    private void AccountQuickLaunchClear_Click(object? sender, RoutedEventArgs e) => EnsureQuickLaunchController().ClearSelection();
    private void AccountQuickLaunchLaunch_Click(object? sender, RoutedEventArgs e) => EnsureQuickLaunchController().LaunchSelected(inNewWindow: false);
    private void AccountQuickLaunchNewWindow_Click(object? sender, RoutedEventArgs e) => EnsureQuickLaunchController().LaunchSelected(inNewWindow: true);
    private void AccountQuickLaunchGroupLaunch_Click(object? sender, RoutedEventArgs e) => EnsureQuickLaunchController().LaunchSelectedGroup(inNewWindow: false);
    private void AccountQuickLaunchGroupNewWindow_Click(object? sender, RoutedEventArgs e) => EnsureQuickLaunchController().LaunchSelectedGroup(inNewWindow: true);
    private void AccountQuickLaunchRetry_Click(object? sender, RoutedEventArgs e) => EnsureQuickLaunchController().RetryFailed();
}
