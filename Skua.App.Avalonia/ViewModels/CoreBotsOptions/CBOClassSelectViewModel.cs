using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Skua.Core.Interfaces;
using Skua.Core.Models.Items;
using Skua.Core.Models.Skills;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Skua.App.Avalonia.ViewModels.CoreBotsOptions;

public partial class CBOClassSelectViewModel : ObservableObject, IManageCBOptions
{
    private const string CurrentClassOption = "[Current]";

    private readonly IScriptInventory _inventory;
    private readonly IAdvancedSkillContainer _advancedSkills;
    private readonly IScriptPlayer _player;

    public CBOClassSelectViewModel(IScriptInventory inventory, IAdvancedSkillContainer advancedSkills, IScriptPlayer player)
    {
        _inventory = inventory;
        _advancedSkills = advancedSkills;
        _player = player;
    }

    public List<string> PlayerClasses { get; private set; } = new();

    private string? _selectedSoloClass;
    public string? SelectedSoloClass
    {
        get => _selectedSoloClass;
        set
        {
            if (SetProperty(ref _selectedSoloClass, value) && value is not null)
                ApplyModesForClass(value, SoloUseModes = new(), SoloModeStrings = new(),
                    nameof(SoloUseModes), nameof(SoloModeStrings),
                    SelectedSoloUseMode, v => SelectedSoloUseMode = v,
                    SelectedSoloModeString, v => SelectedSoloModeString = v);
        }
    }

    public List<ClassUseMode> SoloUseModes { get; private set; } = new();
    public List<string> SoloModeStrings { get; private set; } = new();

    [ObservableProperty]
    private ClassUseMode? _selectedSoloUseMode;

    [ObservableProperty]
    private string? _selectedSoloModeString;

    partial void OnSelectedSoloModeStringChanged(string? value) =>
        SyncModeFromString(value, v => SelectedSoloUseMode = v);

    partial void OnSelectedSoloUseModeChanged(ClassUseMode? value) =>
        SyncStringFromMode(value, SelectedSoloModeString, v => SelectedSoloModeString = v);

    [ObservableProperty]
    private bool _useSoloEquipment;

    private string? _selectedFarmClass;
    public string? SelectedFarmClass
    {
        get => _selectedFarmClass;
        set
        {
            if (SetProperty(ref _selectedFarmClass, value) && value is not null)
                ApplyModesForClass(value, FarmUseModes = new(), FarmModeStrings = new(),
                    nameof(FarmUseModes), nameof(FarmModeStrings),
                    SelectedFarmUseMode, v => SelectedFarmUseMode = v,
                    SelectedFarmModeString, v => SelectedFarmModeString = v);
        }
    }

    public List<ClassUseMode> FarmUseModes { get; private set; } = new();
    public List<string> FarmModeStrings { get; private set; } = new();

    [ObservableProperty]
    private ClassUseMode? _selectedFarmUseMode;

    [ObservableProperty]
    private string? _selectedFarmModeString;

    partial void OnSelectedFarmModeStringChanged(string? value) =>
        SyncModeFromString(value, v => SelectedFarmUseMode = v);

    partial void OnSelectedFarmUseModeChanged(ClassUseMode? value) =>
        SyncStringFromMode(value, SelectedFarmModeString, v => SelectedFarmModeString = v);

    [ObservableProperty]
    private bool _useFarmEquipment;

    private string? _selectedDodgeClass;
    public string? SelectedDodgeClass
    {
        get => _selectedDodgeClass;
        set
        {
            if (SetProperty(ref _selectedDodgeClass, value) && value is not null)
                ApplyModesForClass(value, DodgeUseModes = new(), DodgeModeStrings = new(),
                    nameof(DodgeUseModes), nameof(DodgeModeStrings),
                    SelectedDodgeUseMode, v => SelectedDodgeUseMode = v,
                    SelectedDodgeModeString, v => SelectedDodgeModeString = v);
        }
    }

    public List<ClassUseMode> DodgeUseModes { get; private set; } = new();
    public List<string> DodgeModeStrings { get; private set; } = new();

    [ObservableProperty]
    private ClassUseMode? _selectedDodgeUseMode;

    [ObservableProperty]
    private string? _selectedDodgeModeString;

    partial void OnSelectedDodgeModeStringChanged(string? value) =>
        SyncModeFromString(value, v => SelectedDodgeUseMode = v);

    partial void OnSelectedDodgeUseModeChanged(ClassUseMode? value) =>
        SyncStringFromMode(value, SelectedDodgeModeString, v => SelectedDodgeModeString = v);

    [ObservableProperty]
    private bool _useDodgeEquipment;

    private string? _selectedBossClass;
    public string? SelectedBossClass
    {
        get => _selectedBossClass;
        set
        {
            if (SetProperty(ref _selectedBossClass, value) && value is not null)
                ApplyModesForClass(value, BossUseModes = new(), BossModeStrings = new(),
                    nameof(BossUseModes), nameof(BossModeStrings),
                    SelectedBossUseMode, v => SelectedBossUseMode = v,
                    SelectedBossModeString, v => SelectedBossModeString = v);
        }
    }

    public List<ClassUseMode> BossUseModes { get; private set; } = new();
    public List<string> BossModeStrings { get; private set; } = new();

    [ObservableProperty]
    private ClassUseMode? _selectedBossUseMode;

    [ObservableProperty]
    private string? _selectedBossModeString;

    partial void OnSelectedBossModeStringChanged(string? value) =>
        SyncModeFromString(value, v => SelectedBossUseMode = v);

    partial void OnSelectedBossUseModeChanged(ClassUseMode? value) =>
        SyncStringFromMode(value, SelectedBossModeString, v => SelectedBossModeString = v);

    [ObservableProperty]
    private bool _useBossEquipment;

    private void ApplyModesForClass(
        string selectedClass,
        List<ClassUseMode> useModes,
        List<string> modeStrings,
        string useModesProperty,
        string modeStringsProperty,
        ClassUseMode? currentMode,
        Action<ClassUseMode?> setMode,
        string? currentModeString,
        Action<string?> setModeString)
    {
        string classToUse = selectedClass;
        if (selectedClass == CurrentClassOption)
        {
            classToUse = _player.CurrentClass?.Name ?? string.Empty;
            if (string.IsNullOrEmpty(classToUse))
            {
                useModes.Add(ClassUseMode.Base);
            }
            else
            {
                HashSet<ClassUseMode> skillModes = new();
                foreach (AdvancedSkill skill in _advancedSkills.LoadedSkills)
                {
                    if (skill.ClassName == classToUse)
                        skillModes.Add(skill.ClassUseMode);
                }

                if (skillModes.Count > 0)
                {
                    useModes.AddRange(skillModes);
                }
                else
                {
                    useModes.Add(ClassUseMode.Base);
                    EnsureSkillEntryExists(classToUse);
                }
            }
        }
        else
        {
            foreach (AdvancedSkill skill in _advancedSkills.LoadedSkills)
            {
                if (skill.ClassName == classToUse)
                    useModes.Add(skill.ClassUseMode);
            }
        }

        Dictionary<string, List<string>> classModes = _advancedSkills.GetAvailableClassModes();
        if (classModes.TryGetValue(classToUse, out List<string>? modes))
            modeStrings.AddRange(modes.OrderBy(x => x));

        OnPropertyChanged(useModesProperty);
        OnPropertyChanged(modeStringsProperty);
        if (currentMode is null)
            setMode(useModes.FirstOrDefault());
        if (currentModeString is null && modeStrings.Count > 0)
            setModeString(modeStrings.FirstOrDefault());
    }

    private static void SyncModeFromString(string? value, Action<ClassUseMode?> setMode)
    {
        if (!string.IsNullOrWhiteSpace(value) && Enum.TryParse(typeof(ClassUseMode), value, true, out object? result))
            setMode((ClassUseMode)result!);
    }

    private static void SyncStringFromMode(ClassUseMode? value, string? currentModeString, Action<string?> setModeString)
    {
        string? mode = value?.ToString();
        if (!string.IsNullOrEmpty(mode) && currentModeString != mode)
            setModeString(mode);
    }

    private void SortPlayerClasses()
    {
        List<string> sortedClasses = PlayerClasses
            .Where(name => name != CurrentClassOption)
            .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        PlayerClasses = new List<string> { CurrentClassOption };
        PlayerClasses.AddRange(sortedClasses);

        OnPropertyChanged(nameof(PlayerClasses));
    }

    private void EnsureSkillEntryExists(string className)
    {
        foreach (AdvancedSkill skill in _advancedSkills.LoadedSkills)
        {
            if (skill.ClassName == className)
                return;
        }

        _advancedSkills.Add(new AdvancedSkill(className, "1 | 2 | 3 | 4", 100, ClassUseMode.Base, SkillUseMode.UseIfAvailable));
    }

    [RelayCommand]
    private void ReloadClasses()
    {
        string? solo = SelectedSoloClass, farm = SelectedFarmClass, dodge = SelectedDodgeClass, boss = SelectedBossClass;

        PlayerClasses = new List<string> { CurrentClassOption };
        if (_inventory.Items is not null)
        {
            foreach (InventoryItem item in _inventory.Items)
            {
                if (item.Category == ItemCategory.Class)
                    PlayerClasses.Add(item.Name);
            }
        }

        foreach (string? picked in new[] { solo, farm, dodge, boss })
        {
            if (!string.IsNullOrEmpty(picked) && !PlayerClasses.Contains(picked))
                PlayerClasses.Add(picked);
        }

        SortPlayerClasses();

        SelectedSoloClass = solo;
        SelectedFarmClass = farm;
        SelectedDodgeClass = dodge;
        SelectedBossClass = boss;
    }

    [RelayCommand]
    private void RefreshClasses()
    {
        (bool Equip, ClassUseMode? Mode, string? Preset) solo = (UseSoloEquipment, SelectedSoloUseMode, SelectedSoloModeString);
        (bool Equip, ClassUseMode? Mode, string? Preset) farm = (UseFarmEquipment, SelectedFarmUseMode, SelectedFarmModeString);
        (bool Equip, ClassUseMode? Mode, string? Preset) dodge = (UseDodgeEquipment, SelectedDodgeUseMode, SelectedDodgeModeString);
        (bool Equip, ClassUseMode? Mode, string? Preset) boss = (UseBossEquipment, SelectedBossUseMode, SelectedBossModeString);

        Dictionary<string, string> selections = new();
        AddClassSelection(selections, "Solo", SelectedSoloClass);
        AddClassSelection(selections, "Farm", SelectedFarmClass);
        AddClassSelection(selections, "Dodge", SelectedDodgeClass);
        AddClassSelection(selections, "Boss", SelectedBossClass);
        SetValues(selections);

        RestoreSlotState(solo, v => UseSoloEquipment = v, v => SelectedSoloUseMode = v, v => SelectedSoloModeString = v);
        RestoreSlotState(farm, v => UseFarmEquipment = v, v => SelectedFarmUseMode = v, v => SelectedFarmModeString = v);
        RestoreSlotState(dodge, v => UseDodgeEquipment = v, v => SelectedDodgeUseMode = v, v => SelectedDodgeModeString = v);
        RestoreSlotState(boss, v => UseBossEquipment = v, v => SelectedBossUseMode = v, v => SelectedBossModeString = v);
    }

    private static void RestoreSlotState(
        (bool Equip, ClassUseMode? Mode, string? Preset) state,
        Action<bool> setEquip,
        Action<ClassUseMode?> setMode,
        Action<string?> setPreset)
    {
        setEquip(state.Equip);
        setMode(state.Mode);
        if (state.Preset is not null)
            setPreset(state.Preset);
    }

    private static void AddClassSelection(Dictionary<string, string> selections, string slot, string? className)
    {
        if (!string.IsNullOrEmpty(className))
            selections[$"{slot}ClassSelect"] = className;
    }

    public StringBuilder Save(StringBuilder builder)
    {
        SaveClassSlot(builder, "Solo", SelectedSoloClass, UseSoloEquipment, SelectedSoloUseMode);
        SaveClassSlot(builder, "Farm", SelectedFarmClass, UseFarmEquipment, SelectedFarmUseMode);
        SaveClassSlot(builder, "Dodge", SelectedDodgeClass, UseDodgeEquipment, SelectedDodgeUseMode);
        SaveClassSlot(builder, "Boss", SelectedBossClass, UseBossEquipment, SelectedBossUseMode);
        return builder;
    }

    public void SetValues(Dictionary<string, string> values)
    {
        ReloadClasses();

        LoadClassSlot(values, "Solo", v => SelectedSoloClass = v, v => UseSoloEquipment = v, v => SelectedSoloUseMode = v);
        LoadClassSlot(values, "Farm", v => SelectedFarmClass = v, v => UseFarmEquipment = v, v => SelectedFarmUseMode = v);
        LoadClassSlot(values, "Dodge", v => SelectedDodgeClass = v, v => UseDodgeEquipment = v, v => SelectedDodgeUseMode = v);
        LoadClassSlot(values, "Boss", v => SelectedBossClass = v, v => UseBossEquipment = v, v => SelectedBossUseMode = v);
    }

    private static void SaveClassSlot(StringBuilder builder, string prefix, string? selectedClass, bool useEquip, ClassUseMode? useMode)
    {
        string resolved = selectedClass == CurrentClassOption ? CurrentClassOption : selectedClass ?? string.Empty;
        builder.AppendLine($"{prefix}ClassSelect: {resolved}");
        builder.AppendLine($"{prefix}EquipCheck: {useEquip}");
        builder.AppendLine($"{prefix}ModeSelect: {useMode}");
    }

    private void LoadClassSlot(
        Dictionary<string, string> values,
        string prefix,
        Action<string?> setClass,
        Action<bool> setEquip,
        Action<ClassUseMode?> setMode)
    {
        if (values.TryGetValue($"{prefix}ClassSelect", out string? classValue))
        {
            if (classValue != CurrentClassOption && !PlayerClasses.Contains(classValue))
            {
                PlayerClasses.Add(classValue);
                SortPlayerClasses();
            }
            setClass(classValue);
            setEquip(values.TryGetValue($"{prefix}EquipCheck", out string? check) && Convert.ToBoolean(check));
            setMode(values.TryGetValue($"{prefix}ModeSelect", out string? mode) && !string.IsNullOrWhiteSpace(mode)
                && Enum.TryParse(typeof(ClassUseMode), mode, true, out object? result)
                ? (ClassUseMode)result!
                : ClassUseMode.Base);
        }
        else
        {
            setClass(string.Empty);
            setEquip(false);
            setMode(ClassUseMode.Base);
        }
    }
}
