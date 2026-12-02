using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Skua.App.Avalonia.AppStartup;
using Skua.Core.Interfaces;
using Skua.Core.Models;
using Skua.Shared.Avalonia.Controls.Shell;
using Skua.Shared.Avalonia.Theming;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

namespace Skua.App.Avalonia.Services.Host;

internal sealed record QuickLaunchPopupViewRefs(
    ToggleButton? Toggle,
    TextBox? SearchBox,
    ComboBox? GroupCombo,
    Button? GroupButton,
    Button? GroupNewWindowButton,
    TextBlock? CountText,
    Panel? RowsPanel,
    TextBlock? EmptyText,
    TextBlock? SelectionText,
    Button? LaunchButton,
    Button? NewWindowButton,
    Button? RetryButton,
    Control? ProgressPanel,
    ProgressBar? ProgressBar,
    TextBlock? ProgressText);

internal interface IQuickLaunchHost
{
    IReadOnlyList<(TabItem Tab, string Title, int Pid)> GetOpenTabs();
    bool IsAccountOpenInHost(string username);
    void SelectTab(TabItem tab);
    void AddNewInstance(string[] args);
}

/// <summary>
/// Owns quick-launch account/group loading, filtering, status pills, reservation locks,
/// and both popup + hotkey <see cref="QuickPickWindow"/> launching for <see cref="Views.TabbedHostWindow"/>.
/// </summary>
internal sealed class QuickLaunchPopupController
{
    private sealed record QuickLaunchAccountEntry(string Username, string Password, string DisplayName, string Server);

    private readonly Window _hostWindow;
    private readonly QuickLaunchPopupViewRefs _views;
    private readonly IQuickLaunchHost _host;
    private readonly ISettingsService? _settingsService;

    private readonly List<QuickLaunchAccountEntry> _accounts = new();
    private readonly List<GroupData> _groups = new();
    private readonly HashSet<string> _selection = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _pending = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _failed = new(StringComparer.OrdinalIgnoreCase);

    public QuickLaunchPopupController(
        Window hostWindow,
        QuickLaunchPopupViewRefs views,
        IQuickLaunchHost host,
        ISettingsService? settingsService = null)
    {
        _hostWindow = hostWindow;
        _views = views;
        _host = host;
        _settingsService = settingsService;
    }

    public void OpenFromHotkey()
    {
        Dispatcher.UIThread.Post(() =>
        {
            try
            {
                if (QuickPickWindow.DismissActive())
                    return;

                RefreshPopup();
                var items = new List<QuickPickItem>();

                foreach (var (tab, title, pid) in _host.GetOpenTabs())
                {
                    TabItem capturedTab = tab;
                    string label = string.IsNullOrWhiteSpace(title) ? $"Tab {pid}" : title;
                    items.Add(new QuickPickItem("Tab", label, "Switch", () =>
                    {
                        _host.SelectTab(capturedTab);
                        _hostWindow.Activate();
                    }));
                }

                foreach (GroupData g in _groups)
                {
                    GroupData group = g;
                    items.Add(new QuickPickItem("Group", group.Name, $"{group.Accounts.Count} accounts", () =>
                        LaunchAccounts(group.Accounts, inNewWindow: false)));
                }

                foreach (QuickLaunchAccountEntry a in _accounts)
                {
                    QuickLaunchAccountEntry acct = a;
                    string title = string.IsNullOrWhiteSpace(acct.DisplayName)
                        || string.Equals(acct.DisplayName, acct.Username, StringComparison.OrdinalIgnoreCase)
                        ? acct.Username
                        : $"{acct.DisplayName} ({acct.Username})";
                    string detail = _host.IsAccountOpenInHost(acct.Username) ? "Open" : acct.Server;
                    items.Add(new QuickPickItem("Account", title, detail, () =>
                        LaunchAccounts([acct.Username], inNewWindow: false)));
                }

                var picker = new QuickPickWindow(items, "Quick Launch", "Search tabs, accounts, or groups…");
                picker.ShowModeless(_hostWindow);
            }
            catch
            {
            }
        });
    }

    public void OnToggleClicked()
    {
        if (_views.Toggle?.IsChecked == true)
        {
            RefreshPopup();
            Dispatcher.UIThread.Post(() => _views.SearchBox?.Focus(), DispatcherPriority.Input);
        }
    }

    public void OnPopupKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            if (_views.Toggle != null)
                _views.Toggle.IsChecked = false;
            e.Handled = true;
        }
    }

    public void OnSearchKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            if (_views.Toggle != null)
                _views.Toggle.IsChecked = false;
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Enter)
        {
            if (_selection.Count > 0)
            {
                LaunchAccounts(_selection.ToList(), inNewWindow: false);
            }
            else
            {
                List<QuickLaunchAccountEntry> available = GetFilteredAccounts()
                    .Where(a => !IsAccountOpenOrPending(a.Username))
                    .ToList();
                if (available.Count == 1)
                    LaunchAccounts([available[0].Username], inNewWindow: false);
            }
            e.Handled = true;
        }
    }

    public void SelectAllFiltered()
    {
        foreach (QuickLaunchAccountEntry entry in GetFilteredAccounts())
        {
            if (!IsAccountOpenOrPending(entry.Username))
                _selection.Add(entry.Username);
        }
        RebuildRows();
    }

    public void ClearSelection()
    {
        _selection.Clear();
        RebuildRows();
    }

    public void LaunchSelected(bool inNewWindow) =>
        LaunchAccounts(_selection.ToList(), inNewWindow);

    public void LaunchSelectedGroup(bool inNewWindow)
    {
        if (_views.GroupCombo?.SelectedItem is not string groupName)
            return;

        GroupData? group = _groups.FirstOrDefault(g => string.Equals(g.Name, groupName, StringComparison.OrdinalIgnoreCase));
        if (group != null)
            LaunchAccounts(group.Accounts, inNewWindow);
    }

    public void RetryFailed()
    {
        List<string> failed = _failed.ToList();
        _failed.Clear();
        LaunchAccounts(failed, inNewWindow: false);
    }

    public void RefreshPopup()
    {
        _accounts.Clear();
        _groups.Clear();

        try
        {
            ISettingsService? settings = _settingsService;
            ManagerSettings? mgr = settings?.GetManager();
            if (mgr?.ManagedAccounts != null)
            {
                string defaultServer = settings?.Get("LastServer", "Twilly") ?? "Twilly";
                foreach (KeyValuePair<string, AccountData> kvp in mgr.ManagedAccounts)
                {
                    if (string.IsNullOrWhiteSpace(kvp.Key))
                        continue;

                    _accounts.Add(new QuickLaunchAccountEntry(
                        kvp.Key.Trim(),
                        kvp.Value.Password ?? string.Empty,
                        kvp.Value.DisplayName ?? string.Empty,
                        string.IsNullOrWhiteSpace(defaultServer) ? "Twilly" : defaultServer));
                }
            }

            if (mgr?.AccountGroups != null)
            {
                foreach (GroupData g in mgr.AccountGroups)
                {
                    if (!string.IsNullOrWhiteSpace(g.Name) && g.Accounts.Count > 0)
                        _groups.Add(g);
                }
            }
        }
        catch
        {
        }

        if (_views.GroupCombo != null)
        {
            List<string> groupNames = _groups.Select(g => g.Name).ToList();
            _views.GroupCombo.ItemsSource = groupNames;
            if (groupNames.Count > 0 && _views.GroupCombo.SelectedIndex < 0)
                _views.GroupCombo.SelectedIndex = 0;

            bool hasGroups = groupNames.Count > 0;
            _views.GroupCombo.IsEnabled = hasGroups;
            if (_views.GroupButton != null) _views.GroupButton.IsEnabled = hasGroups;
            if (_views.GroupNewWindowButton != null) _views.GroupNewWindowButton.IsEnabled = hasGroups;
        }

        if (_views.CountText != null)
            _views.CountText.Text = $"{_accounts.Count} saved accounts · {_groups.Count} groups";

        RebuildRows();
    }

    public void RebuildRows()
    {
        if (_views.RowsPanel == null)
            return;

        _views.RowsPanel.Children.Clear();

        List<QuickLaunchAccountEntry> filtered = GetFilteredAccounts().ToList();
        if (_views.EmptyText != null)
            _views.EmptyText.IsVisible = filtered.Count == 0;

        foreach (QuickLaunchAccountEntry entry in filtered)
        {
            bool isOpen = _host.IsAccountOpenInHost(entry.Username);
            bool isPending = _pending.Contains(entry.Username);
            bool isFailed = _failed.Contains(entry.Username);

            if (isOpen || isPending)
                _selection.Remove(entry.Username);

            CheckBox check = new()
            {
                IsChecked = _selection.Contains(entry.Username),
                IsEnabled = !isOpen && !isPending,
                VerticalAlignment = VerticalAlignment.Center
            };
            check.IsCheckedChanged += (_, _) =>
            {
                if (check.IsChecked == true)
                    _selection.Add(entry.Username);
                else
                    _selection.Remove(entry.Username);
                UpdateActionButtons();
            };

            string label = string.IsNullOrWhiteSpace(entry.DisplayName)
                ? entry.Username
                : $"{entry.DisplayName} ({entry.Username})";

            TextBlock nameText = new()
            {
                Text = label,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            };
            UiTokens.Bind(nameText, TextBlock.FontSizeProperty, UiTokens.UiFontBody);

            TextBlock statusText = new()
            {
                VerticalAlignment = VerticalAlignment.Center
            };
            UiTokens.Bind(statusText, TextBlock.FontSizeProperty, UiTokens.UiFontMicro);
            Border statusBubble = new()
            {
                Padding = new Thickness(UiTokens.GetDouble(UiTokens.UiGapSm, 6), UiTokens.GetDouble(UiTokens.UiGap2xs, 2)),
                VerticalAlignment = VerticalAlignment.Center,
                Child = statusText,
                IsVisible = isOpen || isPending || isFailed
            };
            UiTokens.Bind(statusBubble, Border.CornerRadiusProperty, UiTokens.UiRadiusControl);

            if (isOpen)
                statusText.Text = "Open";
            else if (isPending)
                statusText.Text = "Launching";
            else if (isFailed)
                statusText.Text = "Failed";

            Grid rowGrid = new()
            {
                ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
                ColumnSpacing = UiTokens.GetDouble(UiTokens.UiGapSm, 6),
                Margin = new Thickness(UiTokens.GetDouble(UiTokens.UiGapXs, 4), UiTokens.GetDouble(UiTokens.UiGap2xs, 2))
            };
            Grid.SetColumn(check, 0);
            Grid.SetColumn(nameText, 1);
            Grid.SetColumn(statusBubble, 2);
            rowGrid.Children.Add(check);
            rowGrid.Children.Add(nameText);
            rowGrid.Children.Add(statusBubble);

            _views.RowsPanel.Children.Add(rowGrid);
        }

        UpdateActionButtons();
    }

    private IEnumerable<QuickLaunchAccountEntry> GetFilteredAccounts()
    {
        string query = _views.SearchBox?.Text?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(query))
            return _accounts;

        return _accounts.Where(a =>
            a.Username.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            a.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase));
    }

    private bool IsAccountOpenOrPending(string username) =>
        _pending.Contains(username) || _host.IsAccountOpenInHost(username);

    private void UpdateActionButtons()
    {
        int count = _selection.Count;
        if (_views.SelectionText != null)
            _views.SelectionText.Text = count == 1 ? "1 selected" : $"{count} selected";
        if (_views.LaunchButton != null)
            _views.LaunchButton.IsEnabled = count > 0;
        if (_views.NewWindowButton != null)
            _views.NewWindowButton.IsEnabled = count > 0;
        if (_views.RetryButton != null)
            _views.RetryButton.IsVisible = _failed.Count > 0;
    }

    private void LaunchAccounts(IEnumerable<string> usernames, bool inNewWindow)
    {
        List<QuickLaunchAccountEntry> targets = usernames
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(u => _accounts.FirstOrDefault(a => string.Equals(a.Username, u, StringComparison.OrdinalIgnoreCase)))
            .Where(a => a is not null && !IsAccountOpenOrPending(a.Username))
            .Cast<QuickLaunchAccountEntry>()
            .ToList();

        if (targets.Count == 0)
            return;

        if (inNewWindow)
        {
            LaunchAccountsInNewWindow(targets);
            return;
        }

        if (_views.ProgressPanel != null) _views.ProgressPanel.IsVisible = true;
        if (_views.ProgressBar != null)
        {
            _views.ProgressBar.Maximum = targets.Count;
            _views.ProgressBar.Value = 0;
        }
        if (_views.ProgressText != null)
            _views.ProgressText.Text = $"Launching {targets.Count} account(s)...";

        int launched = 0;
        foreach (QuickLaunchAccountEntry account in targets)
        {
            if (!TryAcquireAccountReservation(account.Username, out FileStream? reservation, out string? lockPath))
            {
                _failed.Add(account.Username);
                continue;
            }
            reservation?.Dispose();
            if (!string.IsNullOrEmpty(lockPath))
            {
                try { File.Delete(lockPath); } catch { }
            }

            _pending.Add(account.Username);
            _selection.Remove(account.Username);
            _host.AddNewInstance(
            [
                "-u", account.Username,
                "-p", account.Password,
                "-s", account.Server
            ]);
            launched++;

            if (_views.ProgressBar != null)
                _views.ProgressBar.Value = launched;
        }

        if (_views.ProgressText != null)
            _views.ProgressText.Text = $"Queued {launched} of {targets.Count} account(s).";

        DispatcherTimer.RunOnce(() =>
        {
            foreach (QuickLaunchAccountEntry account in targets)
                _pending.Remove(account.Username);
            RebuildRows();
        }, TimeSpan.FromSeconds(4));

        RebuildRows();
    }

    private void LaunchAccountsInNewWindow(List<QuickLaunchAccountEntry> targets)
    {
        string? exePath = Process.GetCurrentProcess().MainModule?.FileName;
        if (string.IsNullOrWhiteSpace(exePath) || targets.Count == 0)
            return;

        string instanceId = $"ql_{Guid.NewGuid():N}"[..16];
        string pipeName = Path.Combine(ClientFileSources.TabsDIR, $"host-{instanceId}.pipe");

        QuickLaunchAccountEntry first = targets[0];
        ProcessStartInfo psi = new(exePath) { UseShellExecute = false };
        psi.ArgumentList.Add("--host-instance");
        psi.ArgumentList.Add(instanceId);
        psi.ArgumentList.Add("-s");
        psi.ArgumentList.Add(first.Server);
        psi.EnvironmentVariables["BONXIEMUX_USERNAME"] = first.Username;
        psi.EnvironmentVariables["BONXIEMUX_PASSWORD"] = first.Password;
        Process.Start(psi);

        if (targets.Count > 1)
        {
            List<QuickLaunchAccountEntry> remaining = targets.Skip(1).ToList();
            _ = Task.Run(() =>
            {
                foreach (QuickLaunchAccountEntry account in remaining)
                {
                    string payload = JsonSerializer.Serialize(new[]
                    {
                        "-u", account.Username,
                        "-p", account.Password,
                        "-s", account.Server
                    });
                    SingleInstanceGate.TryForwardPayload(pipeName, payload, maxAttempts: 40, connectTimeoutMs: 500, retryDelayMs: 150);
                }
            });
        }

        _selection.Clear();
        if (_views.Toggle != null)
            _views.Toggle.IsChecked = false;
    }

    private static bool TryAcquireAccountReservation(string username, out FileStream? stream, out string? lockPath)
    {
        stream = null;
        lockPath = null;
        try
        {
            ClientFileSources.EnsureInitialized();
            byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(username.Trim().ToLowerInvariant()));
            lockPath = Path.Combine(ClientFileSources.TabsDIR, $"ql_{Convert.ToHexString(hash)[..12]}.lock");
            stream = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            ClientFileSources.RestrictFilePermissions(lockPath);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
