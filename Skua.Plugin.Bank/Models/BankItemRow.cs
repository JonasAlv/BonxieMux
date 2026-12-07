using Skua.Core.Models.Items;

namespace Skua.Plugin.Bank.Models;

public sealed class BankItemRow
{
    public BankItemRow(InventoryItem item, bool isBank, bool canBank, bool isFavorited)
    {
        Item = item;
        IsBank = isBank;
        CanBank = canBank;
        IsFavorited = isFavorited;
    }

    public InventoryItem Item { get; }
    public bool IsBank { get; }
    public bool CanBank { get; }
    public bool IsFavorited { get; }

    public int ID => Item.ID;
    public string Name => Item.Name;
    public string Description => Item.Description;
    public string Category => Item.CategoryString;
    public int Quantity => Item.Quantity;
    public int MaxStack => Item.MaxStack;
    public int Level => Item.Level;
    public bool IsAC => Item.Coins;
    public bool IsLegend => Item.Upgrade;
    public bool IsEquipped => Item.Equipped;
    public bool IsHouse => Item.House;
    public bool HasQty => Quantity > 1 || MaxStack > 1;
    public string QtyText => HasQty ? $"x{Quantity}" : string.Empty;
    public string LevelText => Level > 0 ? $"Lvl {Level}" : string.Empty;
    public string TagText => IsAC ? "AC" : (IsLegend ? "MEM" : "FREE");
    public string StatusBadge => IsEquipped ? "EQ" : (IsFavorited ? "FAV" : string.Empty);
}
