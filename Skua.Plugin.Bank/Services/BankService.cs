using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using Skua.Core.Interfaces;
using Skua.Core.Models.Items;
using Skua.Plugin.Bank.Models;
using Skua.Shared.Avalonia.Services;

namespace Skua.Plugin.Bank.Services;

public sealed record BankSnapshot(
    bool LoggedIn,
    bool BankLoaded,
    int BankUsed,
    int BankSlots,
    int InvUsed,
    int InvSlots,
    int MiscUsed,
    int MiscSlots,
    int Gold,
    int Coins,
    IReadOnlyList<BankItemRow> BankItems,
    IReadOnlyList<BankItemRow> InventoryItems);

public sealed class BankService : IDisposable
{
    private readonly IScriptInterface _bot;
    private readonly FlashItemPreviewClient _previewClient;

    public BankService(IScriptInterface bot)
    {
        _bot = bot;
        _previewClient = new FlashItemPreviewClient(bot);
    }

    public void Dispose() => _previewClient.Dispose();

    public Task<Bitmap?> GetPreviewAsync(InventoryItem item, CancellationToken ct) =>
        _previewClient.GetPreviewAsync(item.FileLink, item.FileName, item.ItemGroup, item.CategoryString, ct);

    public BankSnapshot CaptureSnapshot(bool forceLoadBank = false)
    {
        if (!_bot.Player.LoggedIn)
        {
            return new BankSnapshot(
                false, false, 0, 0, 0, 0, 0, 0, 0, 0,
                Array.Empty<BankItemRow>(),
                Array.Empty<BankItemRow>());
        }

        if (forceLoadBank || _bot.Bank.Items.Count == 0)
        {
            try
            {
                _bot.Flash.CallGameFunction("getBank");
                DateTime deadline = DateTime.UtcNow.AddSeconds(4);
                while (DateTime.UtcNow < deadline && _bot.Bank.Items.Count == 0)
                    Thread.Sleep(100);
            }
            catch { }
        }

        List<BankItemRow> bankRows = _bot.Bank.Items
            .Where(i => i.Category != ItemCategory.Class)
            .Select(i => new BankItemRow(i, isBank: true, canBank: true, isFavorited: _bot.Inventory.IsFavorited(i.ID)))
            .OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        List<BankItemRow> invRows = _bot.Inventory.Items
            .Where(i => i.Category != ItemCategory.Class)
            .Select(i => new BankItemRow(i, isBank: false, canBank: _bot.Inventory.CanBank(i), isFavorited: _bot.Inventory.IsFavorited(i.ID)))
            .OrderByDescending(i => i.IsEquipped)
            .ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return new BankSnapshot(
            LoggedIn: true,
            BankLoaded: _bot.Bank.Loaded,
            BankUsed: _bot.Bank.UsedSlots,
            BankSlots: _bot.Bank.Slots,
            InvUsed: _bot.Inventory.UsedSlots,
            InvSlots: _bot.Inventory.Slots,
            MiscUsed: _bot.Inventory.MiscUsedSlots,
            MiscSlots: _bot.Inventory.MiscSlots,
            Gold: _bot.Player.Gold,
            Coins: _bot.Player.Coins,
            BankItems: bankRows,
            InventoryItems: invRows);
    }

    public int Deposit(IReadOnlyList<InventoryItem> items)
    {
        int count = 0;
        foreach (InventoryItem item in items)
        {
            if (!_bot.Inventory.CanBank(item) || item.Equipped)
                continue;
            if (_bot.Inventory.ToBank(item))
                count++;
        }
        return count;
    }

    public int Withdraw(IReadOnlyList<InventoryItem> items)
    {
        int count = 0;
        foreach (InventoryItem item in items)
        {
            if (_bot.Bank.ToInventory(item))
                count++;
        }
        return count;
    }

    public bool Swap(InventoryItem invItem, InventoryItem bankItem)
    {
        if (!_bot.Inventory.CanBank(invItem) || invItem.Equipped)
            return false;
        return _bot.Bank.Swap(invItem, bankItem);
    }
}
