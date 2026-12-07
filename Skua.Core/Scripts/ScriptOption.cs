using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Messaging;
using Skua.Core.Flash;
using Skua.Core.Interfaces;
using Skua.Core.Messaging;
using Skua.Core.Models;
using System.Collections.Immutable;
using System.Collections.Specialized;
using System.Linq.Expressions;
using System.Reflection;
using System.Text.Json;

namespace Skua.Core.Scripts;

public partial class ScriptOption : ObservableRecipient, IScriptOption, IOptionDictionary, IDisposable
{
    private ScriptOption(Lazy<IFlashUtil> flash)
    {
        _lazyFlash = flash;
    }

    public ScriptOption(
        Lazy<IFlashUtil> flash,
        ISettingsService settingsService)
    {
        _lazyFlash = flash;
        _settingsService = settingsService;
        _userLagKiller = _settingsService?.Get<bool>("UserLagKiller", false) ?? false;
        _lagKiller = _userLagKiller;
        _userSetFPS = _setFPS;
        _isInitializing = true;
        _stageQuality = ReadGlobalStageQuality();
        GetOptions();
        _acceptACDrops = ReadGlobalAcceptACDrops();
        _pickupACDropsAndSendToBank = settingsService?.Get<bool>("BonxieMux.PickupACDropsAndSendToBank") ?? false;
        _rejectNonACDrops = settingsService?.Get<bool>("BonxieMux.RejectNonACDrops") ?? false;
        OptionDictionary = GenerateDictionary().ToImmutableDictionary();
        PropertyChanged += (_, e) =>
        {
            if (!_isInitializing && e.PropertyName == nameof(SetFPS) && (IsHeadlessNow() || _isBackgroundThrottled))
                RequestRenderStateSync(flushGamePref: false);

            if (!_isInitializing && !_suppressUserLagKillerSave && e.PropertyName == nameof(DamageNumbers))
                HandleDamageNumbersChanged();

            if (!_isInitializing && !_isApplyingSharedOption && e.PropertyName is { } propName && GlobalSyncedOptions.Contains(propName))
            {
                PropertyInfo? prop = GetType().GetProperty(propName, BindingFlags.Public | BindingFlags.Instance);
                if (prop is not null)
                {
                    string valStr = Convert.ToString(prop.GetValue(this), System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
                    BroadcastSharedCommandToOtherClients("set", propName, valStr);
                }
            }
        };
        StrongReferenceMessenger.Default.Register<ScriptOption, ScriptStartedMessage, int>(this, (int)MessageChannels.ScriptStatus, ScriptStarted);
        StrongReferenceMessenger.Default.Register<ScriptOption, ScriptStoppedMessage, int>(this, (int)MessageChannels.ScriptStatus, ScriptStopped);
        StrongReferenceMessenger.Default.Register<ScriptOption, MapChangedMessage, int>(this, (int)MessageChannels.GameEvents, MapChanged);
        _isInitializing = false;
        EvaluateAntiLagState();
        _rescueSettings = WatchDog.Shared.SharedRescueSettings.Instance;
        _rescueSettings.Changed += NotifyRescueSettingsChanged;
    }

    private readonly record struct PreScriptOptionsSnapshot(
        bool InfiniteRange,
        bool DisableFX,
        bool DisableCollisions,
        bool Magnetise,
        bool HidePlayers);

    private PreScriptOptionsSnapshot? _preScriptOptions;

    private readonly object _antiLagSyncLock = new();
    private readonly SemaphoreSlim _antiLagOperationLock = new(1, 1);
    private bool _scriptAntiLagActive;
    private bool _isTabFocused = true;
    private bool _isGridTile;
    private bool _manualOrAutoAntiLagDesired;
    private bool _anyAntiLagApplied;
    [ThreadStatic]
    private static bool _suppressUserLagKillerSave;
    private long _antiLagEpoch;
    private volatile bool _disposed;

    private bool _antiLag;
    public bool AntiLag
    {
        get => _antiLag;
        set
        {
            if (_antiLag == value)
                return;

            _antiLag = value;
            OnPropertyChanged();
            EvaluateAntiLagState();
        }
    }

    public void ApplySharedAntiLag(bool value)
    {
        if (_autoAntiLag == value)
            return;

        using (BeginSharedOptionApply())
            AutoAntiLag = value;
    }

    [ObservableProperty]
    private bool _autoAntiLag = true;

    [ObservableProperty]
    private bool _autoAntiLagExcludeFocused = true;

    [ObservableProperty]
    private bool _autoAntiLagExcludeGridView = true;

    [ObservableProperty]
    private bool _autoMute = true;

    [ObservableProperty]
    private bool _autoMuteExcludeFocused = true;

    [ObservableProperty]
    private bool _autoMuteExcludeGridView = false;

    partial void OnAutoAntiLagChanged(bool value) => EvaluateAntiLagState();
    partial void OnAutoAntiLagExcludeFocusedChanged(bool value) => EvaluateAntiLagState();
    partial void OnAutoAntiLagExcludeGridViewChanged(bool value) => EvaluateAntiLagState();

    public void SetAutoAntiLagContext(bool isFocusedTab, bool isGridTile)
    {
        lock (_antiLagSyncLock)
        {
            if (_isTabFocused == isFocusedTab && _isGridTile == isGridTile)
                return;

            _isTabFocused = isFocusedTab;
            _isGridTile = isGridTile;
        }
        EvaluateAntiLagState();
    }

    private bool IsManualOrAutoAntiLagWanted()
    {
        bool wantAuto = false;
        if (_autoAntiLag)
        {
            bool excluded = (_autoAntiLagExcludeFocused && _isTabFocused)
                || (_autoAntiLagExcludeGridView && _isGridTile);
            wantAuto = !excluded;
        }

        _manualOrAutoAntiLagDesired = wantAuto || _antiLag;
        return _manualOrAutoAntiLagDesired;
    }

    private void EvaluateAntiLagState()
    {
        if (_isInitializing)
            return;

        bool wantManualOrAuto;
        bool wantEffective;
        long epoch;

        lock (_antiLagSyncLock)
        {
            wantManualOrAuto = IsManualOrAutoAntiLagWanted();
            wantEffective = wantManualOrAuto || (_scriptRunning && _scriptAntiLagActive);
            if (wantEffective == _anyAntiLagApplied)
                return;

            _anyAntiLagApplied = wantEffective;
            epoch = ++_antiLagEpoch;
        }

        if (wantEffective)
            _ = Task.Run(() => ApplyFullAntiLagBundleWithGuardAsync(epoch, reassertAfterStop: false));
        else
            _ = Task.Run(() => DisableAntiLagBundleStaggeredAsync(epoch));
    }

    private bool IsAntiLagApplyEpochValid(long expectedEpoch)
    {
        if (_disposed)
            return false;

        lock (_antiLagSyncLock)
            return _antiLagEpoch == expectedEpoch && _anyAntiLagApplied;
    }

    private async Task ApplyFullAntiLagBundleWithGuardAsync(long expectedEpoch, bool reassertAfterStop)
    {
        await _antiLagOperationLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!IsAntiLagApplyEpochValid(expectedEpoch))
                return;

            ApplyFullAntiLagBundle();
        }
        finally
        {
            _antiLagOperationLock.Release();
        }

        if (!reassertAfterStop)
            return;

        // CoreBots.StopBotAsync runs a background Task.Run on stop that calls world.toggleMonsters
        // without awaiting. Re-assert our Anti-Lag state after a short settle delay so CoreBots'
        // stop task never leaves monsters visible while manual Anti-Lag or Auto Anti-Lag is active.
        _ = Task.Run(async () =>
        {
            int[] delaysMs = [250, 600];
            foreach (int delay in delaysMs)
            {
                await Task.Delay(delay).ConfigureAwait(false);
                if (!IsAntiLagApplyEpochValid(expectedEpoch))
                    return;
                await ApplyFullAntiLagBundleWithGuardAsync(expectedEpoch, reassertAfterStop: false).ConfigureAwait(false);
            }
        });
    }

    private const string AntiLagBaselineSettingKey = "AntiLagLiteBaseline";
    private const string StreamerBaselineSettingKey = "StreamerLiteBaseline";
    private const string DamageNumbersBaselineSettingKey = "DamageNumbersLiteBaseline";

    private sealed record DamageNumbersLiteBaseline(
        bool DisDmgDisplay,
        bool DisDmgStrobe);

    private sealed record AntiLagLiteBaseline(
        bool FreezeMons,
        bool DisMonAnim,
        bool DisDmgStrobe,
        bool DisSelfMAnim,
        bool DisWepAnim,
        bool DisSkillAnim,
        bool DisAuraAnim,
        bool DisDmgDisplay,
        string CrowdMode);

    private sealed record StreamerLiteBaseline(
        bool HideNames,
        bool HidePlayers,
        bool DisGround,
        bool DisHealBubble,
        bool HideGuild,
        bool HideSelf,
        bool ShowNames,
        bool ShowShadows,
        bool GroundSelf);

    private AntiLagLiteBaseline? _antiLagBaseline;
    private StreamerLiteBaseline? _streamerBaseline;
    private DamageNumbersLiteBaseline? _damageNumbersBaseline;

    private void HandleDamageNumbersChanged()
    {
        try
        {
            var flash = _lazyFlash.Value;
            if (flash == null || !flash.IsWorldLoaded)
                return;

            if (DamageNumbers)
            {
                EnsureDamageNumbersBaselineCaptured(flash);
                flash.SetGameObject("litePreference.data.bDisDmgDisplay", true);
                flash.SetGameObject("litePreference.data.bDisDmgStrobe", true);
            }
            else
            {
                RestoreAndClearDamageNumbersBaseline(flash);
            }
        }
        catch { }
    }

    private void EnsureDamageNumbersBaselineCaptured(IFlashUtil flash)
    {
        if (_damageNumbersBaseline != null)
            return;

        if (TryLoadSetting(DamageNumbersBaselineSettingKey, out DamageNumbersLiteBaseline? stored) && stored != null)
        {
            _damageNumbersBaseline = stored;
            return;
        }

        try
        {
            // If AntiLag already captured the user's true baseline, inherit those values instead of reading forced true.
            if (TryLoadSetting(AntiLagBaselineSettingKey, out AntiLagLiteBaseline? antiLagStored) && antiLagStored != null)
            {
                _damageNumbersBaseline = new DamageNumbersLiteBaseline(antiLagStored.DisDmgDisplay, antiLagStored.DisDmgStrobe);
            }
            else
            {
                _damageNumbersBaseline = new DamageNumbersLiteBaseline(
                    DisDmgDisplay: flash.GetGameObject<bool>("litePreference.data.bDisDmgDisplay"),
                    DisDmgStrobe: flash.GetGameObject<bool>("litePreference.data.bDisDmgStrobe"));
            }

            SaveSetting(DamageNumbersBaselineSettingKey, _damageNumbersBaseline);
        }
        catch { }
    }

    private bool HasPendingDamageNumbersBaseline() =>
        _damageNumbersBaseline != null || HasSetting(DamageNumbersBaselineSettingKey);

    private void RestoreAndClearDamageNumbersBaseline(IFlashUtil flash)
    {
        DamageNumbersLiteBaseline? baseline = _damageNumbersBaseline;
        if (baseline == null)
            TryLoadSetting(DamageNumbersBaselineSettingKey, out baseline);

        if (baseline == null)
            return;

        try
        {
            flash.SetGameObject("litePreference.data.bDisDmgDisplay", baseline.DisDmgDisplay);
            flash.SetGameObject("litePreference.data.bDisDmgStrobe", baseline.DisDmgStrobe);
            FlushLitePreferences(flash);
        }
        catch { }

        _damageNumbersBaseline = null;
        ClearSetting(DamageNumbersBaselineSettingKey);
    }

    private void EnsureAntiLagBaselineCaptured(IFlashUtil flash)
    {
        if (_antiLagBaseline != null)
            return;

        if (TryLoadSetting(AntiLagBaselineSettingKey, out AntiLagLiteBaseline? stored) && stored != null)
        {
            _antiLagBaseline = stored;
            return;
        }

        try
        {
            string? rawCrowd = flash.GetGameObject<string>("litePreference.data.sCrowd");
            string crowd = string.Equals(rawCrowd, "on", StringComparison.OrdinalIgnoreCase) ? "on" : "off";

            _antiLagBaseline = new AntiLagLiteBaseline(
                FreezeMons: flash.GetGameObject<bool>("litePreference.data.bFreezeMons"),
                DisMonAnim: flash.GetGameObject<bool>("litePreference.data.bDisMonAnim"),
                DisDmgStrobe: flash.GetGameObject<bool>("litePreference.data.bDisDmgStrobe"),
                DisSelfMAnim: flash.GetGameObject<bool>("litePreference.data.bDisSelfMAnim"),
                DisWepAnim: flash.GetGameObject<bool>("litePreference.data.bDisWepAnim"),
                DisSkillAnim: flash.GetGameObject<bool>("litePreference.data.bDisSkillAnim"),
                DisAuraAnim: flash.GetGameObject<bool>("litePreference.data.bDisAuraAnim"),
                DisDmgDisplay: flash.GetGameObject<bool>("litePreference.data.bDisDmgDisplay"),
                CrowdMode: crowd);
            SaveSetting(AntiLagBaselineSettingKey, _antiLagBaseline);
        }
        catch { }
    }

    private AntiLagLiteBaseline PeekAntiLagBaseline()
    {
        if (_antiLagBaseline != null)
            return _antiLagBaseline;

        if (TryLoadSetting(AntiLagBaselineSettingKey, out AntiLagLiteBaseline? stored) && stored != null)
        {
            _antiLagBaseline = stored;
            return stored;
        }

        return new AntiLagLiteBaseline(false, false, false, false, false, false, false, false, "off");
    }

    private void ClearAntiLagBaseline()
    {
        _antiLagBaseline = null;
        ClearSetting(AntiLagBaselineSettingKey);
    }

    private bool HasPendingAntiLagBaseline() =>
        _antiLagBaseline != null || HasSetting(AntiLagBaselineSettingKey);

    private void EnsureStreamerBaselineCaptured(IFlashUtil flash)
    {
        if (_streamerBaseline != null)
            return;

        if (TryLoadSetting(StreamerBaselineSettingKey, out StreamerLiteBaseline? stored) && stored != null)
        {
            _streamerBaseline = stored;
            return;
        }

        try
        {
            _streamerBaseline = new StreamerLiteBaseline(
                HideNames: flash.GetGameObject<bool>("litePreference.data.bHideNames"),
                HidePlayers: flash.GetGameObject<bool>("litePreference.data.bHidePlayers"),
                DisGround: flash.GetGameObject<bool>("litePreference.data.bDisGround"),
                DisHealBubble: flash.GetGameObject<bool>("litePreference.data.bDisHealBubble"),
                HideGuild: flash.GetGameObject<bool>("litePreference.data.dOptions.hideGuild"),
                HideSelf: flash.GetGameObject<bool>("litePreference.data.dOptions.hideSelf"),
                ShowNames: flash.GetGameObject<bool>("litePreference.data.dOptions.showNames"),
                ShowShadows: flash.GetGameObject<bool>("litePreference.data.dOptions.showShadows"),
                GroundSelf: flash.GetGameObject<bool>("litePreference.data.dOptions.groundSelf"));
            SaveSetting(StreamerBaselineSettingKey, _streamerBaseline);
        }
        catch { }
    }

    private bool HasPendingStreamerBaseline() =>
        _streamerBaseline != null || HasSetting(StreamerBaselineSettingKey);

    private void RestoreAndClearStreamerBaseline(IFlashUtil flash)
    {
        StreamerLiteBaseline? baseline = _streamerBaseline;
        if (baseline == null)
            TryLoadSetting(StreamerBaselineSettingKey, out baseline);

        if (baseline == null)
            return;

        try
        {
            flash.SetGameObject("litePreference.data.bHideNames", baseline.HideNames);
            flash.SetGameObject("litePreference.data.bHidePlayers", baseline.HidePlayers);
            flash.SetGameObject("litePreference.data.bDisGround", baseline.DisGround);
            flash.SetGameObject("litePreference.data.bDisHealBubble", baseline.DisHealBubble);
            flash.SetGameObject("litePreference.data.dOptions.hideGuild", baseline.HideGuild);
            flash.SetGameObject("litePreference.data.dOptions.hideSelf", baseline.HideSelf);
            flash.SetGameObject("litePreference.data.dOptions.showNames", baseline.ShowNames);
            flash.SetGameObject("litePreference.data.dOptions.showShadows", baseline.ShowShadows);
            flash.SetGameObject("litePreference.data.dOptions.groundSelf", baseline.GroundSelf);
            FlushLitePreferences(flash);
        }
        catch { }

        _streamerBaseline = null;
        ClearSetting(StreamerBaselineSettingKey);
    }

    private static void FlushLitePreferences(IFlashUtil flash)
    {
        try
        {
            flash.CallGameFunction("litePreference.flush");
        }
        catch { }
    }

    private bool TryLoadSetting<T>(string key, out T? value)
    {
        value = default;
        if (_settingsService == null)
            return false;

        try
        {
            string? json = _settingsService.Get<string>(key);
            if (string.IsNullOrWhiteSpace(json))
                return false;

            value = JsonSerializer.Deserialize<T>(json);
            return value != null;
        }
        catch
        {
            return false;
        }
    }

    private void SaveSetting<T>(string key, T value)
    {
        if (_settingsService == null)
            return;

        try
        {
            _settingsService.Set(key, JsonSerializer.Serialize(value));
        }
        catch { }
    }

    private bool HasSetting(string key)
    {
        if (_settingsService == null)
            return false;

        try
        {
            return !string.IsNullOrWhiteSpace(_settingsService.Get<string>(key));
        }
        catch
        {
            return false;
        }
    }

    private void ClearSetting(string key)
    {
        if (_settingsService == null)
            return;

        try
        {
            _settingsService.Set(key, string.Empty);
        }
        catch { }
    }

    private void ApplyFullAntiLagBundle()
    {
        try
        {
            var flash = _lazyFlash.Value;
            if (flash == null || !flash.IsWorldLoaded)
                return;

            EnsureAntiLagBaselineCaptured(flash);

            _suppressUserLagKillerSave = true;
            try
            {
                LagKiller = true;
                DisableFX = true;
                HidePlayers = true;
                DamageNumbers = false;
            }
            finally
            {
                _suppressUserLagKillerSave = false;
            }

            flash.SetGameObject("litePreference.data.bFreezeMons", true);
            flash.SetGameObject("litePreference.data.bDisMonAnim", true);
            flash.SetGameObject("litePreference.data.bDisDmgStrobe", true);
            flash.SetGameObject("litePreference.data.bDisSelfMAnim", true);
            flash.SetGameObject("litePreference.data.bDisWepAnim", true);
            flash.SetGameObject("litePreference.data.bDisSkillAnim", true);
            flash.SetGameObject("litePreference.data.bDisAuraAnim", true);
            flash.SetGameObject("litePreference.data.bDisDmgDisplay", true);

            if (!flash.GetGameObject<bool>("ui.monsterIcon.redX.visible"))
                flash.CallGameFunction("world.toggleMonsters");

            ApplyCrowdMode(true);
        }
        catch { }
    }

    private void ScriptStarted(ScriptOption recipient, ScriptStartedMessage message)
    {
        lock (recipient._antiLagSyncLock)
        {
            recipient._scriptRunning = true;
            recipient._scriptAntiLagActive = false;
            if (!recipient._anyAntiLagApplied)
                recipient._userLagKiller = recipient._lagKiller;
        }

        recipient._preScriptOptions = new PreScriptOptionsSnapshot(
            recipient.InfiniteRange,
            recipient.DisableFX,
            recipient.DisableCollisions,
            recipient.Magnetise,
            recipient.HidePlayers);

        if (recipient.StreamerMode)
            recipient.ApplyStreamerMode(true);
    }

    internal void OnLiteAntiLagTriggered()
    {
        long epoch;
        lock (_antiLagSyncLock)
        {
            if (!_scriptRunning || _scriptAntiLagActive)
                return;

            _scriptAntiLagActive = true;
            _anyAntiLagApplied = true;
            epoch = ++_antiLagEpoch;
        }

        _ = Task.Run(() => ApplyFullAntiLagBundleWithGuardAsync(epoch, reassertAfterStop: false));
    }

    private bool IsAntiLagRestoreEpochValid(long expectedEpoch)
    {
        if (_disposed)
            return false;

        lock (_antiLagSyncLock)
        {
            return _antiLagEpoch == expectedEpoch && !_anyAntiLagApplied;
        }
    }

    private static void SetSuppressingUserLagKillerSave(Action apply)
    {
        _suppressUserLagKillerSave = true;
        try
        {
            apply();
        }
        finally
        {
            _suppressUserLagKillerSave = false;
        }
    }

    private async Task DisableAntiLagBundleStaggeredAsync(long expectedEpoch)
    {
        try
        {
            await _antiLagOperationLock.WaitAsync().ConfigureAwait(false);
            try
            {
                if (!IsAntiLagRestoreEpochValid(expectedEpoch))
                    return;

                await Task.Delay(150).ConfigureAwait(false);
                if (!IsAntiLagRestoreEpochValid(expectedEpoch))
                    return;

                var flash = _lazyFlash.Value;
                AntiLagLiteBaseline baseline = PeekAntiLagBaseline();

                SetSuppressingUserLagKillerSave(() => LagKiller = false);
                if (flash != null && flash.IsWorldLoaded)
                {
                    try { flash.Call("clearSpFXQueues"); } catch { }
                    flash.SetGameObject("litePreference.data.bFreezeMons", baseline.FreezeMons);
                    flash.SetGameObject("litePreference.data.bDisDmgStrobe", DamageNumbers || baseline.DisDmgStrobe);
                    flash.SetGameObject("litePreference.data.bDisSelfMAnim", baseline.DisSelfMAnim);
                    flash.SetGameObject("litePreference.data.bDisWepAnim", baseline.DisWepAnim);
                    flash.SetGameObject("litePreference.data.bDisAuraAnim", baseline.DisAuraAnim);
                }

                await Task.Delay(60).ConfigureAwait(false);
                if (!IsAntiLagRestoreEpochValid(expectedEpoch))
                    return;

                SetSuppressingUserLagKillerSave(() => DamageNumbers = true);
                if (flash != null && flash.IsWorldLoaded)
                {
                    flash.SetGameObject("litePreference.data.bDisDmgDisplay", DamageNumbers || baseline.DisDmgDisplay);
                    flash.SetGameObject("litePreference.data.bDisDmgStrobe", DamageNumbers || baseline.DisDmgStrobe);
                    flash.SetGameObject("litePreference.data.bDisMonAnim", baseline.DisMonAnim);
                    if (flash.GetGameObject<bool>("ui.monsterIcon.redX.visible"))
                        flash.CallGameFunction("world.toggleMonsters");
                }

                await Task.Delay(60).ConfigureAwait(false);
                if (!IsAntiLagRestoreEpochValid(expectedEpoch))
                    return;

                SetSuppressingUserLagKillerSave(() => DisableFX = false);
                if (flash != null && flash.IsWorldLoaded)
                    flash.SetGameObject("litePreference.data.bDisSkillAnim", baseline.DisSkillAnim);

                await Task.Delay(60).ConfigureAwait(false);
                if (!IsAntiLagRestoreEpochValid(expectedEpoch))
                    return;

                SetSuppressingUserLagKillerSave(() => HidePlayers = false);
                if (flash != null && flash.IsWorldLoaded)
                {
                    ApplyCrowdMode(string.Equals(baseline.CrowdMode, "on", StringComparison.OrdinalIgnoreCase), baseline.CrowdMode);
                    FlushLitePreferences(flash);
                    ClearAntiLagBaseline();
                }

                lock (_antiLagSyncLock)
                {
                    if (_antiLagEpoch == expectedEpoch && !_anyAntiLagApplied && !_scriptRunning)
                        _scriptAntiLagActive = false;
                }
            }
            finally
            {
                _antiLagOperationLock.Release();
            }
        }
        catch { }
    }

    private void DisableAntiLagBundle()
    {
        try
        {
            var flash = _lazyFlash.Value;
            AntiLagLiteBaseline baseline = PeekAntiLagBaseline();

            _suppressUserLagKillerSave = true;
            try
            {
                LagKiller = false;
                DisableFX = false;
                HidePlayers = false;
                DamageNumbers = true;
            }
            finally
            {
                _suppressUserLagKillerSave = false;
            }

            if (flash == null || !flash.IsWorldLoaded)
                return;

            try { flash.Call("clearSpFXQueues"); } catch { }
            flash.SetGameObject("litePreference.data.bDisDmgDisplay", DamageNumbers || baseline.DisDmgDisplay);
            flash.SetGameObject("litePreference.data.bFreezeMons", baseline.FreezeMons);
            flash.SetGameObject("litePreference.data.bDisMonAnim", baseline.DisMonAnim);
            flash.SetGameObject("litePreference.data.bDisDmgStrobe", DamageNumbers || baseline.DisDmgStrobe);
            flash.SetGameObject("litePreference.data.bDisSelfMAnim", baseline.DisSelfMAnim);
            flash.SetGameObject("litePreference.data.bDisWepAnim", baseline.DisWepAnim);
            flash.SetGameObject("litePreference.data.bDisSkillAnim", baseline.DisSkillAnim);
            flash.SetGameObject("litePreference.data.bDisAuraAnim", baseline.DisAuraAnim);

            if (flash.GetGameObject<bool>("ui.monsterIcon.redX.visible"))
                flash.CallGameFunction("world.toggleMonsters");

            ApplyCrowdMode(string.Equals(baseline.CrowdMode, "on", StringComparison.OrdinalIgnoreCase), baseline.CrowdMode);
            FlushLitePreferences(flash);
            ClearAntiLagBaseline();
        }
        catch { }
    }

    private readonly object _mapQualityLock = new();
    private CancellationTokenSource? _mapQualityCts;

    private void MapChanged(ScriptOption recipient, MapChangedMessage message)
    {
        bool applyCrowd;
        lock (recipient._antiLagSyncLock)
        {
            applyCrowd = recipient._anyAntiLagApplied;
        }

        if (applyCrowd)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(500).ConfigureAwait(false);
                    bool stillApplied;
                    lock (recipient._antiLagSyncLock)
                        stillApplied = recipient._anyAntiLagApplied;
                    if (stillApplied)
                        recipient.ApplyCrowdMode(true);
                }
                catch { }
            });
        }

        else if (recipient.HasPendingAntiLagBaseline())
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(500).ConfigureAwait(false);
                    bool stillApplied;
                    lock (recipient._antiLagSyncLock)
                    {
                        stillApplied = recipient._anyAntiLagApplied;
                    }

                    if (!stillApplied && recipient.HasPendingAntiLagBaseline())
                        recipient.DisableAntiLagBundle();
                }
                catch { }
            });
        }

        if (recipient.StreamerMode)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(1000).ConfigureAwait(false);
                    recipient.ApplyStreamerMode(true);
                }
                catch { }
            });
        }
        else if (recipient.HasPendingStreamerBaseline())
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(1000).ConfigureAwait(false);
                    var flash = recipient._lazyFlash.Value;
                    if (!recipient.StreamerMode && flash != null && flash.IsWorldLoaded)
                        recipient.RestoreAndClearStreamerBaseline(flash);
                }
                catch { }
            });
        }

        if (recipient.DamageNumbers)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(750).ConfigureAwait(false);
                    var flash = recipient._lazyFlash.Value;
                    if (recipient.DamageNumbers && flash != null && flash.IsWorldLoaded)
                    {
                        recipient.EnsureDamageNumbersBaselineCaptured(flash);
                        flash.SetGameObject("litePreference.data.bDisDmgDisplay", true);
                        flash.SetGameObject("litePreference.data.bDisDmgStrobe", true);
                    }
                }
                catch { }
            });
        }
        else if (!applyCrowd && recipient.HasPendingDamageNumbersBaseline())
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(750).ConfigureAwait(false);
                    var flash = recipient._lazyFlash.Value;
                    if (!recipient.DamageNumbers && flash != null && flash.IsWorldLoaded)
                        recipient.RestoreAndClearDamageNumbersBaseline(flash);
                }
                catch { }
            });
        }

        EnforceMapQualityAsync(recipient);
    }

    private static void EnforceMapQualityAsync(ScriptOption recipient)
    {
        try
        {
            recipient.EnforceRenderState(flushGamePref: false);

            var cts = new CancellationTokenSource();
            CancellationToken token = cts.Token;
            lock (recipient._mapQualityLock)
            {
                if (recipient._disposed)
                {
                    cts.Dispose();
                    return;
                }
                var previous = recipient._mapQualityCts;
                recipient._mapQualityCts = cts;
                try { previous?.Cancel(); } catch (ObjectDisposedException) { }
            }

            _ = Task.Run(async () =>
            {
                try
                {
                    // Wait for the new map SWF load to finish so any frame-1 quality reset is overridden.
                    for (int i = 0; i < 40 && !token.IsCancellationRequested; i++)
                    {
                        await Task.Delay(250, token);
                        var flash = recipient._lazyFlash.Value;
                        if (flash == null)
                            break;

                        if (!flash.TryCall<bool>("isNull", TimeSpan.FromMilliseconds(1000), token, out bool isWorldNull, "world"))
                            continue;

                        bool loading = !isWorldNull
                            && flash.TryCall<bool>("getGameObject", TimeSpan.FromMilliseconds(1000), token, out bool mapLoading, "world.mapLoadInProgress")
                            && mapLoading;
                        if (!loading)
                        {
                            await Task.Delay(150, token);
                            break;
                        }
                    }

                    if (!token.IsCancellationRequested)
                        recipient.EnforceRenderState(flushGamePref: false);
                }
                catch (OperationCanceledException) { }
                catch { }
                finally
                {
                    lock (recipient._mapQualityLock)
                    {
                        if (ReferenceEquals(recipient._mapQualityCts, cts))
                            recipient._mapQualityCts = null;
                    }
                    cts.Dispose();
                }
            });
        }
        catch { }
    }

    private void ScriptStopped(ScriptOption recipient, ScriptStoppedMessage message)
    {
        using (BeginSharedOptionApply())
        {
            recipient.AutoRelogin = false;
        }
        recipient.AggroAllMonsters = false;
        recipient.AggroMonsters = false;
        recipient.SkipCutscenes = false;

        if (recipient._preScriptOptions is { } pre)
        {
            recipient._preScriptOptions = null;
            if (recipient.InfiniteRange != pre.InfiniteRange) recipient.InfiniteRange = pre.InfiniteRange;
            if (recipient.DisableFX != pre.DisableFX) recipient.DisableFX = pre.DisableFX;
            if (recipient.DisableCollisions != pre.DisableCollisions) recipient.DisableCollisions = pre.DisableCollisions;
            if (recipient.Magnetise != pre.Magnetise) recipient.Magnetise = pre.Magnetise;
            if (recipient.HidePlayers != pre.HidePlayers) recipient.HidePlayers = pre.HidePlayers;
        }

        bool keepAntiLag;
        long epoch;
        lock (recipient._antiLagSyncLock)
        {
            recipient._scriptRunning = false;
            keepAntiLag = recipient.IsManualOrAutoAntiLagWanted();
            recipient._anyAntiLagApplied = keepAntiLag;
            recipient._scriptAntiLagActive = false;
            epoch = ++recipient._antiLagEpoch;
        }

        if (keepAntiLag)
        {
            _ = Task.Run(() => recipient.ApplyFullAntiLagBundleWithGuardAsync(epoch, reassertAfterStop: true));
        }
        else
        {
            _ = Task.Run(() => recipient.RestoreUserStateWithGuardAsync(epoch));
        }
    }

    private async Task RestoreUserStateWithGuardAsync(long expectedEpoch)
    {
        await _antiLagOperationLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!IsAntiLagRestoreEpochValid(expectedEpoch))
                return;

            _userLagKiller = false;
            using (BeginTrustedFpsWrite())
                SetFPS = _userSetFPS;
            DisableAntiLagBundle();
        }
        finally
        {
            _antiLagOperationLock.Release();
        }

        // CoreBots.StopBotAsync runs a background Task.Run on stop that resets Lite flags and
        // calls world.toggleMonsters without awaiting. Re-assert clean state after a short settle delay.
        int[] delaysMs = [250, 600];
        for (int i = 0; i < delaysMs.Length; i++)
        {
            await Task.Delay(delaysMs[i]).ConfigureAwait(false);
            await _antiLagOperationLock.WaitAsync().ConfigureAwait(false);
            try
            {
                lock (_antiLagSyncLock)
                {
                    if (_antiLagEpoch != expectedEpoch || _anyAntiLagApplied || _scriptRunning)
                        return;
                }

                using (BeginTrustedFpsWrite())
                    SetFPS = _userSetFPS;
                DisableAntiLagBundle();

                if (i == delaysMs.Length - 1)
                {
                    lock (_antiLagSyncLock)
                    {
                        if (_antiLagEpoch == expectedEpoch && !_anyAntiLagApplied && !_scriptRunning)
                        {
                            _scriptAntiLagActive = false;
                        }
                    }
                }
            }
            finally
            {
                _antiLagOperationLock.Release();
            }
        }
    }

    private void ApplyCrowdMode(bool enabled, string? modeOverride = null)
    {
        try
        {
            var flash = _lazyFlash.Value;
            if (flash == null || !flash.IsWorldLoaded)
                return;

            string mode = modeOverride ?? (enabled ? "on" : "off");
            flash.SetGameObject("litePreference.data.sCrowd", mode);
            flash.SetGameObject("world.rootClass.crowdOn", enabled);
            flash.CallGameFunction("world.rootClass.applyPlayerCache");
        }
        catch { }
    }

    private readonly Lazy<IFlashUtil> _lazyFlash;
    private readonly ISettingsService _settingsService;
    private Dictionary<string, string>? _userOptions;
    private bool _isInitializing;

    private IFlashUtil Flash => _lazyFlash.Value;

    public ImmutableDictionary<string, Func<object>> OptionDictionary { get; }

    [ObservableProperty]
    private bool _attackWithoutTarget;

    private bool _acceptACDrops;

    public bool AcceptACDrops
    {
        get => _acceptACDrops;
        set
        {
            if (!SetProperty(ref _acceptACDrops, value, true))
                return;
            if (!_isInitializing)
            {
                PersistGlobalAcceptACDrops(value);
                BroadcastSharedCommandToOtherClients("acceptACDrops", nameof(AcceptACDrops), value ? "True" : "False");
            }
        }
    }

    public void ApplySharedAcceptACDrops(bool value)
    {
        if (_acceptACDrops == value)
            return;

        SetProperty(ref _acceptACDrops, value, true);
        try
        {
            var shared = _settingsService?.GetShared();
            if (shared is not null)
            {
                shared.AcceptACDrops = value;
                shared.HasAcceptACDrops = true;
            }
        }
        catch { }
    }

    private bool ReadGlobalAcceptACDrops()
    {
        try
        {
            var shared = _settingsService?.GetShared();
            if (shared is not null)
            {
                if (shared.HasAcceptACDrops || shared.AcceptACDrops)
                    return shared.AcceptACDrops;
                if (_userOptions is not null &&
                    _userOptions.TryGetValue(nameof(AcceptACDrops), out string? legacy) &&
                    bool.TryParse(legacy, out bool legacyVal) &&
                    legacyVal)
                {
                    PersistGlobalAcceptACDrops(true);
                    return true;
                }
            }
            return _settingsService?.Get<bool>(nameof(AcceptACDrops)) ?? false;
        }
        catch
        {
            return false;
        }
    }

    private void PersistGlobalAcceptACDrops(bool value)
    {
        try
        {
            var shared = _settingsService?.GetShared();
            if (shared is not null)
                shared.HasAcceptACDrops = true;
            _settingsService?.Set(nameof(AcceptACDrops), value);
        }
        catch { }
    }

    private bool _pickupACDropsAndSendToBank;
    public bool PickupACDropsAndSendToBank
    {
        get => _pickupACDropsAndSendToBank;
        set { if (SetProperty(ref _pickupACDropsAndSendToBank, value, true) && !_isInitializing) _settingsService?.Set("BonxieMux.PickupACDropsAndSendToBank", value); }
    }

    private bool _rejectNonACDrops;
    public bool RejectNonACDrops
    {
        get => _rejectNonACDrops;
        set { if (SetProperty(ref _rejectNonACDrops, value, true) && !_isInitializing) _settingsService?.Set("BonxieMux.RejectNonACDrops", value); }
    }

    [ObservableProperty]
    private bool _ignoreScriptRejectElse;

    // When another account on the same server keeps dying (10 deaths without a kill, or 15
    // minutes of only deaths), stop this account's script, go help, then come back and start it again.
    private WatchDog.Shared.SharedRescueSettings? _rescueSettings;
    private string _rescueAccount = "";
    public bool RescueAllies
    {
        get => _rescueSettings?.Enabled ?? false;
        set { if (!_isInitializing) _rescueSettings?.SetEnabled(value); }
    }
    public bool AllowThisAccountToRescue
    {
        get => _rescueSettings?.IsAllowed(_rescueAccount) ?? true;
        set { if (!_isInitializing && _rescueAccount.Length > 0) _rescueSettings?.SetAllowed(_rescueAccount, value); }
    }
    public int RescueDelayMinutes
    {
        get => _rescueSettings?.DelayMinutes ?? 15;
        set { if (!_isInitializing) _rescueSettings?.SetDelayMinutes(value); }
    }
    public int RescueDeathsBeforeCalling
    {
        get => _rescueSettings?.DeathsBeforeRescue ?? 10;
        set { if (!_isInitializing) _rescueSettings?.SetDeathsBeforeRescue(value); }
    }
    /// <summary>Wait before helping the same account again (shared with every client on this PC).</summary>
    public bool RescueCooldownEnabled
    {
        get => _rescueSettings?.CooldownEnabled ?? true;
        set { if (!_isInitializing) _rescueSettings?.SetCooldownEnabled(value); }
    }
    public int RescueCooldownMinutes
    {
        get => _rescueSettings?.CooldownMinutes ?? 10;
        set { if (!_isInitializing) _rescueSettings?.SetCooldownMinutes(value); }
    }
    /// <summary>A helper that dies this many times without a kill gives up and restores its own setup.</summary>
    public int RescueHelperDeathLimit
    {
        get => _rescueSettings?.HelperDeathsWithoutKill ?? 5;
        set { if (!_isInitializing) _rescueSettings?.SetHelperDeathsWithoutKill(value); }
    }
    /// <summary>Helpers are released after this many minutes without a kill or death of the caller (0 = no limit).</summary>
    public int RescueHoldLimitMinutes
    {
        get => _rescueSettings?.HoldLimitMinutes ?? 30;
        set { if (!_isInitializing) _rescueSettings?.SetHoldLimitMinutes(value); }
    }
    /// <summary>Helpers switch to the CoreBots Boss class and gear while helping (default on).</summary>
    public bool RescueUseBossLoadout
    {
        get => _rescueSettings?.UseBossLoadout ?? true;
        set { if (!_isInitializing) _rescueSettings?.SetUseBossLoadout(value); }
    }

    /// <summary>One account of the Watch Dog's Accounts tab.</summary>
    public sealed record RescueAccountInfo(string Account, string Server, string Map, string Status, bool CanHelp, bool CanRequest);

    /// <summary>The accounts on this PC that run the Watch Dog (VibeSkuffle or the plugin) and reported in the last seconds.</summary>
    public IReadOnlyList<RescueAccountInfo> RescueAccounts()
    {
        List<RescueAccountInfo> list = new();
        foreach (var a in WatchDog.Shared.RescueAccountHub.ReadAccounts())
        {
            var s = a.Status;
            string status = !s.Enabled ? "Rescue Allies is off" : s.Calling ? "Help requested" : s.Phase.Length > 0 ? s.Phase : s.Helper;
            bool canHelp = _rescueSettings?.IsAllowed(a.Account) ?? true;
            list.Add(new RescueAccountInfo(a.Account, a.Server, a.Map, status, canHelp, s.Enabled && !s.Calling));
        }
        return list;
    }

    /// <summary>Asks the named account to request help in its current map (it needs Rescue Allies on). Returns what to tell the person.</summary>
    public string RequestRescueHelpFor(string account) => WatchDog.Shared.RescueAccountHub.RequestManualHelp(account);

    /// <summary>Lets or stops the named account from helping others.</summary>
    public void SetAccountCanHelp(string account, bool allowed) => _rescueSettings?.SetAllowed(account, allowed);

    internal void BindRescueAccount(string? account)
    {
        account = account?.Trim() ?? "";
        if (_rescueAccount.Equals(account, StringComparison.OrdinalIgnoreCase)) return;
        _rescueAccount = account;
        OnPropertyChanged(nameof(AllowThisAccountToRescue));
    }

    private void NotifyRescueSettingsChanged()
    {
        OnPropertyChanged(nameof(RescueAllies));
        OnPropertyChanged(nameof(AllowThisAccountToRescue));
        OnPropertyChanged(nameof(RescueDelayMinutes));
        OnPropertyChanged(nameof(RescueDeathsBeforeCalling));
        OnPropertyChanged(nameof(RescueCooldownEnabled));
        OnPropertyChanged(nameof(RescueCooldownMinutes));
        OnPropertyChanged(nameof(RescueHelperDeathLimit));
        OnPropertyChanged(nameof(RescueHoldLimitMinutes));
        OnPropertyChanged(nameof(RescueUseBossLoadout));
    }

    private bool _acceptAllDrops;

    public bool AcceptAllDrops
    {
        get => _acceptAllDrops;
        set
        {
            if (SetProperty(ref _acceptAllDrops, value, true) && value)
                RejectAllDrops = false;
        }
    }

    private bool _rejectAllDrops;

    public bool RejectAllDrops
    {
        get => _rejectAllDrops;
        set
        {
            if (SetProperty(ref _rejectAllDrops, value, true) && value)
                AcceptAllDrops = false;
        }
    }

    [ObservableProperty]
    private bool _restPackets;

    [ObservableProperty]
    private bool _safeTimings = true;

    [CallBinding("skipCutscenes", UseValue = false, Get = false, HasSetter = true)]
    private bool _skipCutscenes;

    [ObservableProperty]
    private bool _privateRooms;

    [CallBinding("magnetize", UseValue = false, Get = false, HasSetter = true)]
    private bool _magnetise;

    private bool _lagKiller;
    private bool _userLagKiller;
    private bool _scriptRunning;

    public bool LagKiller
    {
        get => _lagKiller;
        set
        {
            if (!_scriptRunning && !_anyAntiLagApplied && !_suppressUserLagKillerSave && !_isInitializing && _settingsService != null)
            {
                _userLagKiller = value;
                _settingsService.Set("UserLagKiller", value);
            }
            else if (_scriptRunning && value && !_suppressUserLagKillerSave)
            {
                OnLiteAntiLagTriggered();
            }

            try
            {
                var flash = _lazyFlash?.Value;
                if (flash != null)
                    flash.Call("killLag", value);
            }
            catch { }

            SetProperty(ref _lagKiller, value);
        }
    }

    private int _setFPS = 24;
    private int _userSetFPS = 24;
    [ThreadStatic]
    private static bool _allowTrustedFpsWrite;

    [ThreadStatic]
    private static bool _isApplyingSharedOption;

    private static readonly HashSet<string> GlobalSyncedOptions = new(StringComparer.Ordinal)
    {
        nameof(StreamerMode),
        nameof(AutoHeadless),
        nameof(AutoHeadlessExcludeFocused),
        nameof(AutoHeadlessExcludeGridView),
        nameof(AutoAntiLag),
        nameof(AutoAntiLagExcludeFocused),
        nameof(AutoAntiLagExcludeGridView),
        nameof(AutoMute),
        nameof(AutoMuteExcludeFocused),
        nameof(AutoMuteExcludeGridView),
        nameof(DamageNumbers),
        nameof(CompactNumbers),
        nameof(UnitFrameHealth),
        nameof(MovableTargetFrame),
        nameof(AutoRelogin),
        nameof(AutoReloginAny),
        nameof(ReloginFallback),
        nameof(RetryRelogin),
        nameof(SafeRelogin),
        nameof(ReloginServer)
    };

    public static bool IsApplyingSharedOption => _isApplyingSharedOption;

    public static bool IsGlobalSyncedOption(string? propertyName) =>
        propertyName is not null && GlobalSyncedOptions.Contains(propertyName);

    internal static IDisposable BeginSharedOptionApply() => new SharedOptionApplyScope();

    private readonly struct SharedOptionApplyScope : IDisposable
    {
        private readonly bool _previous;

        public SharedOptionApplyScope()
        {
            _previous = _isApplyingSharedOption;
            _isApplyingSharedOption = true;
        }

        public void Dispose() => _isApplyingSharedOption = _previous;
    }

    internal static IDisposable BeginTrustedFpsWrite() => new TrustedFpsWriteScope();

    private readonly struct TrustedFpsWriteScope : IDisposable
    {
        private readonly bool _previous;

        public TrustedFpsWriteScope()
        {
            _previous = _allowTrustedFpsWrite;
            _allowTrustedFpsWrite = true;
        }

        public void Dispose() => _allowTrustedFpsWrite = _previous;
    }

    public int SetFPS
    {
        get => _setFPS;
        set
        {
            // Ignore script-side FPS overrides (including CoreBots' Task.Run) so the user's Options > Game FPS always wins.
            if (!_allowTrustedFpsWrite && (Thread.CurrentThread.Name == "Script Thread" || Thread.CurrentThread.IsThreadPoolThread))
                return;

            if (!_scriptRunning)
                _userSetFPS = value;

            if (_setFPS == value)
                return;

            _setFPS = value;
            if (!IsHeadlessNow() && !_isBackgroundThrottled)
            {
                try { Flash.SetGameObject("stage.frameRate", value); } catch { }
            }
            OnPropertyChanged(nameof(SetFPS));
        }
    }

    [ObjectBinding("ui.mcFPS.visible", HasSetter = true)]
    private bool _showFPS = false;

    private readonly record struct RenderSyncKey(
        int TargetFps,
        double TargetVolume,
        string PrefQuality,
        string RuntimeQuality,
        bool ShouldFlush);

    private string _stageQuality = "MEDIUM";
    private bool _isForegroundFocused = true;
    private bool _isBackgroundThrottled;
    private bool _mutedByHeadless;
    private bool _renderHasPendingRequest;
    private bool _renderForceRuntimeQuality;
    private bool _renderFlushGamePrefPending;
    private bool _renderForceApplyPending;
    private bool _hasAppliedRenderKey;
    private RenderSyncKey _lastAppliedRenderKey;
    private DateTime _lastWorkingSetTrimUtc = DateTime.MinValue;
    private long _renderDesiredVersion;
    private bool _renderWorkerRunning;
    private CancellationTokenSource? _renderWaitCts;
    private readonly object _renderLock = new();

    /// <summary>
    /// Gets whether this client is currently the focused foreground tab and eligible for full stage quality rendering.
    /// </summary>
    public bool CanRenderFullQuality => !IsHeadlessNow() && !_isBackgroundThrottled && _isForegroundFocused;

    /// <summary>
    /// Sets whether this window/tab is currently the focused foreground tab.
    /// </summary>
    public void SetForegroundFocus(bool isForegroundFocused)
    {
        lock (_renderLock)
        {
            if (_isForegroundFocused == isForegroundFocused)
                return;

            _isForegroundFocused = isForegroundFocused;
        }

        RequestRenderStateSync(flushGamePref: false);
    }

    /// <summary>
    /// Sets whether this client is throttled because it is a background tab.
    /// </summary>
    public void SetBackgroundThrottle(bool throttled)
    {
        lock (_renderLock)
        {
            if (_isBackgroundThrottled == throttled)
                return;

            _isBackgroundThrottled = throttled;
        }

        RequestRenderStateSync(flushGamePref: false);
    }

    /// <summary>
    /// Applies Flash stage quality and syncs AQW's in-game Visuals preference:
    /// LOW if headless or a background tab; configured StageQuality if foreground focused.
    /// </summary>
    public void ApplyStageQuality(bool flushGamePref = false) =>
        RequestRenderStateSync(flushGamePref: flushGamePref, forceApply: true);

    /// <summary>
    /// Re-enforces headless/throttled render limits and Flash stage quality.
    /// </summary>
    public void EnforceRenderState(bool flushGamePref = false) =>
        RequestRenderStateSync(flushGamePref: flushGamePref, forceApply: true);

    /// <summary>
    /// Gets or sets the Flash rendering stage quality (LOW, MEDIUM, HIGH, AUTO).
    /// </summary>
    public string StageQuality
    {
        get => _stageQuality;
        set
        {
            string val = NormalizeStageQuality(value);
            if (_stageQuality == val)
                return;

            SetProperty(ref _stageQuality, val);
            PersistGlobalStageQuality(val);

            RequestRenderStateSync(flushGamePref: true, forceApply: true);

            BroadcastSharedCommandToOtherClients("stageQuality", nameof(StageQuality), val);
        }
    }

    /// <summary>
    /// Updates global StageQuality after the user changes Visuals inside the game's Options UI.
    /// </summary>
    public void SyncStageQualityFromGame(string? quality)
    {
        string val = NormalizeStageQuality(quality);
        if (_stageQuality == val)
        {
            RequestRenderStateSync(flushGamePref: false, triggeredFromGameUi: true, forceApply: true);
            return;
        }

        SetProperty(ref _stageQuality, val);
        PersistGlobalStageQuality(val);

        RequestRenderStateSync(flushGamePref: false, triggeredFromGameUi: true, forceApply: true);

        BroadcastSharedCommandToOtherClients("stageQuality", nameof(StageQuality), val);
    }

    /// <summary>
    /// Applies a global StageQuality update received from a sibling client without re-broadcasting.
    /// </summary>
    public void ApplySharedStageQuality(string? quality)
    {
        string val = NormalizeStageQuality(quality);
        if (_stageQuality == val)
            return;

        SetProperty(ref _stageQuality, val);
        PersistGlobalStageQuality(val);
        RequestRenderStateSync(flushGamePref: true, forceApply: true);
    }

    private static string NormalizeStageQuality(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return "MEDIUM";

        string upper = value.Trim().ToUpperInvariant();
        return upper switch
        {
            "LOW" => "LOW",
            "MEDIUM" => "MEDIUM",
            "HIGH" => "HIGH",
            "AUTO" => "AUTO",
            _ => "MEDIUM"
        };
    }

    private string ReadGlobalStageQuality()
    {
        try
        {
            string? saved = _settingsService?.Get<string>("StageQuality");
            if (!string.IsNullOrWhiteSpace(saved))
                return NormalizeStageQuality(saved);

            return NormalizeStageQuality(_settingsService?.GetShared()?.StageQuality);
        }
        catch
        {
            return "MEDIUM";
        }
    }

    private void PersistGlobalStageQuality(string quality)
    {
        try
        {
            _settingsService?.Set("StageQuality", quality);
            var shared = _settingsService?.GetShared();
            if (shared is not null)
                shared.StageQuality = quality;
        }
        catch { }
    }

    private static void BroadcastSharedCommandToOtherClients(string kind, string name, string value)
    {
        try
        {
            int myPid = Environment.ProcessId;
            foreach (var other in Skua.Core.Services.OptionSharing.OtherClients(myPid))
            {
                Skua.Core.Services.OptionSharing.Send(other.ProcessId, new Skua.Core.Services.SharedOptionCommand(kind, name, value));
            }
        }
        catch { }
    }

    [ObservableProperty]
    private bool _aggroMonsters;

    [ObservableProperty]
    private bool _aggroAllMonsters;

    [CallBinding("infiniteRange", UseValue = false, Get = false, HasSetter = true)]
    private bool _infiniteRange;

    [ModuleBinding("DisableFX")]
    private bool _disableFX;

    [ObservableProperty]
    private bool _autoRelogin;

    [ObservableProperty]
    private bool _autoReloginAny;

    [ObservableProperty]
    private bool _retryRelogin = true;

    [ObservableProperty]
    private bool _safeRelogin;

    // Deliberately not on IScriptOption: it is a UI setting only, scripts don't get a handle on it
    [ObservableProperty]
    private bool _reloginFallback;

    [ModuleBinding("DisableCollisions")]
    private bool _disableCollisions;

    [CallBinding("disableDeathAd", Get = false, HasSetter = true)]
    private bool _disableDeathAds;

    [ObservableProperty]
    private bool _autoHeadless = true;
    [ObservableProperty]
    private bool _autoHeadlessExcludeFocused = true;
    [ObservableProperty]
    private bool _autoHeadlessExcludeGridView = true;

    private bool _headlessMode;
    public bool HeadlessMode
    {
        get => _headlessMode;
        set
        {
            bool before;
            bool nowHeadless;
            lock (_renderLock)
            {
                if (_headlessMode == value)
                    return;

                before = IsHeadlessNow();
                _headlessMode = value;
                nowHeadless = IsHeadlessNow();
            }

            OnPropertyChanged();
            if (before != nowHeadless)
            {
                OnPropertyChanged(AutoHeadlessActiveChanged);
                RequestRenderStateSync(flushGamePref: false);
            }
        }
    }

    public const string AutoHeadlessActiveChanged = "AutoHeadlessActive";
    private bool _autoHeadlessActive;
    public bool IsHeadlessNow() => _autoHeadlessActive || _headlessMode;

    public void SetAutoHeadless(bool active)
    {
        bool before;
        bool nowHeadless;
        lock (_renderLock)
        {
            if (_autoHeadlessActive == active)
                return;

            before = IsHeadlessNow();
            _autoHeadlessActive = active;
            nowHeadless = IsHeadlessNow();
        }

        // Notify UI before dispatching Flash IPC so XMapWindow(_player) and Avalonia repaints never wait on a blocked player.
        OnPropertyChanged(AutoHeadlessActiveChanged);
        if (before != nowHeadless)
            RequestRenderStateSync(flushGamePref: false);
    }

    private void RequestRenderStateSync(bool flushGamePref, bool triggeredFromGameUi = false, bool forceApply = false)
    {
        bool startWorker = false;
        CancellationTokenSource? toCancel = null;

        lock (_renderLock)
        {
            if (flushGamePref)
                _renderFlushGamePrefPending = true;
            if (forceApply)
                _renderForceApplyPending = true;

            if (!_renderHasPendingRequest || !triggeredFromGameUi)
                _renderForceRuntimeQuality = !triggeredFromGameUi;
            _renderHasPendingRequest = true;

            _renderDesiredVersion++;

            // Cancel any pending settle debounce or retry sleep so state transitions proceed promptly,
            // while never aborting an already-transmitted TCP request (avoids flooding Mugetsu).
            toCancel = _renderWaitCts;
            try { toCancel?.Cancel(); } catch (ObjectDisposedException) { }

            if (!_renderWorkerRunning)
            {
                _renderWorkerRunning = true;
                startWorker = true;
            }
        }

        if (startWorker)
            _ = Task.Run(RunRenderStateSyncLoopAsync);
    }

    private async Task RunRenderStateSyncLoopAsync()
    {
        long lastRetryVersion = -1;
        int retriesForVersion = 0;

        while (true)
        {
            long version;
            bool isHeadless;
            bool shouldMute;
            bool isReduced;
            bool shouldDebounceReduced;
            RenderSyncKey key;
            bool forceApply;
            CancellationTokenSource? waitCts = null;

            lock (_renderLock)
            {
                version = _renderDesiredVersion;
                isHeadless = IsHeadlessNow();
                shouldMute = isHeadless || !_isForegroundFocused;
                isReduced = isHeadless || _isBackgroundThrottled;
                bool allowFullQuality = !isReduced && _isForegroundFocused;

                int normalFps = SetFPS > 2 ? SetFPS : 24;
                // Mugetsu suspends GPU rendering via SkuaVisible(false) when hidden/headless, so we keep
                // AQW's native 24 FPS tick rate (capping only if SetFPS > 24) to avoid slowing down scripts
                // or ENTER_FRAME game actions while still saving GPU/CPU/energy.
                int targetFps = isReduced ? Math.Min(normalFps, 24) : normalFps;
                double targetVolume = shouldMute ? 0.0 : (_mutedByHeadless ? 1.0 : -1.0);

                bool isAuto = string.Equals(StageQuality, "AUTO", StringComparison.OrdinalIgnoreCase);
                string prefQuality = !allowFullQuality && isAuto ? "LOW" : StageQuality;
                bool fromGameUi = _renderHasPendingRequest && !_renderForceRuntimeQuality;
                string runtimeQuality = fromGameUi
                    ? string.Empty
                    : (allowFullQuality ? StageQuality : "LOW");
                bool shouldFlush = !fromGameUi
                    && _renderFlushGamePrefPending
                    && string.Equals(prefQuality, StageQuality, StringComparison.OrdinalIgnoreCase);

                key = new RenderSyncKey(targetFps, targetVolume, prefQuality, runtimeQuality, shouldFlush);
                forceApply = _renderForceApplyPending;

                if (!forceApply && _hasAppliedRenderKey && key.Equals(_lastAppliedRenderKey))
                {
                    _renderHasPendingRequest = false;
                    _renderForceRuntimeQuality = false;
                    _renderWorkerRunning = false;
                    return;
                }

                // Debounce entry into reduced/headless state slightly so rapid tab switching does not
                // churn FPS=2 / LOW quality while switching back and forth.
                shouldDebounceReduced = isReduced && version != lastRetryVersion && _hasAppliedRenderKey;
                if (shouldDebounceReduced)
                {
                    waitCts = new CancellationTokenSource();
                    _renderWaitCts = waitCts;
                }
                else
                {
                    _renderHasPendingRequest = false;
                    _renderForceRuntimeQuality = false;
                    _renderForceApplyPending = false;
                }
            }

            if (waitCts != null)
            {
                try
                {
                    await Task.Delay(220, waitCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) { }
                finally
                {
                    lock (_renderLock)
                    {
                        if (ReferenceEquals(_renderWaitCts, waitCts))
                            _renderWaitCts = null;
                    }
                    waitCts.Dispose();
                }

                lock (_renderLock)
                {
                    if (_renderDesiredVersion != version)
                    {
                        lastRetryVersion = version;
                        retriesForVersion = 0;
                        continue;
                    }

                    // Settle period passed with same reduced state; mark this version as settled and execute.
                    lastRetryVersion = version;
                    retriesForVersion = 0;
                    _renderHasPendingRequest = false;
                    _renderForceRuntimeQuality = false;
                    _renderForceApplyPending = false;
                }
            }
            else if (version != lastRetryVersion)
            {
                lastRetryVersion = version;
                retriesForVersion = 0;
            }

            if (shouldMute)
            {
                lock (_renderLock)
                    _mutedByHeadless = true;
            }

            bool applied = false;
            try
            {
                var flash = _lazyFlash.Value;
                if (flash != null)
                {
                    TimeSpan timeout = TimeSpan.FromMilliseconds(isReduced ? 650 : 900);
                    applied = flash.TryCall<bool>(
                        "syncRenderState",
                        timeout,
                        CancellationToken.None,
                        out bool ok,
                        key.TargetFps, key.TargetVolume, key.PrefQuality, key.RuntimeQuality, key.ShouldFlush) && ok;
                }
            }
            catch { }

            bool shouldTrim = false;
            if (isReduced)
            {
                lock (_renderLock)
                {
                    if (DateTime.UtcNow - _lastWorkingSetTrimUtc >= TimeSpan.FromSeconds(60))
                    {
                        _lastWorkingSetTrimUtc = DateTime.UtcNow;
                        shouldTrim = true;
                    }
                }
            }

            if (shouldTrim)
            {
                _ = Task.Run(async () =>
                {
                    await Task.Delay(2000).ConfigureAwait(false);
                    bool stillReduced;
                    lock (_renderLock)
                        stillReduced = IsHeadlessNow() || _isBackgroundThrottled;
                    if (stillReduced)
                    {
                        try { Skua.Core.Utils.MemoryUtils.TrimWorkingSet(); } catch { }
                    }
                });
            }

            bool shouldRetry = false;
            int retryDelayMs = 0;
            CancellationTokenSource? retryWaitCts = null;

            lock (_renderLock)
            {
                if (applied)
                {
                    _hasAppliedRenderKey = true;
                    _lastAppliedRenderKey = key;
                    if (key.ShouldFlush)
                        _renderFlushGamePrefPending = false;
                    if (!shouldMute && key.TargetVolume >= 0)
                        _mutedByHeadless = false;
                }
                else
                {
                    _hasAppliedRenderKey = false;
                }

                bool superseded = _renderDesiredVersion != version;
                if (!superseded)
                {
                    if (!applied && !isReduced && retriesForVersion < 5)
                    {
                        retriesForVersion++;
                        retryDelayMs = retriesForVersion switch
                        {
                            1 => 120,
                            2 => 200,
                            3 => 300,
                            4 => 400,
                            _ => 500
                        };
                        retryWaitCts = new CancellationTokenSource();
                        _renderWaitCts = retryWaitCts;
                        shouldRetry = true;
                    }
                    else
                    {
                        _renderWorkerRunning = false;
                        return;
                    }
                }
            }

            if (shouldRetry && retryWaitCts != null)
            {
                try
                {
                    await Task.Delay(retryDelayMs, retryWaitCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) { }
                finally
                {
                    lock (_renderLock)
                    {
                        if (ReferenceEquals(_renderWaitCts, retryWaitCts))
                            _renderWaitCts = null;
                    }
                    retryWaitCts.Dispose();
                }
            }
        }
    }

    private bool _streamerMode;
    public bool StreamerMode
    {
        get => _streamerMode;
        set
        {
            if (SetProperty(ref _streamerMode, value, true))
            {
                ApplyStreamerMode(value);
                if (!_isInitializing)
                    Save();
            }
        }
    }

    // Retained for compatibility with BonxieMux's settings interface.
    [ObservableProperty]
    private string _streamerName = string.Empty;

    private void ApplyStreamerMode(bool enabled)
    {
        var overrides = Skua.Core.Services.StreamerModePolicy.GetPropertyOverrides(GetType());
        if (enabled)
        {
            foreach (var (prop, attr) in overrides)
            {
                try { prop.SetValue(this, attr.ForcedValue); } catch { }
            }

            try
            {
                var flash = _lazyFlash.Value;
                if (flash != null)
                {
                    if (flash.IsWorldLoaded)
                        EnsureStreamerBaselineCaptured(flash);
                    flash.Call("setStreamerCustomName", CustomName ?? string.Empty);
                    flash.Call("setStreamerCustomGuild", CustomGuild ?? string.Empty);
                    flash.Call("setStreamerMode", true);
                }
            }
            catch { }
        }
        else
        {
            try
            {
                var flash = _lazyFlash.Value;
                flash?.Call("setStreamerMode", false);
                if (flash != null && flash.IsWorldLoaded)
                    RestoreAndClearStreamerBaseline(flash);
            }
            catch { }

            foreach (var (prop, _) in overrides)
            {
                try
                {
                    object? offValue = prop.PropertyType == typeof(bool) ? false : null;
                    prop.SetValue(this, offValue);
                }
                catch { }
            }
        }
    }

    [ObservableProperty]
    private bool _useFunctionBasedSkills;

    [ModuleBinding("OptimizePlayers")]
    private bool _optimizePlayers = true;

    [ModuleBinding("HidePlayers")]
    private bool _hidePlayers;

    [ModuleBinding("DamageNumbers")]
    private bool _damageNumbers = true;

    [CallBinding("setCompactNumbers", Get = false, HasSetter = true)]
    private bool _compactNumbers;

    [CallBinding("setUnitFrameHealth", Get = false, HasSetter = true)]
    private bool _unitFrameHealth = true;

    [CallBinding("setMovableTargetFrame", Get = false, HasSetter = true)]
    private bool _movableTargetFrame = true;

    [ObservableProperty]
    private bool _autoCrowdMode = true;

    private string? _reloginServer = "Twilly";

    public string? ReloginServer
    {
        get => _reloginServer;
        set => SetProperty(ref _reloginServer, value, true);
    }

    [ObservableProperty]
    private string _customName = string.Empty;

    partial void OnCustomNameChanged(string value)
    {
        try
        {
            _lazyFlash.Value?.Call("setStreamerCustomName", value ?? string.Empty);
        }
        catch { }
        if (!_isInitializing)
            Save();
    }

    [ObjectBinding("world.myAvatar.pMC.pname.ti.textColor", Get = false, HasSetter = true, Default = "0xFFFFFF")]
    private int _nameColor = 0xFFFFFF;

    [ObservableProperty]
    private string _customGuild = string.Empty;

    partial void OnCustomGuildChanged(string value)
    {
        try
        {
            _lazyFlash.Value?.Call("setStreamerCustomGuild", value ?? string.Empty);
        }
        catch { }
        if (!_isInitializing)
            Save();
    }

    [ObjectBinding("world.myAvatar.pMC.pname.tg.textColor", Get = false, HasSetter = true, Default = "0xFFFFFF")]
    private int _guildColor = 0xFFFFFF;

    [ObjectBinding("world.WALKSPEED", Get = false, HasSetter = true, Default = "8")]
    private int _walkSpeed = 8;

    [ObservableProperty]
    private int _loadTimeout = 30000;

    [ObservableProperty]
    private int _huntDelay = 1000;

    [ObservableProperty]
    private int _huntBuffer = 1;

    [ObservableProperty]
    private int _maximumTries = 10;

    [ObservableProperty]
    private int _actionDelay = 800;

    [ObservableProperty]
    private int _privateNumber = 0;

    [ObservableProperty]
    private int _joinMapTries = 3;

    [ObservableProperty]
    private int _questAcceptAndCompleteTries = 30;

    [ObservableProperty]
    private int _reloginTries = 5;

    [ObservableProperty]
    private int _reloginTryDelay = 800;

    [ObservableProperty]
    private int _loginTimeout = 30000;

    [ObservableProperty]
    private HuntPriorities _HuntPriority = HuntPriorities.None;

    public void Save()
    {
        StringCollection saveOptions = new();
        foreach (PropertyInfo pi in GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (pi.Name is nameof(IsActive) or nameof(CanRenderFullQuality) or nameof(OptionDictionary) or nameof(StageQuality) or nameof(AcceptACDrops) or nameof(HeadlessMode) or nameof(AntiLag) or nameof(CustomName) or nameof(CustomGuild) or nameof(NameColor) or nameof(GuildColor) or nameof(RescueAllies) or nameof(AllowThisAccountToRescue) or nameof(RescueDelayMinutes) or nameof(RescueDeathsBeforeCalling) or nameof(RescueCooldownEnabled) or nameof(RescueCooldownMinutes) or nameof(RescueHelperDeathLimit) or nameof(RescueHoldLimitMinutes) or nameof(RescueUseBossLoadout))
                continue;
            string key = pi.Name;
            object? value = pi.GetValue(this);
            string formatted = Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
            saveOptions.Add($"{key}={formatted}");
        }
        _settingsService.Set("UserOptions", saveOptions);
    }

    public void Reset()
    {
        using var _ = BeginSharedOptionApply();
        if (!_isInitializing && _settingsService is not null)
        {
            _settingsService.ReloadSettings();
            LoadUserOptionsFromSettings();
            ApplySharedAcceptACDrops(ReadGlobalAcceptACDrops());
            ApplySharedStageQuality(ReadGlobalStageQuality());
        }

        if (_userOptions is null)
        {
            ResetToDefault();
            return;
        }

        foreach (PropertyInfo pi in GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (!pi.CanWrite || (_scriptRunning && pi.Name == nameof(LagKiller)) || pi.Name is nameof(CanRenderFullQuality) or nameof(StageQuality) or nameof(AcceptACDrops) or nameof(HeadlessMode) or nameof(AntiLag) or nameof(OptionDictionary) or nameof(CustomName) or nameof(CustomGuild) or nameof(NameColor) or nameof(GuildColor) or nameof(RescueAllies) or nameof(AllowThisAccountToRescue) or nameof(RescueDelayMinutes) or nameof(RescueDeathsBeforeCalling) or nameof(RescueCooldownEnabled) or nameof(RescueCooldownMinutes) or nameof(RescueHelperDeathLimit) or nameof(RescueHoldLimitMinutes) or nameof(RescueUseBossLoadout))
                continue;
            if (_userOptions.ContainsKey(pi.Name))
            {
                try
                {
                    if (pi.PropertyType.BaseType == typeof(Enum))
                    {
                        pi.SetValue(this, Enum.Parse(pi.PropertyType, _userOptions[pi.Name], true));
                        continue;
                    }
                    pi.SetValue(this, Convert.ChangeType(_userOptions[pi.Name], pi.PropertyType, System.Globalization.CultureInfo.InvariantCulture));
                }
                catch { }
            }
        }
    }

    public void ResetToDefault()
    {
        ScriptOption defaults = new(_lazyFlash);
        using (BeginSharedOptionApply())
        {
            foreach (PropertyInfo pi in GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (!pi.CanWrite || (_scriptRunning && pi.Name == nameof(LagKiller)) || pi.Name is nameof(CanRenderFullQuality) or nameof(StageQuality) or nameof(AcceptACDrops) or nameof(HeadlessMode) or nameof(AntiLag) or nameof(OptionDictionary) or nameof(CustomName) or nameof(CustomGuild) or nameof(NameColor) or nameof(GuildColor) or nameof(RescueAllies) or nameof(AllowThisAccountToRescue) or nameof(RescueDelayMinutes) or nameof(RescueDeathsBeforeCalling) or nameof(RescueCooldownEnabled) or nameof(RescueCooldownMinutes) or nameof(RescueHelperDeathLimit) or nameof(RescueHoldLimitMinutes) or nameof(RescueUseBossLoadout))
                    continue;

                pi.SetValue(this, pi.GetValue(defaults), null);
            }
        }
    }

    private void LoadUserOptionsFromSettings()
    {
        StringCollection? userOptions = _settingsService?.Get<StringCollection>("UserOptions");
        if (userOptions is null)
            return;
        Dictionary<string, string> parsed = new();
        foreach (string? option in userOptions)
        {
            if (string.IsNullOrEmpty(option))
                continue;
            int eq = option.IndexOf('=');
            if (eq <= 0)
                continue;
            string key = option[..eq].Trim();
            string value = option[(eq + 1)..].Trim();
            parsed[key] = value;
        }
        bool removedLegacy = parsed.Remove("HeadlessMode");
        removedLegacy |= parsed.Remove("AntiLag");
        if (removedLegacy)
        {
            StringCollection cleanedOptions = new();
            foreach (var (key, value) in parsed)
                cleanedOptions.Add($"{key}={value}");
            _settingsService?.Set("UserOptions", cleanedOptions);
        }
        _userOptions = parsed;
    }

    private void GetOptions()
    {
        LoadUserOptionsFromSettings();
        if (_userOptions is not null)
            Reset();
    }

    private bool _enableScriptWatchdog = true;
    public bool EnableScriptWatchdog
    {
        get => _enableScriptWatchdog;
        set => SetProperty(ref _enableScriptWatchdog, value);
    }

    private int _scriptWatchdogTimeout = 300;
    public int ScriptWatchdogTimeout
    {
        get => _scriptWatchdogTimeout;
        set => SetProperty(ref _scriptWatchdogTimeout, value);
    }

    private bool _watchdogAutoRestart = true;
    public bool WatchdogAutoRestart
    {
        get => _watchdogAutoRestart;
        set => SetProperty(ref _watchdogAutoRestart, value);
    }

    private Dictionary<string, Func<object>> GenerateDictionary()
    {
        Dictionary<string, Func<object>> dict = new();
        foreach (PropertyInfo pi in GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (pi.Name == nameof(OptionDictionary) || pi.GetGetMethod() == null)
                continue;
            MethodCallExpression methodCall = Expression.Call(Expression.Constant(this), pi.GetGetMethod()!, null);
            UnaryExpression convertedExpression = Expression.Convert(methodCall, typeof(object));
            Func<object> function = Expression.Lambda<Func<object>>(convertedExpression).Compile();
            dict.Add(pi.Name, function);
        }
        return dict;
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        StrongReferenceMessenger.Default.UnregisterAll(this);
        if (_rescueSettings is not null)
            _rescueSettings.Changed -= NotifyRescueSettingsChanged;

        lock (_mapQualityLock)
        {
            try { _mapQualityCts?.Cancel(); } catch (ObjectDisposedException) { }
        }

        lock (_renderLock)
        {
            try { _renderWaitCts?.Cancel(); } catch (ObjectDisposedException) { }
        }

        GC.SuppressFinalize(this);
    }
}
