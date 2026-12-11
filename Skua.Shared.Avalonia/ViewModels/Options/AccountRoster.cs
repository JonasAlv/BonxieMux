using Avalonia.Threading;
using Skua.Core.Services;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;

namespace Skua.Shared.Avalonia.ViewModels.Options;

public sealed record AccountChoice(int ProcessId, string Name, bool IsSelf)
{
    public override string ToString() => IsSelf ? $"{Name} (this window)" : Name;
}

public sealed class AccountRoster
{
    private readonly Func<string> _getSelfName;
    private readonly bool _keepStaleSelected;
    private readonly Action<bool>? _onUpdated;
    private readonly Action? _onTick;
    private DispatcherTimer? _timer;
    private bool _syncing;

    public AccountRoster(
        Func<string> getSelfName,
        bool keepStaleSelected = false,
        Action<bool>? onUpdated = null,
        Action? onTick = null)
    {
        _getSelfName = getSelfName;
        _keepStaleSelected = keepStaleSelected;
        _onUpdated = onUpdated;
        _onTick = onTick;
        Selected = new AccountChoice(Environment.ProcessId, "This client", true);
    }

    public ObservableCollection<AccountChoice> Accounts { get; } = new();
    public AccountChoice Selected { get; set; }
    public bool IsSyncing => _syncing;

    public void SetPolling(bool enabled)
    {
        if (enabled)
        {
            Refresh();
            _timer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
            _timer.Tick -= OnTick;
            _timer.Tick += OnTick;
            _timer.Start();
        }
        else
        {
            _timer?.Stop();
        }
    }

    public void Refresh()
    {
        List<AccountChoice> wanted = new() { new AccountChoice(Environment.ProcessId, _getSelfName(), true) };
        wanted.AddRange(OptionSharing.OtherClients(Environment.ProcessId)
            .Select(c => new AccountChoice(c.ProcessId, c.Account, false)));

        if (_keepStaleSelected && !Selected.IsSelf && wanted.All(a => a.ProcessId != Selected.ProcessId))
            wanted.Add(Selected);

        if (Accounts.SequenceEqual(wanted))
            return;

        _syncing = true;
        try
        {
            Accounts.Clear();
            foreach (AccountChoice account in wanted)
                Accounts.Add(account);

            AccountChoice? same = wanted.FirstOrDefault(a => a.ProcessId == Selected.ProcessId);
            bool lost = same is null;
            Selected = same ?? wanted[0];
            _onUpdated?.Invoke(lost);
        }
        finally
        {
            _syncing = false;
        }
    }

    private void OnTick(object? sender, EventArgs e)
    {
        Refresh();
        _onTick?.Invoke();
    }
}
