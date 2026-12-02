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

public partial class ClassRoleSlotViewModel : ObservableObject
{
    private const string CurrentClassOption = "[Current]";

    private readonly IAdvancedSkillContainer _advancedSkills;
    private readonly IScriptPlayer _player;

    public ClassRoleSlotViewModel(string prefix, IAdvancedSkillContainer advancedSkills, IScriptPlayer player)
    {
        Prefix = prefix;
        _advancedSkills = advancedSkills;
        _player = player;
    }

    public string Prefix { get; }

    private string? _selectedClass;
    public string? SelectedClass
    {
        get => _selectedClass;
        set
        {
            if (SetProperty(ref _selectedClass, value) && value is not null)
                ApplyModesForClass(value);
        }
    }

    public List<ClassUseMode> UseModes { get; private set; } = new();
    public List<string> ModeStrings { get; private set; } = new();

    [ObservableProperty]
    private ClassUseMode? _selectedUseMode;

    [ObservableProperty]
    private string? _selectedModeString;

    partial void OnSelectedModeStringChanged(string? value)
    {
        if (!string.IsNullOrWhiteSpace(value) && Enum.TryParse(typeof(ClassUseMode), value, true, out object? result))
            SelectedUseMode = (ClassUseMode)result!;
    }

    partial void OnSelectedUseModeChanged(ClassUseMode? value)
    {
        string? mode = value?.ToString();
        if (!string.IsNullOrEmpty(mode) && SelectedModeString != mode)
            SelectedModeString = mode;
    }

    [ObservableProperty]
    private bool _useEquipment;

    private void ApplyModesForClass(string selectedClass)
    {
        UseModes = new();
        ModeStrings = new();

        string classToUse = selectedClass;
        if (selectedClass == CurrentClassOption)
        {
            classToUse = _player.CurrentClass?.Name ?? string.Empty;
            if (string.IsNullOrEmpty(classToUse))
            {
                UseModes.Add(ClassUseMode.Base);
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
                    UseModes.AddRange(skillModes);
                }
                else
                {
                    UseModes.Add(ClassUseMode.Base);
                    EnsureSkillEntryExists(classToUse);
                }
            }
        }
        else
        {
            foreach (AdvancedSkill skill in _advancedSkills.LoadedSkills)
            {
                if (skill.ClassName == classToUse)
                    UseModes.Add(skill.ClassUseMode);
            }
        }

        Dictionary<string, List<string>> classModes = _advancedSkills.GetAvailableClassModes();
        if (classModes.TryGetValue(classToUse, out List<string>? modes))
            ModeStrings.AddRange(modes.OrderBy(x => x));

        OnPropertyChanged(nameof(UseModes));
        OnPropertyChanged(nameof(ModeStrings));
        SelectedUseMode ??= UseModes.FirstOrDefault();
        if (SelectedModeString is null && ModeStrings.Count > 0)
            SelectedModeString = ModeStrings.FirstOrDefault();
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

    internal (bool Equip, ClassUseMode? Mode, string? Preset) CaptureState()
        => (UseEquipment, SelectedUseMode, SelectedModeString);

    internal void RestoreState((bool Equip, ClassUseMode? Mode, string? Preset) state)
    {
        UseEquipment = state.Equip;
        SelectedUseMode = state.Mode;
        if (state.Preset is not null)
            SelectedModeString = state.Preset;
    }

    internal void Save(StringBuilder builder)
    {
        string resolved = SelectedClass == CurrentClassOption ? CurrentClassOption : SelectedClass ?? string.Empty;
        builder.AppendLine($"{Prefix}ClassSelect: {resolved}");
        builder.AppendLine($"{Prefix}EquipCheck: {UseEquipment}");
        builder.AppendLine($"{Prefix}ModeSelect: {SelectedUseMode}");
    }

    internal void Load(Dictionary<string, string> values, List<string> playerClasses, Action sortClasses)
    {
        if (values.TryGetValue($"{Prefix}ClassSelect", out string? classValue))
        {
            if (classValue != CurrentClassOption && !playerClasses.Contains(classValue))
            {
                playerClasses.Add(classValue);
                sortClasses();
            }

            SelectedClass = classValue;
            UseEquipment = values.TryGetValue($"{Prefix}EquipCheck", out string? check) &&
                           bool.TryParse(check, out bool equip) && equip;
            SelectedUseMode = values.TryGetValue($"{Prefix}ModeSelect", out string? mode) &&
                              !string.IsNullOrWhiteSpace(mode) &&
                              Enum.TryParse(typeof(ClassUseMode), mode, true, out object? result)
                ? (ClassUseMode)result!
                : ClassUseMode.Base;
        }
        else
        {
            SelectedClass = string.Empty;
            UseEquipment = false;
            SelectedUseMode = ClassUseMode.Base;
        }
    }
}

public partial class CBOClassSelectViewModel : ObservableObject, IManageCBOptions
{
    private const string CurrentClassOption = "[Current]";

    private readonly IScriptInventory _inventory;
    private readonly ClassRoleSlotViewModel[] _slots;

    public CBOClassSelectViewModel(IScriptInventory inventory, IAdvancedSkillContainer advancedSkills, IScriptPlayer player)
    {
        _inventory = inventory;
        Solo = new("Solo", advancedSkills, player);
        Farm = new("Farm", advancedSkills, player);
        Dodge = new("Dodge", advancedSkills, player);
        Boss = new("Boss", advancedSkills, player);
        _slots = [Solo, Farm, Dodge, Boss];
    }

    public List<string> PlayerClasses { get; private set; } = new();

    public ClassRoleSlotViewModel Solo { get; }
    public ClassRoleSlotViewModel Farm { get; }
    public ClassRoleSlotViewModel Dodge { get; }
    public ClassRoleSlotViewModel Boss { get; }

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

    [RelayCommand]
    private void ReloadClasses()
    {
        string?[] pickedClasses = _slots.Select(s => s.SelectedClass).ToArray();

        PlayerClasses = new List<string> { CurrentClassOption };
        if (_inventory.Items is not null)
        {
            foreach (InventoryItem item in _inventory.Items)
            {
                if (item.Category == ItemCategory.Class)
                    PlayerClasses.Add(item.Name);
            }
        }

        foreach (string? picked in pickedClasses)
        {
            if (!string.IsNullOrEmpty(picked) && !PlayerClasses.Contains(picked))
                PlayerClasses.Add(picked);
        }

        SortPlayerClasses();

        for (int i = 0; i < _slots.Length; i++)
            _slots[i].SelectedClass = pickedClasses[i];
    }

    [RelayCommand]
    private void RefreshClasses()
    {
        var savedStates = _slots.Select(s => s.CaptureState()).ToArray();

        Dictionary<string, string> selections = new();
        foreach (ClassRoleSlotViewModel slot in _slots)
        {
            if (!string.IsNullOrEmpty(slot.SelectedClass))
                selections[$"{slot.Prefix}ClassSelect"] = slot.SelectedClass;
        }
        SetValues(selections);

        for (int i = 0; i < _slots.Length; i++)
            _slots[i].RestoreState(savedStates[i]);
    }

    public StringBuilder Save(StringBuilder builder)
    {
        foreach (ClassRoleSlotViewModel slot in _slots)
            slot.Save(builder);
        return builder;
    }

    public void SetValues(Dictionary<string, string> values)
    {
        ReloadClasses();

        foreach (ClassRoleSlotViewModel slot in _slots)
            slot.Load(values, PlayerClasses, SortPlayerClasses);
    }
}
