using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Skua.Core.Models.Items;
using Skua.Plugin.Bank.Models;
using Skua.Plugin.Bank.Services;

namespace Skua.Plugin.Bank;

public partial class BankWindow : Window
{
    private readonly BankService _service;
    private BankSnapshot? _snapshot;
    private BankItemRow? _lastSelectedPreview;
    private CancellationTokenSource? _previewCts;
    private bool _busy;

    public BankWindow()
    {
        _service = null!;
        InitializeComponent();
    }

    public BankWindow(BankService service)
    {
        _service = service;
        InitializeComponent();
        CategoryBox.ItemsSource = new[]
        {
            "All Categories",
            "Weapons",
            "Armor",
            "Helms",
            "Capes",
            "Pets",
            "Accessories",
            "Items",
            "House"
        };
        CategoryBox.SelectedIndex = 0;
        Opened += (_, _) => _ = RefreshAsync(forceLoadBank: false);
        Closed += (_, _) =>
        {
            _previewCts?.Cancel();
            _previewCts?.Dispose();
            _service?.Dispose();
        };
    }

    private async Task RefreshAsync(bool forceLoadBank)
    {
        if (_busy)
            return;

        SetBusy(true, forceLoadBank ? "Loading bank..." : "Refreshing...");
        try
        {
            BankSnapshot snap = await Task.Run(() => _service.CaptureSnapshot(forceLoadBank));
            _snapshot = snap;
            ApplySnapshotToUi(snap);
            SetBusy(false, snap.LoggedIn ? "Ready" : "Not logged in");
        }
        catch (Exception ex)
        {
            SetBusy(false, $"Error: {ex.Message}");
        }
    }

    private void ApplySnapshotToUi(BankSnapshot snap)
    {
        BankSlotsText.Text = $"{snap.BankUsed} / {snap.BankSlots} Bank spaces";
        InvSlotsText.Text = $"{snap.InvUsed} / {snap.InvSlots} Item spaces | {snap.MiscUsed} / {snap.MiscSlots} Misc spaces";
        CurrencyText.Text = $"Gold: {snap.Gold:N0} | AC: {snap.Coins:N0}";
        ApplyFilters();
    }

    private void ApplyFilters()
    {
        if (_snapshot is null)
            return;

        string query = SearchBox.Text?.Trim() ?? string.Empty;
        int typeIndex = TypeFilterBox.SelectedIndex;
        string category = CategoryBox.SelectedItem as string ?? "All Categories";

        List<BankItemRow> filteredBank = _snapshot.BankItems
            .Where(item => MatchesFilter(item, query, typeIndex, category))
            .ToList();
        List<BankItemRow> filteredInv = _snapshot.InventoryItems
            .Where(item => MatchesFilter(item, query, typeIndex, category))
            .ToList();

        BankList.ItemsSource = filteredBank;
        InvList.ItemsSource = filteredInv;
        BankHeaderText.Text = $"Bank ({filteredBank.Count})";
        InvHeaderText.Text = $"Inventory ({filteredInv.Count})";
        UpdateSelectionUi();
    }

    private static bool MatchesFilter(BankItemRow row, string query, int typeIndex, string category)
    {
        if (!string.IsNullOrEmpty(query)
            && !row.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
            && !row.Category.Contains(query, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        switch (typeIndex)
        {
            case 1 when !row.IsAC:
            case 2 when row.IsAC || row.IsLegend:
            case 3 when !row.IsLegend:
                return false;
        }

        if (category == "All Categories")
            return true;

        string cat = row.Category;
        return category switch
        {
            "Weapons" => cat is "Sword" or "Axe" or "Dagger" or "Mace" or "Polearm" or "Staff" or "Wand" or "Bow" or "Gauntlet" or "Gun" or "HandGun" or "Rifle" or "Whip" or "Scythe",
            "Armor" => cat is "Armor",
            "Classes" => cat is "Class",
            "Helms" => cat is "Helm",
            "Capes" => cat is "Cape",
            "Pets" => cat is "Pet",
            "Accessories" => cat is "Necklace" or "Misc",
            "Items" => cat is "Item" or "Quest Item" or "Resource" or "ServerUse" or "Note",
            "House" => row.IsHouse || cat is "House" or "Floor Item" or "Wall Item",
            _ => true
        };
    }

    private void UpdateSelectionUi()
    {
        int bankCount = BankList.SelectedItems?.Count ?? 0;
        int invCount = InvList.SelectedItems?.Count ?? 0;

        bool canDeposit = !_busy && invCount > 0 && GetSelectedInventoryItems().Any(r => r.CanBank && !r.IsEquipped);
        bool canWithdraw = !_busy && bankCount > 0;
        bool canSwap = !_busy && bankCount == 1 && invCount == 1
            && GetSelectedInventoryItems().FirstOrDefault() is { CanBank: true, IsEquipped: false };

        DepositButton.IsEnabled = canDeposit;
        WithdrawButton.IsEnabled = canWithdraw;
        SwapButton.IsEnabled = canSwap;

        BankItemRow? preview = _lastSelectedPreview;
        bool stillSelected = preview is not null && (GetSelectedBankItems().Contains(preview) || GetSelectedInventoryItems().Contains(preview));
        if (!stillSelected)
        {
            preview = GetSelectedBankItems().LastOrDefault() ?? GetSelectedInventoryItems().LastOrDefault();
            _lastSelectedPreview = preview;
        }

        if (preview is null)
        {
            _previewCts?.Cancel();
            PreviewControl.Source = null;
            DetailNameText.Text = "Select an item";
            DetailMetaText.Text = "Click Bank or Inventory items to inspect, deposit, withdraw, or swap.";
            DetailBadgesText.Text = string.Empty;
            DetailDescText.Text = string.Empty;
            return;
        }

        _ = LoadPreviewAsync(preview.Item);

        DetailNameText.Text = preview.Name;
        DetailMetaText.Text = $"{preview.Category} | {(preview.Level > 0 ? $"Lvl {preview.Level}" : "No Level")} | Qty {preview.Quantity}/{preview.MaxStack}";
        DetailBadgesText.Text = string.Join(" | ", new[]
        {
            preview.IsBank ? "BANK" : "INV",
            preview.TagText,
            preview.IsEquipped ? "EQUIPPED" : null,
            preview.IsFavorited ? "FAVORITED" : null,
            !preview.CanBank && !preview.IsBank ? "CANNOT BANK" : null,
            $"ID: {preview.ID}"
        }.Where(s => !string.IsNullOrEmpty(s)));
        DetailDescText.Text = preview.Description;
    }

    private async Task LoadPreviewAsync(InventoryItem item)
    {
        _previewCts?.Cancel();
        _previewCts?.Dispose();
        var cts = new CancellationTokenSource();
        _previewCts = cts;

        PreviewControl.Source = null;

        try
        {
            Bitmap? bmp = await _service.GetPreviewAsync(item, cts.Token);
            if (cts.IsCancellationRequested)
                return;

            PreviewControl.Source = bmp;
        }
        catch
        {
            if (!cts.IsCancellationRequested)
                PreviewControl.Source = null;
        }
    }

    private void ZoomIn_Click(object? sender, RoutedEventArgs e) { }
    private void ZoomOut_Click(object? sender, RoutedEventArgs e) { }

    private List<BankItemRow> GetSelectedBankItems() =>
        BankList.SelectedItems?.OfType<BankItemRow>().ToList() ?? new List<BankItemRow>();

    private List<BankItemRow> GetSelectedInventoryItems() =>
        InvList.SelectedItems?.OfType<BankItemRow>().ToList() ?? new List<BankItemRow>();

    private void SetBusy(bool busy, string status)
    {
        _busy = busy;
        StatusText.Text = status;
        RefreshButton.IsEnabled = !busy;
        UpdateSelectionUi();
    }

    private void FilterChanged(object? sender, TextChangedEventArgs e) => ApplyFilters();
    private void FilterSelectionChanged(object? sender, SelectionChangedEventArgs e) => ApplyFilters();
    private void ListSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (e.AddedItems.Count > 0 && e.AddedItems[e.AddedItems.Count - 1] is BankItemRow added)
            _lastSelectedPreview = added;

        UpdateSelectionUi();
    }
    private void Refresh_Click(object? sender, RoutedEventArgs e) => _ = RefreshAsync(forceLoadBank: true);

    private void BankSelectAll_Click(object? sender, RoutedEventArgs e) => BankList.SelectAll();
    private void BankSelectNone_Click(object? sender, RoutedEventArgs e) => BankList.UnselectAll();
    private void InvSelectAll_Click(object? sender, RoutedEventArgs e) => InvList.SelectAll();
    private void InvSelectNone_Click(object? sender, RoutedEventArgs e) => InvList.UnselectAll();

    private void BankList_DoubleTapped(object? sender, TappedEventArgs e)
    {
        if (BankList.SelectedItem is BankItemRow row)
            _ = RunTransferAsync(new[] { row.Item }, Array.Empty<InventoryItem>(), TransferKind.Withdraw);
    }

    private void InvList_DoubleTapped(object? sender, TappedEventArgs e)
    {
        if (InvList.SelectedItem is BankItemRow row && row.CanBank && !row.IsEquipped)
            _ = RunTransferAsync(Array.Empty<InventoryItem>(), new[] { row.Item }, TransferKind.Deposit);
    }

    private void Deposit_Click(object? sender, RoutedEventArgs e)
    {
        List<InventoryItem> items = GetSelectedInventoryItems()
            .Where(r => r.CanBank && !r.IsEquipped)
            .Select(r => r.Item)
            .ToList();
        if (items.Count > 0)
            _ = RunTransferAsync(Array.Empty<InventoryItem>(), items, TransferKind.Deposit);
    }

    private void Withdraw_Click(object? sender, RoutedEventArgs e)
    {
        List<InventoryItem> items = GetSelectedBankItems().Select(r => r.Item).ToList();
        if (items.Count > 0)
            _ = RunTransferAsync(items, Array.Empty<InventoryItem>(), TransferKind.Withdraw);
    }

    private void Swap_Click(object? sender, RoutedEventArgs e)
    {
        BankItemRow? bank = GetSelectedBankItems().FirstOrDefault();
        BankItemRow? inv = GetSelectedInventoryItems().FirstOrDefault();
        if (bank is not null && inv is not null && inv.CanBank && !inv.IsEquipped)
            _ = RunTransferAsync(new[] { bank.Item }, new[] { inv.Item }, TransferKind.Swap);
    }

    private enum TransferKind
    {
        Deposit,
        Withdraw,
        Swap
    }

    private async Task RunTransferAsync(IReadOnlyList<InventoryItem> bankItems, IReadOnlyList<InventoryItem> invItems, TransferKind kind)
    {
        if (_busy)
            return;

        SetBusy(true, kind switch
        {
            TransferKind.Deposit => $"Depositing {invItems.Count}...",
            TransferKind.Withdraw => $"Withdrawing {bankItems.Count}...",
            TransferKind.Swap => "Swapping...",
            _ => "Working..."
        });

        try
        {
            string message = await Task.Run(() =>
            {
                return kind switch
                {
                    TransferKind.Deposit => $"Deposited {_service.Deposit(invItems)}/{invItems.Count} item(s)",
                    TransferKind.Withdraw => $"Withdrew {_service.Withdraw(bankItems)}/{bankItems.Count} item(s)",
                    TransferKind.Swap when bankItems.Count == 1 && invItems.Count == 1 =>
                        _service.Swap(invItems[0], bankItems[0])
                            ? $"Swapped {invItems[0].Name} <-> {bankItems[0].Name}"
                            : "Swap failed",
                    _ => "Nothing to transfer"
                };
            });

            BankSnapshot snap = await Task.Run(() => _service.CaptureSnapshot(forceLoadBank: false));
            _snapshot = snap;
            Dispatcher.UIThread.Post(() =>
            {
                ApplySnapshotToUi(snap);
                SetBusy(false, message);
            });
        }
        catch (Exception ex)
        {
            SetBusy(false, $"Error: {ex.Message}");
        }
    }
}
