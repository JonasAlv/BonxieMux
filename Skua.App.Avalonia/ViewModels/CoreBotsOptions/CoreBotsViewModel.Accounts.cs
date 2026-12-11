using Skua.Shared.Avalonia.ViewModels.Options;
using System.Collections.ObjectModel;

namespace Skua.App.Avalonia.ViewModels.CoreBotsOptions;

public partial class CoreBotsViewModel
{
    private AccountRoster? _roster;

    private AccountRoster Roster => _roster ??= new AccountRoster(
        () => string.IsNullOrWhiteSpace(_player.Username) ? "This client" : _player.Username,
        onUpdated: lost =>
        {
            OnPropertyChanged(nameof(SelectedAccount));
            OnPropertyChanged(nameof(IsSelfAccount));
            if (lost || SelectedAccount.IsSelf)
                CurrentPlayer = TargetName;
        });

    public ObservableCollection<AccountChoice> Accounts => Roster.Accounts;

    public AccountChoice SelectedAccount
    {
        get => Roster.Selected;
        set
        {
            if (value is null || Roster.IsSyncing || value == Roster.Selected)
                return;
            if (!string.IsNullOrEmpty(TargetName))
                SaveInternal(showDialog: false);
            Roster.Selected = value;
            OnPropertyChanged(nameof(SelectedAccount));
            OnPropertyChanged(nameof(IsSelfAccount));
            LoadInternal(showDialog: false);
        }
    }

    public bool IsSelfAccount => Roster.Selected.IsSelf;

    private string TargetName => Roster.Selected.IsSelf ? _player.Username ?? "" : Roster.Selected.Name;

    private void SetAccountPolling(bool on) => Roster.SetPolling(on);
}
