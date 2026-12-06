using Skua.Core.Interfaces;
using Skua.Core.Models.Items;

namespace Skua.Core.Scripts;

public class ScriptInventoryHelper : IScriptInventoryHelper
{
    private readonly Lazy<IScriptInventory> _lazyInventory;
    private readonly Lazy<IScriptHouseInv> _lazyHouseInv;
    private readonly Lazy<IScriptTempInv> _lazyTempInv;
    private readonly Lazy<IScriptBank> _lazyBank;
    private IScriptInventory Inventory => _lazyInventory.Value;
    private IScriptHouseInv HouseInv => _lazyHouseInv.Value;
    private IScriptTempInv TempInv => _lazyTempInv.Value;
    private IScriptBank Bank => _lazyBank.Value;

    public ScriptInventoryHelper(
        Lazy<IScriptInventory> inventory,
        Lazy<IScriptHouseInv> houseInv,
        Lazy<IScriptTempInv> tempInv,
        Lazy<IScriptBank> bank)
    {
        _lazyInventory = inventory;
        _lazyHouseInv = houseInv;
        _lazyTempInv = tempInv;
        _lazyBank = bank;
    }

    public bool Check(string name, int quantity = 1, bool moveToInventory = true)
    {
        if (TempInv.Contains(name, quantity))
            return true;

        if (Inventory.Contains(name, quantity))
            return true;

        if (!Bank.Contains(name))
        {
            return HouseInv.Contains(name, quantity);
        }

        if (moveToInventory)
            Bank.ToInventory(name);

        return (moveToInventory && Inventory.GetQuantity(name) >= quantity) ||
            (!moveToInventory && Bank.GetQuantity(name) >= quantity) || HouseInv.Contains(name, quantity);
    }

    public bool Check(int id, int quantity = 1, bool moveToInventory = true)
    {
        if (TempInv.Contains(id, quantity))
            return true;

        if (Inventory.Contains(id, quantity))
            return true;

        if (Bank.Contains(id))
        {
            if (moveToInventory)
                Bank.ToInventory(id);

            if ((moveToInventory && Inventory.GetQuantity(id) >= quantity) ||
               (!moveToInventory && Bank.GetQuantity(id) >= quantity))
                return true;
        }

        return HouseInv.Contains(id, quantity);
    }

    public bool HasAll(IEnumerable<string> itemNames, int quantity = 1, bool moveToInventory = true)
        => EvaluateCollection(itemNames, quantity, moveToInventory, requireAll: true, BuildNameQuantities, BuildNameMap);

    public bool HasAny(IEnumerable<string> itemNames, int quantity = 1, bool moveToInventory = true)
        => EvaluateCollection(itemNames, quantity, moveToInventory, requireAll: false, BuildNameQuantities, BuildNameMap);

    public bool HasAll(IEnumerable<int> itemIds, int quantity = 1, bool moveToInventory = true)
        => EvaluateCollection(itemIds, quantity, moveToInventory, requireAll: true, BuildIdQuantities, BuildIdMap);

    public bool HasAny(IEnumerable<int> itemIds, int quantity = 1, bool moveToInventory = true)
        => EvaluateCollection(itemIds, quantity, moveToInventory, requireAll: false, BuildIdQuantities, BuildIdMap);

    private bool EvaluateCollection<TKey>(
        IEnumerable<TKey> keys,
        int quantity,
        bool moveToInventory,
        bool requireAll,
        Func<IEnumerable<ItemBase>, Dictionary<TKey, int>> buildQuantities,
        Func<IEnumerable<InventoryItem>, Dictionary<TKey, InventoryItem>> buildBankMap) where TKey : notnull
    {
        TKey[] list = keys as TKey[] ?? keys.ToArray();
        if (list.Length == 0)
            return true;

        Dictionary<TKey, int> tempInv = buildQuantities(TempInv.Items);
        Dictionary<TKey, int> inv = buildQuantities(Inventory.Items);
        Dictionary<TKey, int> houseInv = buildQuantities(HouseInv.Items);
        Dictionary<TKey, InventoryItem>? bank = null;

        foreach (TKey key in list)
        {
            bool hasLocal =
                (tempInv.TryGetValue(key, out int quant) && quant >= quantity)
                || (inv.TryGetValue(key, out quant) && quant >= quantity)
                || (houseInv.TryGetValue(key, out quant) && quant >= quantity);

            bool hasItem = hasLocal;
            if (!hasItem)
            {
                if (bank is null)
                {
                    if (!Bank.Loaded)
                        Bank.Load();
                    bank = buildBankMap(Bank.Items);
                }
                hasItem = bank.TryGetValue(key, out InventoryItem? bankItem)
                    && bankItem.Quantity >= quantity
                    && (!moveToInventory || Bank.ToInventory(bankItem));
            }

            if (requireAll && !hasItem)
                return false;
            if (!requireAll && hasItem)
                return true;
        }
        return requireAll;
    }

    private static Dictionary<string, InventoryItem> BuildNameMap(IEnumerable<InventoryItem> items)
    {
        Dictionary<string, InventoryItem> map = new(StringComparer.OrdinalIgnoreCase);
        foreach (InventoryItem item in items)
        {
            if (item?.Name is not null)
                map.TryAdd(item.Name, item);
        }
        return map;
    }

    private static Dictionary<int, InventoryItem> BuildIdMap(IEnumerable<InventoryItem> items)
    {
        Dictionary<int, InventoryItem> map = new();
        foreach (InventoryItem item in items)
        {
            if (item is not null)
                map.TryAdd(item.ID, item);
        }
        return map;
    }

    private static Dictionary<string, int> BuildNameQuantities(IEnumerable<ItemBase> items)
    {
        Dictionary<string, int> map = new(StringComparer.OrdinalIgnoreCase);
        foreach (ItemBase item in items)
        {
            if (item?.Name is null)
                continue;
            map[item.Name] = map.TryGetValue(item.Name, out int existing) ? existing + item.Quantity : item.Quantity;
        }
        return map;
    }

    private static Dictionary<int, int> BuildIdQuantities(IEnumerable<ItemBase> items)
    {
        Dictionary<int, int> map = new();
        foreach (ItemBase item in items)
        {
            if (item is null)
                continue;
            map[item.ID] = map.TryGetValue(item.ID, out int existing) ? existing + item.Quantity : item.Quantity;
        }
        return map;
    }
}