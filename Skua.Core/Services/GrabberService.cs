using Skua.Core.Interfaces;
using Skua.Core.Interfaces.ViewModels;
using Skua.Core.Models;
using Skua.Core.Models.Items;
using Skua.Core.Models.Monsters;
using Skua.Core.Models.Quests;
using Skua.Core.Models.Shops;

namespace Skua.Core.Services;

public class GrabberService : IGrabberService
{
    public GrabberService(
        IScriptShop shops,
        IScriptQuest quests,
        IScriptInventory inventory,
        IScriptBank bank,
        IScriptHouseInv house,
        IScriptTempInv tempInv,
        IScriptMonster monsters,
        IScriptMap map,
        IDialogService dialogService,
        IScriptPlayer player,
        IScriptKill kill)
    {
        _shops = shops;
        _quests = quests;
        _inventory = inventory;
        _bank = bank;
        _house = house;
        _tempInv = tempInv;
        _monsters = monsters;
        _map = map;
        _dialogService = dialogService;
        _player = player;
        _kill = kill;
    }

    private readonly IScriptShop _shops;
    private readonly IScriptQuest _quests;
    private readonly IScriptInventory _inventory;
    private readonly IScriptBank _bank;
    private readonly IScriptHouseInv _house;
    private readonly IScriptTempInv _tempInv;
    private readonly IScriptMonster _monsters;
    private readonly IScriptMap _map;
    private readonly IDialogService _dialogService;
    private readonly IScriptPlayer _player;
    private readonly IScriptKill _kill;

    public List<object> Grab(GrabberTypes grabType)
    {
        List<object> items = new();
        switch (grabType)
        {
            case GrabberTypes.Shop_Items:
                items.AddRange(_shops.Items);
                break;

            case GrabberTypes.Shop_IDs:
                items.AddRange(_shops.LoadedCache);
                break;

            case GrabberTypes.Quests:
                items.AddRange(_quests.Tree);
                break;

            case GrabberTypes.Inventory_Items:
                items.AddRange(_inventory.Items);
                break;

            case GrabberTypes.House_Inventory_Items:
                items.AddRange(_house.Items);
                break;

            case GrabberTypes.Temp_Inventory_Items:
                items.AddRange(_tempInv.Items);
                break;

            case GrabberTypes.Bank_Items:
                items.AddRange(_bank.Items);
                break;

            case GrabberTypes.Cell_Monsters:
                items.AddRange(_monsters.CurrentAvailableMonsters);
                break;

            case GrabberTypes.Map_Monsters:
                items.AddRange(_monsters.MapMonsters);
                break;

            case GrabberTypes.GetMap_Item_IDs:
                items.AddRange(_map.FindMapItems() ?? new());
                break;

            default:
                return new();
        }
        return items;
    }

    public async Task GetMapItem(IList<object>? objects, IProgress<string> progress, CancellationToken token)
    {
        if (objects is null || objects.Count == 0)
        {
            progress.Report("No map items found/selected.");
            return;
        }

        List<MapItem> mapItems = objects.OfType<MapItem>().ToList();
        if (mapItems.Count == 0)
        {
            progress.Report("No valid map items selected.");
            return;
        }
        progress.Report(mapItems.Count == 1
            ? $"Getting Map Item [{mapItems[0].ID}, input quantity..."
            : $"Getting {mapItems.Count} Map Items, input quantity...");

        var dialog = _dialogService.CreateInputDialog(
            $"{(mapItems.Count == 1 ? $"Getting {mapItems[0].ID}" : $"Getting {mapItems.Count} Map Items")}",
            (string)$"Quantity:");
        if (_dialogService.ShowDialog(dialog) != true)
        {
            progress.Report("Cancelled.");
            return;
        }

        if (!int.TryParse(dialog.DialogTextInput, out int result))
            return;
        try
        {
            if (mapItems.Count == 1)
            {
                await Task.Run(() => _map.GetMapItem(mapItems[0].ID, result), token);
                progress.Report("Map item acquired.");
                return;
            }

            for (int index = 0; index < mapItems.Count; index++)
            {
                progress.Report($"Getting {mapItems[index].ID} x{result}");
                await Task.Run(() => _map.GetMapItem(mapItems[index].ID, result), token);
                if (index != mapItems.Count - 1)
                    await Task.Delay(1000, token);
            }
            progress.Report("Map items acquired");
        }
        catch (Exception ex)
        {
            if (token.IsCancellationRequested)
                progress.Report("Task cancelled.");
            else
                progress.Report($"Operation failed: {ex.Message}");
        }
    }

    public async Task TeleportToMonster(IList<object>? objects, IProgress<string> progress, CancellationToken token)
    {
        if (objects is null || objects.Count == 0)
        {
            progress.Report("No monsters found/selected.");
            return;
        }

        Monster? monster = objects.OfType<Monster>().FirstOrDefault();
        if (monster is null)
        {
            progress.Report("No valid monsters selected.");
            return;
        }
        try
        {
            await Task.Run(() => _map.Jump(monster.Cell, "Left"), token);
        }
        catch (Exception ex)
        {
            if (token.IsCancellationRequested)
                progress.Report("Task cancelled.");
            else
                progress.Report($"Operation failed: {ex.Message}");
        }
    }

    public async Task KillMonster(IList<object>? objects, IProgress<string> progress, CancellationToken token)
    {
        if (objects is null || objects.Count == 0)
        {
            progress.Report("No monsters found/selected.");
            return;
        }
        List<Monster> monsters = objects.OfType<Monster>().ToList();
        if (monsters.Count == 0)
        {
            progress.Report("No valid monsters selected.");
            return;
        }
        try
        {
            await Task.Run(async () =>
            {
                if (monsters.Count == 1)
                {
                    Monster monster = monsters[0];
                    progress.Report($"Killing {monster.Name}.");
                    Kill(monster, token);
                    progress.Report($"Killed {monster.Name}.");
                    return;
                }

                foreach (Monster t1 in monsters)
                {
                    progress.Report($"Killing {t1.Name}.");
                    Kill(t1, token);
                    await Task.Delay(1000, token);
                    progress.Report($"Killed {t1.Name}.");
                }
            }, token);
        }
        catch (Exception ex)
        {
            if (token.IsCancellationRequested)
                progress.Report("Task cancelled.");
            else
                progress.Report($"Operation failed: {ex.Message}");
        }

        return;

        void Kill(Monster monster, CancellationToken token)
        {
            if (monster.Cell != _player.Cell)
                _map.Jump(monster.Cell, "Left");

            _kill.Monster(monster, token);
        }
    }

    public async Task BankToInv(IList<object>? objects, IProgress<string> progress, CancellationToken token)
    {
        await DefaultItemBaseTask("Unbanking", id => _bank.ToInventory(id), objects, progress, token);
    }

    public async Task HouseInvToBank(IList<object>? objects, IProgress<string> progress, CancellationToken token)
    {
        await DefaultItemBaseTask("Banking", id => _house.ToBank(id), objects, progress, token);
    }

    public async Task RegisterQuests(IList<object>? objects, IProgress<string> progress, CancellationToken token)
    {
        await DefaultQuestTask("Registering", _quests.RegisterQuests, objects, progress, token);
    }

    public async Task AcceptQuests(IList<object>? objects, IProgress<string> progress, CancellationToken token)
    {
        await DefaultQuestTask("Accepting", _quests.EnsureAccept, objects, progress, token);
    }

    public async Task OpenQuests(IList<object>? objects, IProgress<string> progress, CancellationToken token)
    {
        await DefaultQuestTask("Showing", _quests.Load, objects, progress, token);
    }

    public async Task UpdateQuest(IList<object>? objects, IProgress<string> progress, CancellationToken token)
    {
        if (objects is null || objects.Count == 0)
        {
            progress.Report("No quests found/selected.");
            return;
        }

        if (objects.Count != 1)
        {
            progress.Report("Please select exactly one quest to complete.");
            return;
        }

        int questId = objects.First() switch
        {
            Quest quest => quest.ID,
            MapItem mapItem => mapItem.QuestID,
            _ => 0
        };

        string questName = objects.First() switch
        {
            Quest quest => quest.Name,
            MapItem mapItem => $"Map Item Quest [{mapItem.QuestID}]",
            _ => "unknown"
        };

        if (questId == 0)
        {
            progress.Report("Invalid quest selected.");
            return;
        }

        try
        {
            progress.Report($"Fake completing {questName}...");
            await Task.Run(() => _quests.UpdateQuest(questId), token);
            progress.Report($"Fake completed {questName}.");
        }
        catch (Exception ex)
        {
            if (token.IsCancellationRequested)
                progress.Report("Task cancelled.");
            else
                progress.Report($"Failed to complete quest: {ex.Message}");
        }
    }

    public async Task DefaultQuestTask(string identifier, Action<int[]> action, IList<object>? objects, IProgress<string> progress, CancellationToken token)
    {
        if (objects is null || objects.Count == 0)
        {
            progress.Report("No quests found/selected.");
            return;
        }

        IEnumerable<int>? questIds = objects.First() switch
        {
            Quest => objects.OfType<Quest>().Select(q => q.ID),
            MapItem => objects.OfType<MapItem>().Select(m => m.QuestID),
            _ => null
        };
        try
        {
            if (questIds is not null)
            {
                int[] ids = questIds as int[] ?? questIds.ToArray();
                progress.Report($"{identifier} {ids.Length} quests...");
                await Task.Run(() => action(ids), token);
                progress.Report("Finished.");
            }
        }
        catch (Exception ex)
        {
            if (token.IsCancellationRequested)
                progress.Report("Task cancelled.");
            else
                progress.Report($"Operation failed: {ex.Message}");
        }
    }

    public async Task LoadShop(IList<object>? objects, IProgress<string> progress, CancellationToken token)
    {
        if (objects is null || objects.Count == 0)
        {
            progress.Report("No items found/selected.");
            return;
        }

        ShopInfo? shopInfo = objects.OfType<ShopInfo>().FirstOrDefault();
        if (shopInfo is null)
        {
            progress.Report("No valid shop selected.");
            return;
        }
        try
        {
            await Task.Run(() => _shops.Load(shopInfo.ID), token);
            progress.Report($"Shop {shopInfo.Name} [{shopInfo.ID}] loaded.");
        }
        catch (Exception ex)
        {
            if (token.IsCancellationRequested)
                progress.Report("Task cancelled.");
            else
                progress.Report($"Operation failed: {ex.Message}");
        }
    }

    public Task BuyItems(IList<object>? objects, IProgress<string> progress, CancellationToken token)
    {
        return BuyItemsImpl(objects, progress, token);
    }

    public Task SellItem(IList<object>? objects, IProgress<string> progress, CancellationToken token)
    {
        return SellItemImpl(objects, progress, token);
    }

    private async Task BuyItemsImpl(IList<object>? objects, IProgress<string> progress, CancellationToken token)
    {
        if (objects is null || objects.Count == 0)
        {
            progress.Report("No items found/selected.");
            return;
        }

        List<ShopItem> items = objects.OfType<ShopItem>().ToList();
        if (items.Count == 0)
        {
            progress.Report("No valid shop items selected.");
            return;
        }
        if (items.Count == 1)
        {
            ShopItem item = items[0];
            if (item is { Coins: true, Cost: > 0 })
            {
                WarnAcPurchase(progress, _dialogService);
                return;
            }

            progress.Report($"Buying {item.Name}, input quantity...");
            IInputDialogViewModel dialog = _dialogService.CreateInputDialog($"Buying {item.Name}", $"Buy quantity (Cost: {item.Cost} {(item.Coins ? "AC" : "Gold")})");
            if (_dialogService.ShowDialog(dialog) != true)
            {
                progress.Report("Cancelled.");
                return;
            }

            if (!int.TryParse(dialog.DialogTextInput, out int quantity))
                return;

            quantity = Math.Clamp(quantity, 1, Math.Max(1, item.MaxStack));
            long totalCost = (long)item.Cost * quantity;
            if (!item.Coins && totalCost > _player.Gold)
            {
                progress.Report($"Not enough gold. Total: {totalCost:#,0}");
                _dialogService.ShowMessageBox(
                    $"Not enough gold to buy {quantity} {item.Name}.\r\nTotal: {totalCost:#,0}\r\nNeeded: {totalCost - _player.Gold:#,0}",
                    "Not enough gold");
                return;
            }

            try
            {
                await Task.Run(() => _shops.BuyItem(item.ID, item.ShopItemID, quantity), token);
                progress.Report($"Bought {quantity} {item.Name}");
            }
            catch (Exception ex)
            {
                if (token.IsCancellationRequested)
                    progress.Report("Task cancelled.");
                else
                    progress.Report($"Operation failed: {ex.Message}");
            }

            return;
        }

        if (items.Any(i => i.Coins && i.Cost > 0))
        {
            WarnAcPurchase(progress, _dialogService);
            return;
        }

        long totalGoldCost = items.Where(i => !i.Coins).Sum(i => (long)i.Cost);
        if (totalGoldCost > _player.Gold)
        {
            progress.Report($"Not enough gold. Total: {totalGoldCost:#,0}");
            _dialogService.ShowMessageBox(
                $"Not enough gold to buy the {items.Count} items.\r\nTotal: {totalGoldCost:#,0}\r\nNeeded: {totalGoldCost - _player.Gold:#,0}",
                "Not enough gold");
            return;
        }

        try
        {
            for (int index = 0; index < items.Count; index++)
            {
                ShopItem item = items[index];
                await Task.Run(() => _shops.BuyItem(item.ID), token);
                progress.Report($"Bought {item.Name}");
                if (index != items.Count - 1)
                    await Task.Delay(1000, token);
            }
        }
        catch (Exception ex)
        {
            if (token.IsCancellationRequested)
                progress.Report("Task cancelled.");
            else
                progress.Report($"Operation failed: {ex.Message}");
        }
    }

    private async Task SellItemImpl(IList<object>? objects, IProgress<string> progress, CancellationToken token)
    {
        if (objects is null || objects.Count == 0)
        {
            progress.Report("No items found/selected.");
            return;
        }

        if (objects.Count > 1)
        {
            progress.Report("Warning");
            _dialogService.ShowMessageBox($"ATTENTION - {objects.Count} items selected!\nPlease sell 1 item at a time to prevent losses.", "Selling item - Warning");
            return;
        }

        InventoryItem? item = objects.OfType<InventoryItem>().FirstOrDefault();
        if (item is null)
        {
            progress.Report("No valid inventory item selected.");
            return;
        }
        if (item.Equipped)
        {
            _dialogService.ShowMessageBox("Cannot sell equipped item.", "Sell item");
            return;
        }

        progress.Report($"Selling {item.Name}, input quantity...");
        try
        {
            int maxQty = item.Category == ItemCategory.Class ? 1 : item.Quantity;
            IInputDialogViewModel dialog = _dialogService.CreateInputDialog($"Selling {item.Name}", $"Sell quantity (Currently has: {maxQty})");
            if (_dialogService.ShowDialog(dialog) != true)
            {
                progress.Report("Cancelled.");
                return;
            }

            if (!int.TryParse(dialog.DialogTextInput, out int quantity))
                return;

            if (maxQty <= 0)
                return;
            quantity = Math.Clamp(quantity, 1, maxQty);
            await Task.Run(() => _shops.SellItem(item.ID, quantity), token);
            progress.Report($"Sold {quantity} {item.Name}");
        }
        catch (Exception ex)
        {
            if (token.IsCancellationRequested)
                progress.Report("Task cancelled.");
            else
                progress.Report($"Operation failed: {ex.Message}");
        }
    }

    private static void WarnAcPurchase(IProgress<string> progress, IDialogService dialogService)
    {
        progress.Report("AC item - Cancelled");
        dialogService.ShowMessageBox("Don't use this to buy AC items that aren't 0 AC.", "AC Item");
    }


    public async Task SellAllItems(IList<object>? objects, IProgress<string> progress, CancellationToken token)
    {
        if (objects is null || objects.Count == 0)
        {
            progress.Report("No items found/selected.");
            return;
        }
        if (objects.Count > 1)
        {
            progress.Report("Warning");
            _dialogService.ShowMessageBox($"ATTENTION - {objects.Count} items selected!\nPlease sell 1 item at a time to prevent losses.", "Selling item - Warning");
            return;
        }
        InventoryItem? item = objects.OfType<InventoryItem>().FirstOrDefault();
        if (item is null)
        {
            progress.Report("No valid inventory item selected.");
            return;
        }
        if (item.Equipped)
        {
            _dialogService.ShowMessageBox("Cannot sell equipped item.", "Sell item");
            return;
        }
        try
        {
            int quantity = item.Category == ItemCategory.Class ? 1 : item.Quantity;
            progress.Report($"Selling all {quantity} {item.Name}");
            await Task.Run(() => _shops.SellItem(item.ID), token);
            progress.Report($"Sold {quantity} {item.Name}");
        }
        catch (Exception ex)
        {
            if (token.IsCancellationRequested)
                progress.Report("Task cancelled.");
            else
                progress.Report($"Operation failed: {ex.Message}");
        }
    }

    public async Task EquipItems(IList<object>? objects, IProgress<string> progress, CancellationToken token)
    {
        await DefaultItemBaseTask("Equipping", _inventory.EquipItem, objects, progress, token);
    }

    public async Task InvToBank(IList<object>? objects, IProgress<string> progress, CancellationToken token)
    {
        await DefaultItemBaseTask("Banking", id => _inventory.ToBank(id), objects, progress, token);
    }

    public async Task DefaultItemBaseTask(string identifier, Action<int> action, IList<object>? objects, IProgress<string> progress, CancellationToken token)
    {
        if (objects is null || objects.Count == 0)
        {
            progress.Report("No items found/selected.");
            return;
        }
        List<ItemBase> items = objects.OfType<ItemBase>().ToList();
        if (items.Count == 0)
        {
            progress.Report("No valid items selected.");
            return;
        }
        progress.Report($"{identifier} items...");
        try
        {
            if (items.Count == 1)
            {
                progress.Report($"{identifier} {items[0].Name}.");
                await Task.Run(() => action(items[0].ID), token);
                return;
            }

            for (int index = 0; index < items.Count; index++)
            {
                progress.Report($"{identifier} {items[index].Name}.");
                await Task.Run(() => action(items[index].ID), token);
                if (index != items.Count - 1)
                    await Task.Delay(1000, token);
            }
        }
        catch (Exception ex)
        {
            if (token.IsCancellationRequested)
                progress.Report("Task cancelled.");
            else
                progress.Report($"Operation failed: {ex.Message}");
        }
    }
}
