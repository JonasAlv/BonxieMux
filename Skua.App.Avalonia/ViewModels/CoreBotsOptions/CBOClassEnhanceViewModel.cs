using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Skua.Core.Enhancement;
using Skua.Core.Interfaces;
using Skua.Core.Models;
using Skua.Core.Models.Items;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

namespace Skua.App.Avalonia.ViewModels.CoreBotsOptions;

public partial class ClassEnhanceEntryViewModel : ObservableObject
{
    public ClassEnhanceEntryViewModel(string key, string displayName, ClassEnhanceProfile recommended, bool isCurrent = false)
    {
        Key = key;
        DisplayName = displayName;
        Recommended = recommended;
        IsCurrent = isCurrent;
        _profile = recommended;
    }

    public string Key { get; private set; }
    public bool IsCurrent { get; }

    [ObservableProperty]
    private string _displayName;

    [ObservableProperty]
    private ClassEnhanceProfile _recommended;

    [ObservableProperty]
    private ClassEnhanceProfile _profile;

    [ObservableProperty]
    private bool _isOwned;

    [ObservableProperty]
    private bool _isActiveProfile;

    public void UpdateCurrentClass(string? className, ClassEnhanceProfile recommended)
    {
        if (!IsCurrent)
            return;

        if (string.IsNullOrWhiteSpace(className))
        {
            Key = ClassEnhanceCatalog.DefaultKey;
            DisplayName = "Current";
            Recommended = ClassEnhanceProfile.DefaultFallback;
            if (!IsActiveProfile)
                Profile = Recommended;
            return;
        }

        string trimmed = className.Trim();
        Key = trimmed.ToLowerInvariant();
        DisplayName = $"Current ({trimmed})";
        Recommended = recommended;
        if (!IsActiveProfile)
            Profile = Recommended;
    }
}

public partial class CBOClassEnhanceViewModel : ObservableObject, IManageCBOptions
{
    private const string Prefix = "ClassEnh[";
    private const string Suffix = "]";

    private readonly IScriptInventory _inventory;
    private readonly IScriptBank _bank;
    private readonly IScriptPlayer _player;
    private readonly IScriptManager _scriptManager;
    private readonly IFileDialogService _fileDialogService;
    private readonly IDialogService _dialogService;

    private readonly List<ClassEnhanceEntryViewModel> _allEntries = new();
    private bool _suppressSlotUpdate;

    public event Action? RequestSave;

    public CBOClassEnhanceViewModel(
        IScriptInventory inventory,
        IScriptBank bank,
        IScriptPlayer player,
        IScriptManager scriptManager,
        IFileDialogService fileDialogService,
        IDialogService dialogService)
    {
        _inventory = inventory;
        _bank = bank;
        _player = player;
        _scriptManager = scriptManager;
        _fileDialogService = fileDialogService;
        _dialogService = dialogService;

        BuildCatalog();
        RefreshOwnedClasses();
        SelectedEntry = _allEntries.FirstOrDefault();
    }

    public IReadOnlyList<string> BaseOptions => ClassEnhanceCatalog.BaseOptions;
    public IReadOnlyList<string> WeaponForgeOptions => ClassEnhanceCatalog.WeaponForgeOptions;
    public IReadOnlyList<string> WeaponAweOptions => ClassEnhanceCatalog.WeaponAweOptions;
    public IReadOnlyList<string> CapeOptions => ClassEnhanceCatalog.CapeOptions;
    public IReadOnlyList<string> HelmOptions => ClassEnhanceCatalog.HelmOptions;

    public ObservableCollection<ClassEnhanceEntryViewModel> FilteredEntries { get; } = new();

    [ObservableProperty]
    private ClassEnhanceEntryViewModel? _selectedEntry;

    [ObservableProperty]
    private string _searchText = string.Empty;

    [ObservableProperty]
    private bool _onlyOwnedClasses;

    [ObservableProperty]
    private bool _useCustomProfile;

    [ObservableProperty]
    private string _selectedBase = "Lucky";

    [ObservableProperty]
    private string _selectedWeaponForge = "Base";

    [ObservableProperty]
    private string _selectedWeaponAwe = "Base";

    [ObservableProperty]
    private string _selectedCape = "Base";

    [ObservableProperty]
    private string _selectedHelm = "Base";

    [ObservableProperty]
    private string _statusMessage = string.Empty;

    [ObservableProperty]
    private bool _isEnhancing;

    private void BuildCatalog()
    {
        _allEntries.Clear();
        _allEntries.Add(new ClassEnhanceEntryViewModel(
            ClassEnhanceCatalog.DefaultKey,
            "Current",
            ClassEnhanceProfile.DefaultFallback,
            isCurrent: true));

        foreach (KeyValuePair<string, ClassEnhanceProfile> kvp in ClassEnhanceCatalog.Recommended
                     .OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
        {
            _allEntries.Add(new ClassEnhanceEntryViewModel(
                kvp.Key.ToLowerInvariant(),
                kvp.Key,
                kvp.Value));
        }
    }

    public void RefreshOwnedClasses()
    {
        string? currentClassName = _player.CurrentClass?.Name?.Trim();
        ClassEnhanceEntryViewModel? currentEntry = _allEntries.FirstOrDefault(e => e.IsCurrent);
        if (currentEntry is not null)
        {
            ClassEnhanceProfile rec = !string.IsNullOrEmpty(currentClassName)
                && ClassEnhanceCatalog.Recommended.TryGetValue(currentClassName, out ClassEnhanceProfile? found)
                ? found
                : ClassEnhanceProfile.DefaultFallback;

            currentEntry.UpdateCurrentClass(currentClassName, rec);
            currentEntry.IsOwned = !string.IsNullOrEmpty(currentClassName);
        }

        HashSet<string> owned = new(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrEmpty(currentClassName))
            owned.Add(currentClassName);

        AddOwnedClassesFrom(_inventory.Items, owned);
        AddOwnedClassesFrom(_inventory.EquippedItems, owned);
        if (_bank.Loaded)
            AddOwnedClassesFrom(_bank.Items, owned);

        // Add any owned class not present in the built-in catalog
        foreach (string ownedName in owned.OrderBy(n => n, StringComparer.OrdinalIgnoreCase))
        {
            string key = ownedName.ToLowerInvariant();
            if (_allEntries.All(e => e.IsCurrent || !string.Equals(e.Key, key, StringComparison.OrdinalIgnoreCase)))
            {
                _allEntries.Add(new ClassEnhanceEntryViewModel(
                    key,
                    ownedName,
                    ClassEnhanceProfile.DefaultFallback));
            }
        }

        foreach (ClassEnhanceEntryViewModel entry in _allEntries)
        {
            if (!entry.IsCurrent)
                entry.IsOwned = owned.Contains(entry.DisplayName);
        }

        // Keep Current synced with its equipped class's active custom profile (if any).
        if (currentEntry is not null && !string.IsNullOrEmpty(currentClassName))
        {
            ClassEnhanceEntryViewModel? activeCatalog = _allEntries.FirstOrDefault(e =>
                !e.IsCurrent && e.IsActiveProfile && string.Equals(e.Key, currentEntry.Key, StringComparison.OrdinalIgnoreCase));
            if (activeCatalog is not null)
            {
                currentEntry.IsActiveProfile = true;
                currentEntry.Profile = activeCatalog.Profile;
            }
            else
            {
                currentEntry.IsActiveProfile = false;
                currentEntry.Profile = currentEntry.Recommended;
            }
        }

        ApplyFilter();
        SyncSlotsFromEntry(SelectedEntry);
    }

    private static void AddOwnedClassesFrom(IEnumerable<InventoryItem>? items, HashSet<string> owned)
    {
        if (items is null)
            return;

        foreach (InventoryItem item in items)
        {
            if (item.Category == ItemCategory.Class && !string.IsNullOrWhiteSpace(item.Name))
                owned.Add(item.Name.Trim());
        }
    }

    partial void OnSearchTextChanged(string value) => ApplyFilter();

    partial void OnOnlyOwnedClassesChanged(bool value) => RefreshOwnedClasses();

    partial void OnSelectedEntryChanged(ClassEnhanceEntryViewModel? value)
    {
        SyncSlotsFromEntry(value);
    }

    partial void OnUseCustomProfileChanged(bool value)
    {
        if (_suppressSlotUpdate || SelectedEntry is null)
            return;

        if (value)
        {
            ActivateEntry(SelectedEntry, BuildProfileFromSlots());
        }
        else
        {
            DeactivateKey(SelectedEntry.Key);
            SyncSlotsFromEntry(SelectedEntry);
            StatusMessage = $"Reset {SelectedEntry.DisplayName} to recommended setup.";
        }
    }

    partial void OnSelectedBaseChanged(string value) => OnSlotEdited();
    partial void OnSelectedWeaponForgeChanged(string value) => OnSlotEdited();
    partial void OnSelectedWeaponAweChanged(string value) => OnSlotEdited();
    partial void OnSelectedCapeChanged(string value) => OnSlotEdited();
    partial void OnSelectedHelmChanged(string value) => OnSlotEdited();

    private void OnSlotEdited()
    {
        if (_suppressSlotUpdate || SelectedEntry is null)
            return;

        ActivateEntry(SelectedEntry, BuildProfileFromSlots());
    }

    private ClassEnhanceProfile BuildProfileFromSlots() =>
        new(
            string.IsNullOrWhiteSpace(SelectedBase) ? "Lucky" : SelectedBase,
            string.IsNullOrWhiteSpace(SelectedWeaponForge) ? "Base" : SelectedWeaponForge,
            string.IsNullOrWhiteSpace(SelectedWeaponAwe) ? "Base" : SelectedWeaponAwe,
            string.IsNullOrWhiteSpace(SelectedCape) ? "Base" : SelectedCape,
            string.IsNullOrWhiteSpace(SelectedHelm) ? "Base" : SelectedHelm);

    private void ActivateEntry(ClassEnhanceEntryViewModel target, ClassEnhanceProfile profile)
    {
        // Keep Current and its matching catalog entry in sync without disturbing other classes' profiles.
        foreach (ClassEnhanceEntryViewModel entry in _allEntries)
        {
            if (ReferenceEquals(entry, target)
                || string.Equals(entry.Key, target.Key, StringComparison.OrdinalIgnoreCase))
            {
                entry.Profile = profile;
                entry.IsActiveProfile = true;
            }
        }

        _suppressSlotUpdate = true;
        try
        {
            UseCustomProfile = true;
        }
        finally
        {
            _suppressSlotUpdate = false;
        }

        StatusMessage = $"Custom profile active for {target.DisplayName}.";
    }

    private void SyncSlotsFromEntry(ClassEnhanceEntryViewModel? entry)
    {
        _suppressSlotUpdate = true;
        try
        {
            if (entry is null)
            {
                UseCustomProfile = false;
                SelectedBase = "Lucky";
                SelectedWeaponForge = "Base";
                SelectedWeaponAwe = "Base";
                SelectedCape = "Base";
                SelectedHelm = "Base";
                return;
            }

            UseCustomProfile = entry.IsActiveProfile;
            SelectedBase = entry.Profile.Base;
            SelectedWeaponForge = entry.Profile.WeaponForge;
            SelectedWeaponAwe = entry.Profile.WeaponAwe;
            SelectedCape = entry.Profile.Cape;
            SelectedHelm = entry.Profile.Helm;
        }
        finally
        {
            _suppressSlotUpdate = false;
        }
    }

    private void ApplyFilter()
    {
        string query = SearchText?.Trim() ?? string.Empty;
        ClassEnhanceEntryViewModel? previous = SelectedEntry;

        _suppressSlotUpdate = true;
        try
        {
            FilteredEntries.Clear();
            foreach (ClassEnhanceEntryViewModel entry in _allEntries)
            {
                if (OnlyOwnedClasses && !entry.IsCurrent && !entry.IsOwned)
                    continue;

                if (!string.IsNullOrEmpty(query)
                    && !entry.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                FilteredEntries.Add(entry);
            }

            if (previous is not null && FilteredEntries.Contains(previous))
                SelectedEntry = previous;
            else if (FilteredEntries.Count > 0)
                SelectedEntry = FilteredEntries[0];
        }
        finally
        {
            _suppressSlotUpdate = false;
        }

        SyncSlotsFromEntry(SelectedEntry);
    }

    private void DeactivateKey(string key)
    {
        foreach (ClassEnhanceEntryViewModel entry in _allEntries)
        {
            if (string.Equals(entry.Key, key, StringComparison.OrdinalIgnoreCase))
            {
                entry.IsActiveProfile = false;
                entry.Profile = entry.Recommended;
            }
        }
    }

    [RelayCommand]
    private void ResetToRecommended()
    {
        if (SelectedEntry is null)
            return;

        DeactivateKey(SelectedEntry.Key);
        SyncSlotsFromEntry(SelectedEntry);
        StatusMessage = $"Reset {SelectedEntry.DisplayName} to recommended setup.";
    }

    [RelayCommand]
    private async Task EnhanceAsync()
    {
        if (IsEnhancing)
            return;

        if (!_player.LoggedIn || string.IsNullOrWhiteSpace(_player.Username))
        {
            _dialogService.ShowMessageBox("Login first before enhancing your equipped gear.", "Class Enhance");
            return;
        }

        if (_player.CurrentClass is null || string.IsNullOrWhiteSpace(_player.CurrentClass.Name))
        {
            _dialogService.ShowMessageBox("Could not detect your currently equipped class.", "Class Enhance");
            return;
        }

        if (_scriptManager.ScriptRunning)
        {
            _dialogService.ShowMessageBox("Stop the running script before enhancing equipped gear.", "Class Enhance");
            return;
        }

        RequestSave?.Invoke();

        string tempPath = Path.Combine(ClientFileSources.SkuaScriptsDIR, ".class_enhance_temp.cs");
        string previousScript = _scriptManager.LoadedScript;

        string scriptSource = """
            //cs_include Scripts/CoreBots.cs
            //cs_include Scripts/CoreAdvanced.cs
            using Skua.Core.Interfaces;

            public class ClassEnhanceRunner
            {
                private IScriptInterface Bot => IScriptInterface.Instance;
                private CoreBots Core => CoreBots.Instance;
                private CoreAdvanced Adv => new();

                public void ScriptMain(IScriptInterface bot)
                {
                    Core.SetOptions(disableClassSwap: true);
                    string? cls = Bot.Player.CurrentClass?.Name;
                    if (!string.IsNullOrWhiteSpace(cls))
                        Adv.SmartEnhance(cls);
                    Core.SetOptions(false);
                }
            }
            """;

        IsEnhancing = true;
        StatusMessage = $"Enhancing equipped gear for {_player.CurrentClass.Name}...";
        try
        {
            Directory.CreateDirectory(ClientFileSources.SkuaScriptsDIR);
            await File.WriteAllTextAsync(tempPath, scriptSource);

            _scriptManager.SetLoadedScript(tempPath);
            Exception? startEx = await _scriptManager.StartScript();
            if (startEx is not null)
            {
                _dialogService.ShowMessageBox($"Failed to run enhance script: {startEx.Message}", "Class Enhance");
                StatusMessage = "Enhance failed to start.";
                return;
            }

            // Wait for the one-shot enhance script to complete (bounded to 2 minutes).
            for (int i = 0; i < 480 && _scriptManager.ScriptRunning; i++)
                await Task.Delay(250);

            StatusMessage = $"Enhanced equipped gear for {_player.CurrentClass.Name}.";
        }
        finally
        {
            if (!string.IsNullOrEmpty(previousScript))
                _scriptManager.SetLoadedScript(previousScript);

            try
            {
                if (File.Exists(tempPath))
                    File.Delete(tempPath);
            }
            catch
            {
            }

            IsEnhancing = false;
        }
    }

    [RelayCommand]
    private void ExportProfile()
    {
        ClassEnhanceEntryViewModel? target = _allEntries.FirstOrDefault(e => e.IsActiveProfile) ?? SelectedEntry;
        if (target is null)
            return;

        string? path = _fileDialogService.Save("JSON files (*.json)|*.json");
        if (string.IsNullOrWhiteSpace(path))
            return;

        ExportedClassEnhanceDto dto = new(
            target.IsCurrent ? (_player.CurrentClass?.Name ?? target.DisplayName) : target.DisplayName,
            target.Profile.Base,
            target.Profile.WeaponForge,
            target.Profile.WeaponAwe,
            target.Profile.Cape,
            target.Profile.Helm);

        string json = JsonSerializer.Serialize(dto, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(path, json);
        StatusMessage = $"Exported profile '{target.DisplayName}' to {Path.GetFileName(path)}.";
    }

    [RelayCommand]
    private void ImportProfile()
    {
        string? path = _fileDialogService.OpenFile("JSON files (*.json)|*.json");
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return;

        try
        {
            string json = File.ReadAllText(path);
            ExportedClassEnhanceDto? dto = JsonSerializer.Deserialize<ExportedClassEnhanceDto>(json);
            if (dto is null || string.IsNullOrWhiteSpace(dto.ClassName) || string.IsNullOrWhiteSpace(dto.Base))
            {
                _dialogService.ShowMessageBox("Invalid Class Enhance profile JSON file.", "Import Failed");
                return;
            }

            string key = dto.ClassName.Trim().ToLowerInvariant();
            ClassEnhanceEntryViewModel? entry = _allEntries.FirstOrDefault(e => !e.IsCurrent && string.Equals(e.Key, key, StringComparison.OrdinalIgnoreCase));
            if (entry is null)
            {
                entry = new ClassEnhanceEntryViewModel(key, dto.ClassName.Trim(), ClassEnhanceProfile.DefaultFallback);
                _allEntries.Add(entry);
                ApplyFilter();
            }

            ClassEnhanceProfile profile = new(
                dto.Base.Trim(),
                string.IsNullOrWhiteSpace(dto.WeaponForge) ? "Base" : dto.WeaponForge.Trim(),
                string.IsNullOrWhiteSpace(dto.WeaponAwe) ? "Base" : dto.WeaponAwe.Trim(),
                string.IsNullOrWhiteSpace(dto.Cape) ? "Base" : dto.Cape.Trim(),
                string.IsNullOrWhiteSpace(dto.Helm) ? "Base" : dto.Helm.Trim());

            ActivateEntry(entry, profile);
            SelectedEntry = entry;
            SyncSlotsFromEntry(entry);
            StatusMessage = $"Imported profile '{entry.DisplayName}'. Remember to click Save.";
        }
        catch (Exception ex)
        {
            _dialogService.ShowMessageBox($"Failed to import profile: {ex.Message}", "Import Failed");
        }
    }

    public StringBuilder Save(StringBuilder builder)
    {
        HashSet<string> savedKeys = new(StringComparer.OrdinalIgnoreCase);
        foreach (ClassEnhanceEntryViewModel active in _allEntries)
        {
            if (active.IsActiveProfile && savedKeys.Add(active.Key))
                builder.AppendLine($"{Prefix}{active.Key}{Suffix}: {active.Profile.Serialize()}");
        }

        return builder;
    }

    public void SetValues(Dictionary<string, string> values)
    {
        foreach (ClassEnhanceEntryViewModel entry in _allEntries)
        {
            entry.IsActiveProfile = false;
            entry.Profile = entry.Recommended;
        }

        ClassEnhanceEntryViewModel? firstLoaded = null;
        foreach (KeyValuePair<string, string> kvp in values)
        {
            if (!kvp.Key.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase)
                || !kvp.Key.EndsWith(Suffix, StringComparison.Ordinal))
            {
                continue;
            }

            string classKey = kvp.Key[Prefix.Length..^Suffix.Length].Trim().ToLowerInvariant();
            if (string.IsNullOrEmpty(classKey) || !ClassEnhanceProfile.TryParse(kvp.Value, out ClassEnhanceProfile? parsed) || parsed is null)
                continue;

            ClassEnhanceEntryViewModel? entry = _allEntries.FirstOrDefault(e => !e.IsCurrent && string.Equals(e.Key, classKey, StringComparison.OrdinalIgnoreCase))
                ?? _allEntries.FirstOrDefault(e => string.Equals(e.Key, classKey, StringComparison.OrdinalIgnoreCase));

            if (entry is null)
            {
                entry = new ClassEnhanceEntryViewModel(classKey, classKey, ClassEnhanceProfile.DefaultFallback);
                _allEntries.Add(entry);
                ApplyFilter();
            }

            ActivateEntry(entry, parsed);
            firstLoaded ??= entry;
        }

        if (firstLoaded is not null)
            SelectedEntry = firstLoaded;

        SyncSlotsFromEntry(SelectedEntry);
    }

    private sealed record ExportedClassEnhanceDto(
        string ClassName,
        string Base,
        string WeaponForge,
        string WeaponAwe,
        string Cape,
        string Helm);
}
