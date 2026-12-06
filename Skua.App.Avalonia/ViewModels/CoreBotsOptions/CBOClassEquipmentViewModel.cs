using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Skua.Core.Interfaces;
using Skua.Core.Models.Items;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Skua.App.Avalonia.ViewModels.CoreBotsOptions;

public partial class CBOClassEquipmentViewModel : ObservableObject, IManageCBOptions
{
    public CBOClassEquipmentViewModel(IScriptInventory inventory)
    {
        _inventory = inventory;
    }

    private readonly IScriptInventory _inventory;

    public List<string> Helms { get; private set; } = new();
    public List<string> Armors { get; private set; } = new();
    public List<string> Capes { get; private set; } = new();
    public List<string> Weapons { get; private set; } = new();
    public List<string> Pets { get; private set; } = new();
    public List<string> GroundItems { get; private set; } = new();

    [ObservableProperty]
    private string? _selectedFarmHelm;

    [ObservableProperty]
    private string? _selectedFarmArmor;

    [ObservableProperty]
    private string? _selectedFarmCape;

    [ObservableProperty]
    private string? _selectedFarmWeapon;

    [ObservableProperty]
    private string? _selectedFarmPet;

    [ObservableProperty]
    private string? _selectedFarmGroundItem;

    [ObservableProperty]
    private string? _selectedSoloHelm;

    [ObservableProperty]
    private string? _selectedSoloArmor;

    [ObservableProperty]
    private string? _selectedSoloCape;

    [ObservableProperty]
    private string? _selectedSoloWeapon;

    [ObservableProperty]
    private string? _selectedSoloPet;

    [ObservableProperty]
    private string? _selectedSoloGroundItem;

    [ObservableProperty]
    private string? _selectedDodgeHelm;

    [ObservableProperty]
    private string? _selectedDodgeArmor;

    [ObservableProperty]
    private string? _selectedDodgeCape;

    [ObservableProperty]
    private string? _selectedDodgeWeapon;

    [ObservableProperty]
    private string? _selectedDodgePet;

    [ObservableProperty]
    private string? _selectedDodgeGroundItem;

    [ObservableProperty]
    private string? _selectedBossHelm;

    [ObservableProperty]
    private string? _selectedBossArmor;

    [ObservableProperty]
    private string? _selectedBossCape;

    [ObservableProperty]
    private string? _selectedBossWeapon;

    [ObservableProperty]
    private string? _selectedBossPet;

    [ObservableProperty]
    private string? _selectedBossGroundItem;

    [RelayCommand]
    private void RefreshInventory()
    {
        Helms = _inventory.Items?.Where(i => i.Category == ItemCategory.Helm && i.EnhancementLevel > 0).Select(i => i.Name).ToList() ?? new List<string>();
        Armors = _inventory.Items?.Where(i => i.Category == ItemCategory.Armor).Select(i => i.Name).ToList() ?? new List<string>();
        Capes = _inventory.Items?.Where(i => i.Category == ItemCategory.Cape && i.EnhancementLevel > 0).Select(i => i.Name).ToList() ?? new List<string>();
        Weapons = _inventory.Items?.Where(i => i.ItemGroup == "Weapon" && i.EnhancementLevel > 0).Select(i => i.Name).ToList() ?? new List<string>();
        Pets = _inventory.Items?.Where(i => i.Category == ItemCategory.Pet).Select(i => i.Name).ToList() ?? new List<string>();
        GroundItems = _inventory.Items?.Where(i => i.Category == ItemCategory.Misc).Select(i => i.Name).ToList() ?? new List<string>();

        foreach ((_, System.Func<string?> get, _, List<string> list) in GetSlotBindings())
        {
            string? selected = get();
            if (!string.IsNullOrEmpty(selected) && !list.Contains(selected))
                list.Add(selected);
        }

        SortSlotLists();

        OnPropertyChanged(nameof(Helms));
        OnPropertyChanged(nameof(Armors));
        OnPropertyChanged(nameof(Capes));
        OnPropertyChanged(nameof(Weapons));
        OnPropertyChanged(nameof(Pets));
        OnPropertyChanged(nameof(GroundItems));
    }

    public StringBuilder Save(StringBuilder builder)
    {
        foreach ((string key, System.Func<string?> get, _, _) in GetSlotBindings())
            builder.AppendLine($"{key}: {get()}");

        return builder;
    }

    public void SetValues(Dictionary<string, string> values)
    {
        foreach ((string key, _, System.Action<string?> set, List<string> list) in GetSlotBindings())
        {
            string value = values.TryGetValue(key, out string? found) ? found : string.Empty;
            set(value);
            if (!string.IsNullOrEmpty(value) && !list.Contains(value))
                list.Add(value);
        }

        SortSlotLists();
    }

    private void SortSlotLists()
    {
        Helms.Sort(System.StringComparer.OrdinalIgnoreCase);
        Armors.Sort(System.StringComparer.OrdinalIgnoreCase);
        Capes.Sort(System.StringComparer.OrdinalIgnoreCase);
        Weapons.Sort(System.StringComparer.OrdinalIgnoreCase);
        Pets.Sort(System.StringComparer.OrdinalIgnoreCase);
        GroundItems.Sort(System.StringComparer.OrdinalIgnoreCase);
    }

    private (string Key, System.Func<string?> Get, System.Action<string?> Set, List<string> List)[] GetSlotBindings() =>
    [
        ("Helm1Select", () => SelectedSoloHelm, v => SelectedSoloHelm = v, Helms),
        ("Armor1Select", () => SelectedSoloArmor, v => SelectedSoloArmor = v, Armors),
        ("Cape1Select", () => SelectedSoloCape, v => SelectedSoloCape = v, Capes),
        ("Weapon1Select", () => SelectedSoloWeapon, v => SelectedSoloWeapon = v, Weapons),
        ("Pet1Select", () => SelectedSoloPet, v => SelectedSoloPet = v, Pets),
        ("GroundItem1Select", () => SelectedSoloGroundItem, v => SelectedSoloGroundItem = v, GroundItems),
        ("Helm2Select", () => SelectedFarmHelm, v => SelectedFarmHelm = v, Helms),
        ("Armor2Select", () => SelectedFarmArmor, v => SelectedFarmArmor = v, Armors),
        ("Cape2Select", () => SelectedFarmCape, v => SelectedFarmCape = v, Capes),
        ("Weapon2Select", () => SelectedFarmWeapon, v => SelectedFarmWeapon = v, Weapons),
        ("Pet2Select", () => SelectedFarmPet, v => SelectedFarmPet = v, Pets),
        ("GroundItem2Select", () => SelectedFarmGroundItem, v => SelectedFarmGroundItem = v, GroundItems),
        ("Helm3Select", () => SelectedDodgeHelm, v => SelectedDodgeHelm = v, Helms),
        ("Armor3Select", () => SelectedDodgeArmor, v => SelectedDodgeArmor = v, Armors),
        ("Cape3Select", () => SelectedDodgeCape, v => SelectedDodgeCape = v, Capes),
        ("Weapon3Select", () => SelectedDodgeWeapon, v => SelectedDodgeWeapon = v, Weapons),
        ("Pet3Select", () => SelectedDodgePet, v => SelectedDodgePet = v, Pets),
        ("GroundItem3Select", () => SelectedDodgeGroundItem, v => SelectedDodgeGroundItem = v, GroundItems),
        ("Helm4Select", () => SelectedBossHelm, v => SelectedBossHelm = v, Helms),
        ("Armor4Select", () => SelectedBossArmor, v => SelectedBossArmor = v, Armors),
        ("Cape4Select", () => SelectedBossCape, v => SelectedBossCape = v, Capes),
        ("Weapon4Select", () => SelectedBossWeapon, v => SelectedBossWeapon = v, Weapons),
        ("Pet4Select", () => SelectedBossPet, v => SelectedBossPet = v, Pets),
        ("GroundItem4Select", () => SelectedBossGroundItem, v => SelectedBossGroundItem = v, GroundItems),
    ];
}