using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Skua.Core.Interfaces;
using Skua.Core.Models.Items;
using Skua.Plugin.Cosmetics.Models;
using Skua.Plugin.Cosmetics.Services;
using Skua.Shared.Avalonia.Services;

namespace Skua.Plugin.Cosmetics.Views;

public sealed record CosmeticPresetPalette(string Name, string Subtitle, string Tag, string Swatch1, string Swatch2, string Swatch3);

public partial class CosmeticsWindow : Window
{
    private static readonly CosmeticPresetPalette[] BuiltInPresets =
    [
        new("Void Fiend", "Deep obsidian purple", "#1A0826|#8A2BE2|#E0B0FF|#FF00FF", "#1A0826", "#8A2BE2", "#E0B0FF"),
        new("Legion Soul", "Underworld cyan glow", "#0D1117|#00E5FF|#1DE9B6|#00FFFF", "#0D1117", "#00E5FF", "#1DE9B6"),
        new("Shadow Assassin", "Pure stealth black & crimson", "#0D0D0D|#262626|#404040|#FF1744", "#0D0D0D", "#262626", "#FF1744"),
        new("Celestial Light", "Pure white & heavenly gold", "#F5F5F5|#FFD700|#FFB300|#40C4FF", "#F5F5F5", "#FFD700", "#FFB300"),
        new("Doom Crimson", "Blood vampire scarlet", "#1F0000|#800000|#FF1A1A|#FF3333", "#1F0000", "#800000", "#FF1A1A"),
        new("Cyber Synth", "Neon magenta & cyan", "#180033|#FF007F|#00F0FF|#FFFF00", "#180033", "#FF007F", "#00F0FF"),
        new("Royal Gold", "Gilded imperial regalia", "#1C1C1C|#D4AF37|#F3E5AB|#FFD700", "#1C1C1C", "#D4AF37", "#F3E5AB"),
        new("Pure Frost", "Glacial crystalline ice", "#E0F7FA|#80DEEA|#00BCD4|#00E5FF", "#E0F7FA", "#80DEEA", "#00BCD4"),
    ];

    private readonly IScriptInterface _bot;
    private readonly CosmeticsService _service;
    private FlashItemPreviewClient? _previewClient;

    private List<CosmeticItem> _filteredItems = new();
    private CosmeticItem? _selectedItem;
    private CosmeticSet? _inspectedSet;

    private int _currentPage = 1;
    private int _pageSize = 50;
    private int _totalPages = 1;
    private string _activeCategory = "All";
    private string _activeWeaponSubcategory = "All Weapons";
    private CancellationTokenSource? _searchDebounceCts;
    private CancellationTokenSource? _previewCts;
    private CancellationTokenSource? _setPreviewCts;
    private bool _onlyOwnedFilter;
    private bool _isClosing;

    public CosmeticsWindow()
    {
        InitializeComponent();
        PresetPalettesList.ItemsSource = BuiltInPresets;
        _bot = null!;
        _service = null!;
    }

    public CosmeticsWindow(IScriptInterface bot, CosmeticsService service)
    {
        _bot = bot;
        _service = service;
        _previewClient = new FlashItemPreviewClient(bot);

        InitializeComponent();
        Closed += (_, _) =>
        {
            _previewCts?.Cancel();
            _previewCts?.Dispose();
            _setPreviewCts?.Cancel();
            _setPreviewCts?.Dispose();
            _previewClient?.Dispose();
        };
        PresetPalettesList.ItemsSource = BuiltInPresets;
        Skua.Shared.Avalonia.Services.WindowPlacementHelper.CenterOnActiveScreen(this);

        _service.CatalogUpdated += OnServiceCatalogUpdated;
        _service.FavoritesUpdated += OnServiceFavoritesUpdated;
        _service.SetsUpdated += OnServiceSetsUpdated;

        Loaded += CosmeticsWindow_Loaded;
        Closing += CosmeticsWindow_Closing;
    }

    private async void CosmeticsWindow_Loaded(object? sender, RoutedEventArgs e)
    {
        Loaded -= CosmeticsWindow_Loaded;
        if (_service == null)
            return;

        try
        {
            await Task.Run(() => _service.CaptureOriginalStateIfEmpty());
            _service.EnsureAccountSetsLoaded(raiseEvent: false);
            RefreshSetsList();
            RefreshCcTabFromAvatar();

            if (_service.IsCatalogLoaded)
            {
                _service.RefreshOwnedStatus(_service.AllItems);
                CatalogStatusText.Text = $"{_service.AllItems.Count:N0} items (Local Machine)";
                FilterCatalog();
                _ = RefreshOwnedAndBankAsync();
                return;
            }

            CatalogStatusText.Text = "Streaming local catalog...";
            IProgress<string> progress = new Progress<string>(message =>
                Dispatcher.UIThread.Post(() => CatalogStatusText.Text = message));

            await _service.EnsureCatalogLoadedAsync(progress);

            if (!IsVisible)
                return;

            _service.RefreshOwnedStatus(_service.AllItems);
            CatalogStatusText.Text = $"{_service.AllItems.Count:N0} items (Local Machine)";
            FilterCatalog();
            _ = RefreshOwnedAndBankAsync();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.WriteLine($"Cosmetics window initialization failed: {ex}");
            _bot?.Log($"[Cosmetics] Window initialization failed: {ex}");

            if (IsVisible)
                CatalogStatusText.Text = $"Initialization failed: {ex.Message}";
        }
    }
    private void CosmeticsWindow_Closing(object? sender, WindowClosingEventArgs e)
    {
        _isClosing = true;
        StopSetAnimation();
        _setPreviewCts?.Cancel();
        _previewCts?.Cancel();
        CancellationTokenSource? searchCts = Interlocked.Exchange(ref _searchDebounceCts, null);
        try { searchCts?.Cancel(); } catch { }

        CancellationTokenSource? equipCts = Interlocked.Exchange(ref _equipSetCts, null);
        try { equipCts?.Cancel(); } catch { }

        if (_service != null)
        {
            _service.CatalogUpdated -= OnServiceCatalogUpdated;
            _service.FavoritesUpdated -= OnServiceFavoritesUpdated;
            _service.SetsUpdated -= OnServiceSetsUpdated;
        }
    }

    #region Global Quick Action Bar

    private async void BtnCopyTarget_Click(object? sender, RoutedEventArgs e)
    {
        BtnCopyTarget.IsEnabled = false;
        QuickActionBarStatus.Text = "Reading target avatar...";

        try
        {
            var (success, message) = await Task.Run(() => _service.CopyTargetLookAsync());
            QuickActionBarStatus.Text = message;
            if (success)
                RefreshCcTabFromAvatar();
        }
        catch (Exception ex)
        {
            QuickActionBarStatus.Text = $"Copy failed: {ex.Message}";
        }
        finally
        {
            BtnCopyTarget.IsEnabled = true;
        }
    }

    private void RoomPlayersCombo_DropDownOpened(object? sender, EventArgs e)
    {
        var players = _service.GetRoomPlayerNames();
        RoomPlayersCombo.ItemsSource = players;
        if (players.Count > 0 && RoomPlayersCombo.SelectedItem == null)
            RoomPlayersCombo.SelectedIndex = 0;
    }

    private async void BtnCopyRoomPlayer_Click(object? sender, RoutedEventArgs e)
    {
        string? name = RoomPlayersCombo.SelectedItem?.ToString();
        if (string.IsNullOrWhiteSpace(name))
        {
            QuickActionBarStatus.Text = "Please select a room player first.";
            return;
        }

        Button? copyBtn = sender as Button;
        if (copyBtn != null)
            copyBtn.IsEnabled = false;
        QuickActionBarStatus.Text = $"Copying look from {name}...";
        try
        {
            var (success, message) = await Task.Run(() => _service.CopyPlayerLookByNameAsync(name));
            QuickActionBarStatus.Text = message;
            if (success)
                RefreshCcTabFromAvatar();
        }
        catch (Exception ex)
        {
            QuickActionBarStatus.Text = $"Copy failed: {ex.Message}";
        }
        finally
        {
            if (copyBtn != null)
                copyBtn.IsEnabled = true;
        }
    }

    private async void BtnResetRealGear_Click(object? sender, RoutedEventArgs e)
    {
        QuickActionBarStatus.Text = "Reverting to real inventory gear & colors...";
        try
        {
            await Task.Run(() => _service.RevertToRealGearAsync());
            RefreshCcTabFromAvatar();
            QuickActionBarStatus.Text = "Reverted to actual equipped gear & colors!";
        }
        catch (Exception ex)
        {
            QuickActionBarStatus.Text = $"Reset failed: {ex.Message}";
        }
    }

    private void RefreshCcTabFromAvatar()
    {
        var (b, t, a, eye, skin, hair) = _service.GetCurrentColors();
        if (b != 0 || t != 0 || a != 0 || eye != 0 || skin != 0 || hair != 0)
        {
            CcBaseHex.Text = $"#{b:X6}";
            CcTrimHex.Text = $"#{t:X6}";
            CcAccHex.Text = $"#{a:X6}";
            CcEyeHex.Text = $"#{eye:X6}";
            CcSkinHex.Text = $"#{skin:X6}";
            CcHairHex.Text = $"#{hair:X6}";
        }
    }


    #endregion

    #region Catalog & Zero-Allocation Filtering & Sorting

    private void OnServiceCatalogUpdated()
    {
        Dispatcher.UIThread.Post(() =>
        {
            _service.RefreshOwnedStatus(_service.AllItems);
            CatalogStatusText.Text = $"{_service.AllItems.Count:N0} items (Local Machine)";
            FilterCatalog();
        });
    }

    private void OnServiceFavoritesUpdated()
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (_activeCategory == "Favorites")
                FilterCatalog();
            else if (_selectedItem != null)
                UpdateDetailView(_selectedItem);
        });
    }

    private void FilterCatalog()
    {
        if (_service == null || !_service.IsCatalogLoaded || ItemsListBox == null) return;

        string query = SearchBox?.Text?.Trim() ?? "";
        bool hasQuery = !string.IsNullOrEmpty(query);
        bool isNumber = int.TryParse(query, out int searchId);

        // Instant pre-indexed category retrieval (0ms)
        IEnumerable<CosmeticItem> source = _activeCategory switch
        {
            "Favorites" => _service.FavoriteItems,
            "Armor" => _service.ArmorItems,
            "Weapon" => FilterWeapons(),
            "Helm" => _service.HelmItems,
            "Cape" => _service.CapeItems,
            "Pet" => _service.PetItems,
            "Rune" => _service.RuneItems,
            _ => _service.AllItems
        };

        if (_onlyOwnedFilter)
            source = source.Where(x => x.IsOwned);

        // Zero-allocation search filtering
        if (hasQuery)
        {
            if (isNumber)
            {
                source = source.Where(x => x.ID == searchId || x.ID.ToString().Contains(query, StringComparison.Ordinal));
            }
            else
            {
                source = source.Where(x => x.Name.Contains(query, StringComparison.OrdinalIgnoreCase));
            }
        }

        string sortTag = (SortCombo?.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "Newest";

        // Performance Optimization: If "Newest" is selected and no search query was entered,
        // the pre-indexed collections are already in exact ID-descending order!
        if (sortTag == "Newest" && !hasQuery && !_onlyOwnedFilter && _activeCategory != "Favorites")
        {
            _filteredItems = source as List<CosmeticItem> ?? source.ToList();
        }
        else
        {
            _filteredItems = sortTag switch
            {
                "Oldest" => source.OrderBy(x => x.ID).ToList(),
                "NameAsc" => source.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ToList(),
                "NameDesc" => source.OrderByDescending(x => x.Name, StringComparer.OrdinalIgnoreCase).ToList(),
                _ => source.OrderByDescending(x => x.ID).ToList() // "Newest"
            };
        }

        _currentPage = 1;
        UpdatePagination();
    }

    private IEnumerable<CosmeticItem> FilterWeapons()
    {
        var weapons = _service.WeaponItems;
        if (_activeWeaponSubcategory == "All Weapons")
            return weapons;

        if (Enum.TryParse<ItemCategory>(_activeWeaponSubcategory, true, out var targetCat))
        {
            return weapons.Where(x => x.Category == targetCat);
        }

        return weapons;
    }

    private void UpdatePagination()
    {
        if (ItemsListBox == null || PaginationInfoText == null)
            return;

        int totalItems = _filteredItems.Count;
        _totalPages = Math.Max(1, (int)Math.Ceiling((double)totalItems / _pageSize));
        if (_currentPage > _totalPages)
            _currentPage = _totalPages;

        var pageItems = _filteredItems
            .Skip((_currentPage - 1) * _pageSize)
            .Take(_pageSize)
            .ToList();

        ItemsListBox.ItemsSource = pageItems;
        PaginationInfoText.Text = $"Page {_currentPage} of {_totalPages} ({totalItems:N0} items)";
    }

    private void CategoryChip_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string tag) return;

        ChipAll.Classes.Set("active", tag == "All");
        ChipArmor.Classes.Set("active", tag == "Armor");
        ChipWeapon.Classes.Set("active", tag == "Weapon");
        ChipHelm.Classes.Set("active", tag == "Helm");
        ChipCape.Classes.Set("active", tag == "Cape");
        ChipPet.Classes.Set("active", tag == "Pet");
        ChipRune.Classes.Set("active", tag == "Rune");
        ChipFav.Classes.Set("active", tag == "Favorites");

        _activeCategory = tag;
        WeaponSubcategoryCombo.IsVisible = tag == "Weapon";
        FilterCatalog();
    }

    private void WeaponSubcategoryCombo_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (sender is not ComboBox combo || combo.SelectedItem is not ComboBoxItem item)
            return;

        _activeWeaponSubcategory = item.Content?.ToString() ?? "All Weapons";

        // Avalonia can raise this event while InitializeComponent is still populating controls.
        // The Loaded handler performs the initial catalog filter once the window is ready.
        if (IsVisible)
            FilterCatalog();
    }

    private void SortCombo_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        FilterCatalog();
    }

    private void SearchBox_TextChanged(object? sender, TextChangedEventArgs e)
    {
        CancellationTokenSource nextCts = new();
        CancellationTokenSource? previous = Interlocked.Exchange(ref _searchDebounceCts, nextCts);
        try { previous?.Cancel(); } catch { }
        CancellationToken token = nextCts.Token;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(180, token).ConfigureAwait(false);
                if (!token.IsCancellationRequested && !_isClosing)
                {
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (!_isClosing)
                            FilterCatalog();
                    });
                }
            }
            catch (OperationCanceledException) { }
            finally
            {
                Interlocked.CompareExchange(ref _searchDebounceCts, null, nextCts);
                nextCts.Dispose();
            }
        });
    }

    private void SearchBox_KeyUp(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            try { _searchDebounceCts?.Cancel(); } catch (ObjectDisposedException) { }
            FilterCatalog();
        }
    }

    private void ClearSearch_Click(object? sender, RoutedEventArgs e)
    {
        SearchBox.Text = string.Empty;
        FilterCatalog();
    }

    private async void CheckCatalogUpdates_Click(object? sender, RoutedEventArgs e)
    {
        BtnSyncUpdates.IsEnabled = false;
        CatalogStatusText.Text = "Checking for updates...";

        var progress = new Progress<string>(msg =>
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (!_isClosing)
                    CatalogStatusText.Text = msg;
            });
        });

        try
        {
            var (success, message, newCount) = await _service.CheckAndUpdateCatalogAsync(progress);
            if (_isClosing)
                return;

            CatalogStatusText.Text = message;
            if (newCount > 0)
                FilterCatalog();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            if (!_isClosing)
                CatalogStatusText.Text = $"Update check failed: {ex.Message}";
            _bot?.Log($"[Cosmetics] Update check error: {ex.Message}");
        }
        finally
        {
            if (!_isClosing)
                BtnSyncUpdates.IsEnabled = true;
        }
    }

    private void PageFirst_Click(object? sender, RoutedEventArgs e)
    {
        if (_currentPage > 1)
        {
            _currentPage = 1;
            UpdatePagination();
        }
    }

    private void PagePrev_Click(object? sender, RoutedEventArgs e)
    {
        if (_currentPage > 1)
        {
            _currentPage--;
            UpdatePagination();
        }
    }

    private void PageNext_Click(object? sender, RoutedEventArgs e)
    {
        if (_currentPage < _totalPages)
        {
            _currentPage++;
            UpdatePagination();
        }
    }

    private void PageLast_Click(object? sender, RoutedEventArgs e)
    {
        if (_currentPage < _totalPages)
        {
            _currentPage = _totalPages;
            UpdatePagination();
        }
    }

    private void PageSizeCombo_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (PageSizeCombo?.SelectedItem is ComboBoxItem item && int.TryParse(item.Content?.ToString(), out int size))
        {
            _pageSize = size;
            _currentPage = 1;
            UpdatePagination();
        }
    }

    #endregion

    #region Item Selection & Equipping

    private void ItemsListBox_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (ItemsListBox.SelectedItem is CosmeticItem item)
        {
            _selectedItem = item;
            UpdateDetailView(item);
        }
    }

    private async void ItemsListBox_DoubleTapped(object? sender, TappedEventArgs e)
    {
        if (ItemsListBox.SelectedItem is CosmeticItem item)
        {
            await EquipItemAsync(item);
        }
    }

    private void UpdateDetailView(CosmeticItem item)
    {
        DetailItemName.Text = item.Name;
        DetailCategoryBadge.IsVisible = true;
        DetailCategoryText.Text = item.DisplayCategory;
        DetailItemID.Text = item.IsInBank
            ? $"ID: {item.ID} (Owned in Bank)"
            : item.IsOwned
                ? $"ID: {item.ID} (Owned in Inventory)"
                : $"ID: {item.ID}";
        DetailItemPath.Text = $"File: {item.Path}";
        DetailItemLink.Text = $"Link: {item.Link}";
        BtnEquipReal.IsEnabled = item.IsOwned;

        if (item.IsFavorite)
        {
            FavBtnText.Text = "Remove Favorite";
        }
        else
        {
            FavBtnText.Text = "Add to Favorites";
        }

        _ = LoadItemPreviewAsync(item);
    }

    private async Task LoadItemPreviewAsync(CosmeticItem item)
    {
        if (_previewClient is null)
            return;

        _previewCts?.Cancel();
        _previewCts?.Dispose();
        CancellationTokenSource cts = new();
        _previewCts = cts;

        PreviewControl.Source = null;

        try
        {
            Bitmap? bmp = await _previewClient.GetPreviewAsync(item.Path, item.Link, item.ItemGroup, item.CategoryString, cts.Token);
            if (cts.IsCancellationRequested || _isClosing)
                return;

            PreviewControl.Source = bmp;
        }
        catch
        {
            if (!cts.IsCancellationRequested && !_isClosing)
                PreviewControl.Source = null;
        }
    }

    private void OnlyOwnedCheckBox_Changed(object? sender, RoutedEventArgs e)
    {
        _onlyOwnedFilter = OnlyOwnedCheckBox?.IsChecked == true;
        if (_onlyOwnedFilter && _service != null && _service.IsCatalogLoaded)
        {
            _service.RefreshOwnedStatus(_service.AllItems);
            _ = RefreshOwnedAndBankAsync();
        }
        FilterCatalog();
    }

    private async Task RefreshOwnedAndBankAsync()
    {
        if (_service == null || !_service.IsCatalogLoaded || _isClosing)
            return;

        bool loaded = await Task.Run(() => _service.EnsureBankLoaded());
        if (_isClosing || !IsVisible)
            return;

        if (loaded)
        {
            _service.RefreshOwnedStatus(_service.AllItems);
            FilterCatalog();
            if (_selectedItem != null)
                UpdateDetailView(_selectedItem);
        }
    }

    private async Task EquipItemAsync(CosmeticItem item, bool equipReal = false)
    {
        await Task.Run(() => _service.Equip(item, allowServerShow: !equipReal, equipReal: equipReal));
        if (_isClosing || !IsVisible)
            return;

        _service.RefreshOwnedStatus(_service.AllItems);
        if (_selectedItem != null)
            UpdateDetailView(_selectedItem);
        UpdatePagination();
    }

    private void ShowOwnedCheckBox_Changed(object? sender, RoutedEventArgs e)
    {
        if (_service != null)
            _service.AutoShowOwned = ShowOwnedCheckBox.IsChecked == true;
    }

    private async void BtnEquip_Click(object? sender, RoutedEventArgs e)
    {
        if (_selectedItem != null)
        {
            await EquipItemAsync(_selectedItem, equipReal: false);
        }
    }

    private async void BtnEquipReal_Click(object? sender, RoutedEventArgs e)
    {
        if (_selectedItem != null)
        {
            await EquipItemAsync(_selectedItem, equipReal: true);
        }
    }

    private void BtnFavorite_Click(object? sender, RoutedEventArgs e)
    {
        if (_selectedItem != null)
        {
            _service.ToggleFavorite(_selectedItem);
            UpdateDetailView(_selectedItem);
        }
    }

    private void BtnWiki_Click(object? sender, RoutedEventArgs e)
    {
        if (_selectedItem != null)
        {
            string url = $"http://aqwwiki.wikidot.com/{Uri.EscapeDataString(_selectedItem.Name)}";
            try
            {
                Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
            }
            catch (Exception ex)
            {
                _bot.Log($"[Cosmetics] Failed to open browser: {ex.Message}");
            }
        }
    }

    private void GenderMale_Click(object? sender, RoutedEventArgs e) => _service.SwapGender('M');
    private void GenderFemale_Click(object? sender, RoutedEventArgs e) => _service.SwapGender('F');
    private void GenderSwap_Click(object? sender, RoutedEventArgs e) => _service.SwapGender();

    #endregion

    #region Outfits / Saved Sets & Inspector

    private void OnServiceSetsUpdated()
    {
        Dispatcher.UIThread.Post(RefreshSetsList);
    }

    private void RefreshSetsList()
    {
        if (SetsListBox.ItemsSource != _service.SavedSets)
            SetsListBox.ItemsSource = _service.SavedSets;

        SetsCountText.Text = $"{_service.SavedSets.Count} Outfits Saved";
    }

    private void SetsListBox_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (SetsListBox.SelectedItem is CosmeticSet set)
        {
            _inspectedSet = set;
            UpdateInspectorView(set);
        }
    }

    private void UpdateInspectorView(CosmeticSet set)
    {
        _service.RefreshOwnedStatus(CosmeticsMappingHelpers.EnumerateNonNullSlots(set));

        InspectorSetName.Text = set.Name;
        InspectorSetDate.Text = $"Saved: {set.CreatedAt:yyyy-MM-dd HH:mm}";

        InspectArmorName.Text = set.Armor?.Name ?? "None";
        BtnInspectEquipArmor.IsEnabled = set.Armor != null;
        BtnInspectRealEquipArmor.IsEnabled = set.Armor?.IsOwned == true;

        InspectHelmName.Text = set.Helm?.Name ?? "None";
        BtnInspectEquipHelm.IsEnabled = set.Helm != null;
        BtnInspectRealEquipHelm.IsEnabled = set.Helm?.IsOwned == true;

        InspectCapeName.Text = set.Cape?.Name ?? "None";
        BtnInspectEquipCape.IsEnabled = set.Cape != null;
        BtnInspectRealEquipCape.IsEnabled = set.Cape?.IsOwned == true;

        InspectWeaponName.Text = set.Weapon?.Name ?? "None";
        BtnInspectEquipWeapon.IsEnabled = set.Weapon != null;
        BtnInspectRealEquipWeapon.IsEnabled = set.Weapon?.IsOwned == true;

        InspectPetName.Text = set.Pet?.Name ?? "None";
        BtnInspectEquipPet.IsEnabled = set.Pet != null;
        BtnInspectRealEquipPet.IsEnabled = set.Pet?.IsOwned == true;

        InspectRuneName.Text = set.Misc?.Name ?? "None";
        BtnInspectEquipRune.IsEnabled = set.Misc != null;
        BtnInspectRealEquipRune.IsEnabled = set.Misc?.IsOwned == true;

        BtnInspectShowAll.IsEnabled = true;
        BtnInspectEquipAll.IsEnabled = true;
        BtnInspectDelete.IsEnabled = true;
        BtnAnimateSetPreview.IsEnabled = true;
        BtnRefreshSetPreview.IsEnabled = true;
        BtnRenameSet.IsEnabled = true;
        RenameSetPanel.IsVisible = false;
        InspectorSetNamePanel.IsVisible = true;

        _ = LoadSetPreviewAsync(set);
    }

    private void BtnRenameSet_Click(object? sender, RoutedEventArgs e)
    {
        if (_inspectedSet == null)
            return;

        RenameSetTextBox.Text = _inspectedSet.Name;
        InspectorSetNamePanel.IsVisible = false;
        RenameSetPanel.IsVisible = true;
        RenameSetTextBox.Focus();
        RenameSetTextBox.SelectAll();
    }

    private void BtnConfirmRenameSet_Click(object? sender, RoutedEventArgs e) => CommitSetRename();

    private void BtnCancelRenameSet_Click(object? sender, RoutedEventArgs e)
    {
        RenameSetPanel.IsVisible = false;
        InspectorSetNamePanel.IsVisible = true;
    }

    private void RenameSetTextBox_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            CommitSetRename();
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            RenameSetPanel.IsVisible = false;
            InspectorSetNamePanel.IsVisible = true;
        }
    }

    private void CommitSetRename()
    {
        if (_inspectedSet != null)
        {
            string? nextName = RenameSetTextBox.Text;
            if (!string.IsNullOrWhiteSpace(nextName))
            {
                _service.RenameSavedSet(_inspectedSet, nextName);
                InspectorSetName.Text = _inspectedSet.Name;
            }
        }
        RenameSetPanel.IsVisible = false;
        InspectorSetNamePanel.IsVisible = true;
    }

    private DispatcherTimer? _setAnimTimer;
    private IReadOnlyList<Bitmap>? _setAnimFrames;
    private int _setAnimIndex;

    private void StopSetAnimation()
    {
        if (_setAnimTimer != null)
        {
            _setAnimTimer.Stop();
            _setAnimTimer.Tick -= OnSetAnimTick;
            _setAnimTimer = null;
        }
        _setAnimFrames = null;
        _setAnimIndex = 0;
    }

    private void OnSetAnimTick(object? sender, EventArgs e)
    {
        if (_isClosing || _setAnimFrames == null || _setAnimFrames.Count == 0)
        {
            StopSetAnimation();
            return;
        }

        _setAnimIndex = (_setAnimIndex + 1) % _setAnimFrames.Count;
        SetPreviewControl.SetFrameWithoutReset(_setAnimFrames[_setAnimIndex]);
    }

    private void BtnAnimateSetPreview_Changed(object? sender, RoutedEventArgs e)
    {
        if (_inspectedSet != null)
            _ = LoadSetPreviewAsync(_inspectedSet);
    }

    private void BtnRefreshSetPreview_Click(object? sender, RoutedEventArgs e)
    {
        if (_inspectedSet == null)
            return;

        _service.DeleteCachedSetPreviews(_inspectedSet.Id);
        _ = LoadSetPreviewAsync(_inspectedSet);
    }

    private async Task LoadSetPreviewAsync(CosmeticSet set)
    {
        if (_previewClient is null)
            return;

        StopSetAnimation();
        _setPreviewCts?.Cancel();
        _setPreviewCts?.Dispose();
        CancellationTokenSource cts = new();
        _setPreviewCts = cts;

        SetPreviewControl.Source = null;

        string key = $"SET|{set.Gender}|{set.Armor?.Path}|{set.Armor?.Link}|{set.Helm?.Path}|{set.Helm?.Link}|{set.Cape?.Path}|{set.Cape?.Link}|{set.Weapon?.Path}|{set.Weapon?.Link}|{set.Weapon?.CategoryString}|{set.Misc?.Path}|{set.Misc?.Link}";
        var spec = new
        {
            gender = set.Gender?.ToString() ?? string.Empty,
            armorFile = set.Armor?.Path ?? string.Empty,
            armorLink = set.Armor?.Link ?? string.Empty,
            helmFile = set.Helm?.Path ?? string.Empty,
            helmLink = set.Helm?.Link ?? string.Empty,
            capeFile = set.Cape?.Path ?? string.Empty,
            capeLink = set.Cape?.Link ?? string.Empty,
            weaponFile = set.Weapon?.Path ?? string.Empty,
            weaponLink = set.Weapon?.Link ?? string.Empty,
            weaponType = set.Weapon?.CategoryString ?? string.Empty,
            runeFile = set.Misc?.Path ?? string.Empty,
            runeLink = set.Misc?.Link ?? string.Empty
        };

        bool animate = BtnAnimateSetPreview?.IsChecked == true;
        try
        {
            if (animate)
            {
                IReadOnlyList<Bitmap>? frames = await Task.Run(() => _service.TryLoadCachedSetAnimation(set.Id), cts.Token);
                if (frames == null || frames.Count == 0)
                {
                    frames = await _previewClient.GetSetAnimationFramesAsync(key, spec, cts.Token);
                    if (frames != null && frames.Count > 0)
                        _ = Task.Run(() => _service.SaveCachedSetAnimation(set.Id, frames));
                }

                if (cts.IsCancellationRequested || _isClosing)
                    return;

                if (frames != null && frames.Count > 0)
                {
                    _setAnimFrames = frames;
                    _setAnimIndex = 0;
                    SetPreviewControl.Source = frames[0];
                    if (frames.Count > 1)
                    {
                        _setAnimTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(83), DispatcherPriority.Background, OnSetAnimTick);
                        _setAnimTimer.Start();
                    }
                    return;
                }
            }

            Bitmap? bmp = await Task.Run(() => _service.TryLoadCachedSetPreview(set.Id), cts.Token);
            if (bmp == null)
            {
                bmp = await _previewClient.GetSetPreviewAsync(key, spec, cts.Token);
                if (bmp != null)
                    _ = Task.Run(() => _service.SaveCachedSetPreview(set.Id, bmp));
            }

            if (!cts.IsCancellationRequested && !_isClosing)
                SetPreviewControl.Source = bmp;
        }
        catch
        {
            if (!cts.IsCancellationRequested && !_isClosing)
                SetPreviewControl.Source = null;
        }
    }

    private async void BtnInspectEquipSlot_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string slotTag || _inspectedSet == null) return;

        CosmeticItem? itemToEquip = slotTag switch
        {
            "Armor" => _inspectedSet.Armor,
            "Helm" => _inspectedSet.Helm,
            "Cape" => _inspectedSet.Cape,
            "Weapon" => _inspectedSet.Weapon,
            "Pet" => _inspectedSet.Pet,
            "Rune" => _inspectedSet.Misc,
            _ => null
        };

        if (itemToEquip != null)
        {
            await EquipItemAsync(itemToEquip);
        }
    }

    private void CaptureLook_Click(object? sender, RoutedEventArgs e)
    {
        string defaultName = $"Outfit #{_service.SavedSets.Count + 1}";
        var set = _service.CaptureCurrentLook(defaultName);
        _service.AddSavedSet(set);
        SetsListBox.SelectedItem = set;
    }

    private CancellationTokenSource? _equipSetCts;
    private Task _equipSetTask = Task.CompletedTask;

    private async Task EquipSetWithGuardAsync(CosmeticSet set, bool equipReal = false)
    {
        CancellationTokenSource nextCts = new();
        CancellationTokenSource? prev = Interlocked.Exchange(ref _equipSetCts, nextCts);
        try { prev?.Cancel(); } catch (ObjectDisposedException) { }

        Task priorTask = _equipSetTask;
        Task runTask = RunEquipAfterPriorAsync(priorTask, set, nextCts, equipReal);
        _equipSetTask = runTask;
        await runTask;
    }

    private async Task RunEquipAfterPriorAsync(Task priorTask, CosmeticSet set, CancellationTokenSource nextCts, bool equipReal)
    {
        try
        {
            try { await priorTask.ConfigureAwait(false); } catch { }
            if (nextCts.IsCancellationRequested)
                return;

            await Task.Run(() => _service.EquipSetAsync(set, nextCts.Token, equipReal), nextCts.Token);
            Dispatcher.UIThread.Post(() =>
            {
                if (_isClosing || !IsVisible)
                    return;
                _service.RefreshOwnedStatus(_service.AllItems);
                if (_selectedItem != null)
                    UpdateDetailView(_selectedItem);
                UpdatePagination();
            });
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _bot?.Log($"[Cosmetics] Equip set error: {ex.Message}");
        }
        finally
        {
            Interlocked.CompareExchange(ref _equipSetCts, null, nextCts);
            nextCts.Dispose();
        }
    }

    private async void ShowSelectedSet_Click(object? sender, RoutedEventArgs e)
    {
        if (_inspectedSet != null)
            await EquipSetWithGuardAsync(_inspectedSet, equipReal: false);
        else if (SetsListBox.SelectedItem is CosmeticSet set)
            await EquipSetWithGuardAsync(set, equipReal: false);
    }

    private async void EquipSelectedSet_Click(object? sender, RoutedEventArgs e)
    {
        if (_inspectedSet != null)
            await EquipSetWithGuardAsync(_inspectedSet, equipReal: true);
        else if (SetsListBox.SelectedItem is CosmeticSet set)
            await EquipSetWithGuardAsync(set, equipReal: true);
    }

    private void DeleteSelectedSet_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            var setToDelete = _inspectedSet ?? (SetsListBox.SelectedItem as CosmeticSet);
            if (setToDelete == null) return;

            _service.RemoveSavedSet(setToDelete);
            _inspectedSet = null;
            SetsListBox.SelectedItem = null;

            InspectorSetName.Text = "Select an Outfit";
            InspectorSetDate.Text = "-";
            InspectArmorName.Text = "None";
            InspectHelmName.Text = "None";
            InspectCapeName.Text = "None";
            InspectWeaponName.Text = "None";
            InspectPetName.Text = "None";
            InspectRuneName.Text = "None";
            BtnInspectEquipArmor.IsEnabled = false;
            BtnInspectRealEquipArmor.IsEnabled = false;
            BtnInspectEquipHelm.IsEnabled = false;
            BtnInspectRealEquipHelm.IsEnabled = false;
            BtnInspectEquipCape.IsEnabled = false;
            BtnInspectRealEquipCape.IsEnabled = false;
            BtnInspectEquipWeapon.IsEnabled = false;
            BtnInspectRealEquipWeapon.IsEnabled = false;
            BtnInspectEquipPet.IsEnabled = false;
            BtnInspectRealEquipPet.IsEnabled = false;
            BtnInspectEquipRune.IsEnabled = false;
            BtnInspectRealEquipRune.IsEnabled = false;
            BtnInspectShowAll.IsEnabled = false;
            BtnInspectEquipAll.IsEnabled = false;
            BtnInspectDelete.IsEnabled = false;
            _setPreviewCts?.Cancel();
            SetPreviewControl.Source = null;
        }
        catch (Exception ex)
        {
            _bot.Log($"[Cosmetics] Delete set error: {ex.Message}");
        }
    }

    private async void ApplySetItem_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is CosmeticSet set)
            await EquipSetWithGuardAsync(set, equipReal: false);
    }

    private async void EquipSetItem_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is CosmeticSet set)
            await EquipSetWithGuardAsync(set, equipReal: true);
    }

    private async void BtnInspectRealEquipSlot_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string slotTag || _inspectedSet == null) return;

        CosmeticItem? itemToEquip = slotTag switch
        {
            "Armor" => _inspectedSet.Armor,
            "Helm" => _inspectedSet.Helm,
            "Cape" => _inspectedSet.Cape,
            "Weapon" => _inspectedSet.Weapon,
            "Pet" => _inspectedSet.Pet,
            "Rune" => _inspectedSet.Misc,
            _ => null
        };

        if (itemToEquip != null)
            await EquipItemAsync(itemToEquip, equipReal: true);
    }

    private async void SetsListBox_DoubleTapped(object? sender, TappedEventArgs e)
    {
        if (SetsListBox.SelectedItem is CosmeticSet set)
            await EquipSetWithGuardAsync(set);
    }

    #endregion

    #region Color Custom (CC)

    private void CcHex_TextChanged(object? sender, TextChangedEventArgs e)
    {
        UpdateSwatchFromBox(CcBaseHex, CcBaseSwatch);
        UpdateSwatchFromBox(CcTrimHex, CcTrimSwatch);
        UpdateSwatchFromBox(CcAccHex, CcAccSwatch);
        UpdateSwatchFromBox(CcEyeHex, CcEyeSwatch);
        UpdateSwatchFromBox(CcSkinHex, CcSkinSwatch);
        UpdateSwatchFromBox(CcHairHex, CcHairSwatch);
    }

    private void UpdateSwatchFromBox(TextBox? box, Border? swatch)
    {
        if (box == null || swatch == null) return;
        string hex = box.Text?.Trim() ?? "";
        if (!hex.StartsWith('#')) hex = "#" + hex;

        if (Color.TryParse(hex, out var color))
        {
            swatch.Background = new SolidColorBrush(color);
        }
    }

    private void ApplyColors_Click(object? sender, RoutedEventArgs e)
    {
        int? b = ParseHexToInt(CcBaseHex.Text);
        int? t = ParseHexToInt(CcTrimHex.Text);
        int? a = ParseHexToInt(CcAccHex.Text);
        int? eye = ParseHexToInt(CcEyeHex.Text);
        int? skin = ParseHexToInt(CcSkinHex.Text);
        int? hair = ParseHexToInt(CcHairHex.Text);

        _service.SetColors(b, t, a, eye, skin, hair, reloadGear: true);
        CcStatusText.Text = "Applied palette colors to character!";
    }

    private void ReadCurrentColors_Click(object? sender, RoutedEventArgs e)
    {
        var (b, t, a, eye, skin, hair) = _service.GetCurrentColors();
        CcBaseHex.Text = $"#{b:X6}";
        CcTrimHex.Text = $"#{t:X6}";
        CcAccHex.Text = $"#{a:X6}";
        CcEyeHex.Text = $"#{eye:X6}";
        CcSkinHex.Text = $"#{skin:X6}";
        CcHairHex.Text = $"#{hair:X6}";
        CcStatusText.Text = "Read colors from avatar.";
    }

    private async void SaveColorsServer_Click(object? sender, RoutedEventArgs e)
    {
        int? b = ParseHexToInt(CcBaseHex.Text);
        int? t = ParseHexToInt(CcTrimHex.Text);
        int? a = ParseHexToInt(CcAccHex.Text);
        int? eye = ParseHexToInt(CcEyeHex.Text);
        int? skin = ParseHexToInt(CcSkinHex.Text);
        int? hair = ParseHexToInt(CcHairHex.Text);

        BtnSaveColorsServer.IsEnabled = false;
        CcStatusText.Text = "Hopping to private yulgar (~5s cooldown before return)...";

        try
        {
            var (success, message) = await Task.Run(() => _service.SaveColorsToServerAsync(b, t, a, eye, skin, hair));
            if (!_isClosing)
                CcStatusText.Text = message;
        }
        catch (Exception ex)
        {
            if (!_isClosing)
                CcStatusText.Text = $"Save failed: {ex.Message}";
        }
        finally
        {
            if (!_isClosing)
                BtnSaveColorsServer.IsEnabled = true;
        }
    }

    private void Preset_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string tag) return;
        var parts = tag.Split('|');
        if (parts.Length >= 4)
        {
            CcBaseHex.Text = parts[0];
            CcTrimHex.Text = parts[1];
            CcAccHex.Text = parts[2];
            CcEyeHex.Text = parts[3];

            int? b = ParseHexToInt(parts[0]);
            int? t = ParseHexToInt(parts[1]);
            int? a = ParseHexToInt(parts[2]);
            int? eye = ParseHexToInt(parts[3]);
            int? skin = ParseHexToInt(CcSkinHex.Text);
            int? hair = ParseHexToInt(CcHairHex.Text);

            _service.SetColors(b, t, a, eye, skin, hair, reloadGear: true);
            CcStatusText.Text = $"Preset applied!";
        }
    }

    private static int? ParseHexToInt(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex)) return null;
        string clean = hex.Trim().TrimStart('#');
        if (int.TryParse(clean, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int val))
            return val;
        return null;
    }

    #endregion

    #region Manual Injector

    private void ManualInject_Click(object? sender, RoutedEventArgs e)
    {
        string sFile = ManualFileText?.Text?.Trim() ?? "";
        string sLink = ManualLinkText?.Text?.Trim() ?? "";
        string sMeta = ManualMetaText?.Text?.Trim() ?? "";

        if (string.IsNullOrWhiteSpace(sFile) || string.IsNullOrWhiteSpace(sLink))
        {
            ManualStatusText.Text = "Error: File path and Linkage ID cannot be empty.";
            return;
        }

        string slotTag = (ManualSlotCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "co";

        string category = slotTag switch
        {
            "he" => "Helm",
            "ba" => "Cape",
            "pe" => "Pet",
            "mi" => "Misc",
            "Weapon" => "Sword",
            _ => "Armor"
        };

        var customItem = new CosmeticItem("Manual Injected Item", 0, sFile, category, slotTag, sLink, sMeta);
        _service.Equip(customItem);

        ManualStatusText.Text = $"Injected '{sLink}' into slot '{slotTag}'!";
    }

    #endregion
}
