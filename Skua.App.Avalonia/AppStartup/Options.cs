using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.DependencyInjection;
using Skua.App.Avalonia.Services;
using Skua.App.Avalonia.ViewModels.Options;
using Skua.Core.Interfaces;
using Skua.Core.Interfaces.Services;
using Skua.Core.Scripts;
using Skua.Core.Utils;
using Skua.Shared.Avalonia.ViewModels.Options;
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;

namespace Skua.App.Avalonia.AppStartup;

public sealed record AppSettingChangedMessage(string Key, object? Value);

internal class Options
{
    private static readonly Dictionary<string, (string? Label, string Description)> GameOptionTexts = new()
    {
        // Global options (synced across all tabs)
        [nameof(IScriptOption.AutoHeadless)] = ("Auto Headless", "(Global) Master switch. Puts all tabs in headless automatically based on focus, using the exclusions below."),
        [nameof(IScriptOption.AutoHeadlessExcludeFocused)] = ("Exclude focused tab (Headless)", "(Global) Needs Auto Headless. Focusing a tab disables Auto Headless for that tab."),
        [nameof(IScriptOption.AutoHeadlessExcludeGridView)] = ("Exclude Grid View (Headless)", "(Global) Needs Auto Headless. Keeps Grid View tiles out of Auto Headless while the window is focused."),
        [nameof(IScriptOption.AutoAntiLag)] = ("Auto Anti-Lag", "(Global) Master switch. Applies the full Anti-Lag bundle (Lag Killer, disabled animations, hidden monsters, Crowd Mode) across all tabs automatically based on focus, using the exclusions below."),
        [nameof(IScriptOption.AutoAntiLagExcludeFocused)] = ("Exclude focused tab (Anti-Lag)", "(Global) Needs Auto Anti-Lag. Focusing a tab disables Auto Anti-Lag for that tab."),
        [nameof(IScriptOption.AutoAntiLagExcludeGridView)] = ("Exclude Grid View (Anti-Lag)", "(Global) Needs Auto Anti-Lag. Keeps Grid View tiles out of Auto Anti-Lag while the window is focused."),
        [nameof(IScriptOption.AutoMute)] = ("Auto Mute", "(Global) Master switch. Mutes Mugetsu game audio in all tabs automatically based on focus (pauses audio stream and skips sound decoding), using the exclusions below."),
        [nameof(IScriptOption.AutoMuteExcludeFocused)] = ("Exclude focused tab (Mute)", "(Global) Needs Auto Mute. Focusing a tab unmutes game audio for that tab."),
        [nameof(IScriptOption.AutoMuteExcludeGridView)] = ("Exclude Grid View (Mute)", "(Global) Needs Auto Mute. Keeps Grid View tiles unmuted while the window is focused."),
        [nameof(IScriptOption.DamageNumbers)] = (null, "(Global) Show floating damage numbers in combat across all tabs."),
        [nameof(IScriptOption.CompactNumbers)] = (null, "(Global) Format large damage numbers compactly (e.g. 12.5K) across all tabs."),
        [nameof(IScriptOption.UnitFrameHealth)] = (null, "(Global) Show numeric HP/MP values on unit frames across all tabs."),
        [nameof(IScriptOption.MovableTargetFrame)] = (null, "(Global) Allow dragging the native target unit frame and remember its position across all tabs."),
        [nameof(IScriptOption.StreamerMode)] = (null, "(Global) Hide player names, gold, coins, and map info across all tabs for streaming."),
        [nameof(IScriptOption.AcceptACDrops)] = ("Accept AC Drops", "(Global) Automatically accept Adventure Coin (AC) tagged item drops across all tabs."),
        [nameof(IScriptOption.AutoRelogin)] = (null, "(Global) Automatically log back in when disconnected across all tabs."),
        [nameof(IScriptOption.AutoReloginAny)] = (null, "(Global) Allow relogging into any available server if the preferred server is full or offline across all tabs."),
        [nameof(ScriptOption.ReloginFallback)] = (null, "(Global) Fall back to another available server when the preferred server fails across all tabs."),
        [nameof(IScriptOption.RetryRelogin)] = (null, "(Global) Retry failed relogin attempts until Relogin Tries is exhausted across all tabs."),
        [nameof(IScriptOption.SafeRelogin)] = (null, "(Global) Wait longer between relogin attempts to avoid server rate limits across all tabs."),

        // Per-tab Visuals & Performance
        [nameof(IScriptOption.AntiLag)] = ("Anti-Lag", "Enable the full Anti-Lag bundle (Lag Killer, disabled animations, hidden monsters, Crowd Mode) in this tab only, independent of Auto Anti-Lag."),
        [nameof(IScriptOption.HeadlessMode)] = ("Headless Mode", "Disable Flash rendering in this tab only, independent of Auto Headless."),
        [nameof(IScriptOption.LagKiller)] = (null, "Hide map background and foreground layers to reduce rendering load in this tab."),
        [nameof(IScriptOption.HidePlayers)] = (null, "Hide other players and their pets in this tab."),
        [nameof(IScriptOption.OptimizePlayers)] = (null, "Reduce visual detail on other players to improve frame rate in this tab."),
        [nameof(IScriptOption.DisableFX)] = (null, "Disable skill and spell particle effects in this tab."),
        [nameof(IScriptOption.DisableCollisions)] = (null, "Ignore map collision walls so your character can walk freely in this tab."),
        [nameof(IScriptOption.ShowFPS)] = (null, "Show the Flash FPS counter overlay in this tab."),
        [nameof(IScriptOption.SetFPS)] = (null, "Target Flash frame rate (FPS) for this tab when active."),

        // Per-tab Combat & Targeting
        [nameof(IScriptOption.AggroMonsters)] = (null, "Aggro nearby monsters in the current cell in this tab."),
        [nameof(IScriptOption.AggroAllMonsters)] = (null, "Aggro all monsters across the map in this tab."),
        [nameof(IScriptOption.AttackWithoutTarget)] = (null, "Allow skills to fire even when no target is selected in this tab."),
        [nameof(IScriptOption.InfiniteRange)] = (null, "Allow skills and attacks to hit from any distance in this tab."),
        [nameof(IScriptOption.Magnetise)] = (null, "Pull targeted monsters to your character's position in this tab."),
        [nameof(IScriptOption.HuntDelay)] = (null, "Delay in milliseconds between map/cell jumps while hunting in this tab."),
        [nameof(IScriptOption.HuntBuffer)] = (null, "Extra wait buffer in milliseconds after jumping cells while hunting in this tab."),
        [nameof(IScriptOption.RestPackets)] = (null, "Use packet-based resting instead of the rest skill in this tab."),
        [nameof(IScriptOption.SafeTimings)] = (null, "Enforce extra safety delays around game actions in this tab."),

        // Per-tab Drops & Looting
        [nameof(IScriptOption.AcceptAllDrops)] = (null, "Automatically accept all item drops in this tab."),
        [nameof(IScriptOption.RejectAllDrops)] = (null, "Automatically reject all item drops in this tab."),
        [nameof(IScriptOption.RejectNonACDrops)] = (null, "Automatically reject non-AC item drops in this tab."),
        [nameof(IScriptOption.PickupACDropsAndSendToBank)] = (null, "Pick up AC drops and move them to the bank automatically when safe in this tab."),
        [nameof(IScriptOption.IgnoreScriptRejectElse)] = (null, "Do not automatically reject unlisted drops when whitelist pickup is active in this tab."),

        // Per-tab Relogin & Network
        [nameof(IScriptOption.ReloginTries)] = (null, "Maximum number of consecutive relogin attempts before giving up in this tab."),
        [nameof(IScriptOption.LoginTimeout)] = (null, "Timeout in milliseconds to wait for login and world load in this tab."),

        // Per-tab Watchdog
        [nameof(IScriptOption.EnableScriptWatchdog)] = (null, "Monitor running scripts for stalls and trigger tiered recovery in this tab."),
        [nameof(IScriptOption.ScriptWatchdogTimeout)] = (null, "Seconds without script progress before Tier 1 watchdog rescue runs in this tab."),
        [nameof(IScriptOption.WatchdogAutoRestart)] = (null, "Automatically restart the script if Tier 3 watchdog recovery is reached in this tab."),

        // Per-tab Gameplay & Character
        [nameof(IScriptOption.ActionDelay)] = (null, "Default delay in milliseconds between game actions in this tab."),
        [nameof(IScriptOption.DisableDeathAds)] = (null, "Suppress death/resurrection ad popups in this tab."),
        [nameof(IScriptOption.JoinMapTries)] = (null, "Maximum attempts to join a map before failing in this tab."),
        [nameof(IScriptOption.LoadTimeout)] = (null, "Timeout in milliseconds to wait for map/shop/quest loads in this tab."),
        [nameof(IScriptOption.MaximumTries)] = (null, "Default maximum retry count for script actions in this tab."),
        [nameof(IScriptOption.PrivateNumber)] = (null, "Room number used when Private Rooms is enabled in this tab."),
        [nameof(IScriptOption.PrivateRooms)] = (null, "Join private numbered rooms by default in this tab."),
        [nameof(IScriptOption.QuestAcceptAndCompleteTries)] = (null, "Maximum attempts when accepting or turning in quests in this tab."),
        [nameof(IScriptOption.SkipCutscenes)] = (null, "Automatically skip in-game cutscenes in this tab."),
        [nameof(IScriptOption.StreamerName)] = (null, "Custom display name used when Streamer Mode is enabled."),
        [nameof(IScriptOption.WalkSpeed)] = (null, "Character movement speed in this tab.")
    };

    internal static GameOptionsViewModel CreateGameOptions(IServiceProvider s)
    {
        IScriptOption scriptOpt = s.GetService<IScriptOption>()!;
        LocalOptionSource local = new(scriptOpt);
        return new GameOptionsViewModel(
            source => BuildGameOptions(s, source),
            local,
            s.GetRequiredService<IScriptServers>(),
            scriptOpt,
            s.GetRequiredService<IDialogService>(),
            s.GetRequiredService<IScriptPlayer>());
    }

    private static List<DisplayOptionItemViewModelBase> BuildGameOptions(IServiceProvider s, OptionSource source)
    {
        List<DisplayOptionItemViewModelBase> options = new();
        if (source.IsLocal)
        {
            IFlashUtil flash = s.GetRequiredService<IFlashUtil>();
            IScriptMap map = s.GetRequiredService<IScriptMap>();
            options.Add(new CommandOptionItemViewModel<bool>("Upgrade Name Colour", "Preview Upgrade (member) blue name colour on your character in this tab.", "1", new RelayCommand<bool>(b => flash.SetGameObject("world.myAvatar.pMC.pname.ti.textColor", b ? 0x8CD5FF : 0xFFFFFF))));
            options.Add(new CommandOptionItemViewModel<bool>("Staff Name Colour", "Preview AE Staff gold name colour on your character in this tab.", "1", new RelayCommand<bool>(b => flash.SetGameObject("world.myAvatar.pMC.pname.ti.textColor", b ? 0xFECB38 : 0xFFFFFF))));
            options.Add(new CommandOptionItemViewModel<IRelayCommand>("Reload Map", "Reload the current map in this tab.", "4", new RelayCommand(map.Reload)) { ActionText = "Reload" });
        }

        foreach ((string name, Type type) in source.Properties)
        {
            if (name is nameof(ScriptOption.RescueDelayMinutes) or nameof(ScriptOption.RescueDeathsBeforeCalling) or nameof(ScriptOption.RescueCooldownEnabled) or nameof(ScriptOption.RescueCooldownMinutes) or nameof(ScriptOption.RescueHelperDeathLimit) or nameof(ScriptOption.RescueHoldLimitMinutes) or nameof(ScriptOption.RescueUseBossLoadout) or nameof(IScriptOption.OptionDictionary) or nameof(ObservableRecipient.IsActive) or nameof(IScriptOption.GuildColor) or nameof(IScriptOption.NameColor) or "IsIpcMessageProcessing" or nameof(IScriptOption.ReloginTryDelay) or nameof(IScriptOption.UseFunctionBasedSkills) or nameof(IScriptOption.ReloginServer) or nameof(IScriptOption.StageQuality) or nameof(IScriptOption.CanRenderFullQuality) or nameof(IScriptOption.AutoCrowdMode))
                continue;
            string binding = name;
            string label = GameOptionTexts.TryGetValue(binding, out (string? Label, string Description) text) && text.Label is not null
                ? text.Label
                : Label(s, binding);
            string description = GameOptionTexts.TryGetValue(binding, out text) ? text.Description : label;

            if (type == typeof(bool))
                options.Add(new BindingOptionItemViewModel<bool, OptionSource>(label, description, "1", binding, source, new RelayCommand<bool>(b => source.Set(binding, b))));
            else if (type == typeof(string))
                options.Add(new BindingOptionItemViewModel<string, OptionSource>(label, description, "2", binding, source, new RelayCommand<string>(value => source.Set(binding, value))));
            else if (type == typeof(int))
            {
                string? suffixText = binding == nameof(IScriptOption.SetFPS) ? "FPS" : binding == nameof(IScriptOption.ScriptWatchdogTimeout) ? "s" : null;
                options.Add(new BindingOptionItemViewModel<int, OptionSource>(label, description, "3", binding, source, new RelayCommand<string>(value =>
                {
                    if (!int.TryParse(value, out int result))
                        return;
                    source.Set(binding, result);
                })) { SuffixText = suffixText });
            }
        }

        return options;

        static string Label(IServiceProvider s, string binding) => binding == nameof(IScriptOption.AcceptACDrops) ? "Accept AC Drops" : s.GetRequiredService<IDecamelizer>().Decamelize(binding, null);
    }

    internal static ApplicationOptionsViewModel CreateAppOptions(IServiceProvider s)
    {
        ISettingsService settings = s.GetRequiredService<ISettingsService>();
        MugetsuConfigStore mugetsuStore = new();
        List<DisplayOptionItemViewModelBase> appOptions = new()
        {
            CreateSettingOptionItem<bool>("Show Character Name on Tabs", "Display each tab's logged-in character name instead of Tab 1, Tab 2, ... (hidden automatically when Streamer Mode is on)", "ShowCharNameOnTabs", true),
            CreateSettingOptionItem<bool>("Show Character Name in Detached Title", "Display the logged-in character name next to BonxieMux in detached client window title bars (hidden automatically when Streamer Mode is on)", "ShowCharNameInDetachedTitle"),
            CreateSettingOptionItem<bool>("Prevent System Sleep", "Keep the PC awake while BonxieMux is running so active connections do not drop (your monitor can still turn off)", "PreventSystemSleep", true),
            CreateSettingOptionItem<bool>("Save Logs to File", "Append Script and Debug logs to BonxieMux's logs folder in the background", "SaveLogsToFile"),
            CreateSettingOptionItem<bool>("Auto Update Scripts", "Whether to auto update scripts when launching the Manager or the game client (the client asks first when this is off), needs \"Check for Scripts Updates\" to be true", "AutoUpdateBotScripts"),
            CreateSettingOptionItem<bool>("Check for Script Updates", "Whether to check for scripts updates when launching the Manager or the game client", "CheckBotScriptsUpdates"),
            CreateSettingOptionItem<bool>("Auto Update AdvanceSkill Sets", "Whether to auto update advance skill sets when launching the Manager, needs \"Check for AdvanceSkill Sets updates\" to be true", "AutoUpdateAdvanceSkillSetsUpdates"),
            CreateSettingOptionItem<bool>("Check for AdvanceSkill Sets Updates", "Whether to check for scripts updates when launching the Manager", "CheckAdvanceSkillSetsUpdates"),
            CreateSettingOptionItem<bool>("Auto Update Junk Items", "Whether to auto update junk items when launching the Manager, needs \"Check for Junk Items Updates\" to be true", "AutoUpdateJunkItems"),
            CreateSettingOptionItem<bool>("Check for Junk Items Updates", "Whether to check for junk items updates when launching the Manager", "CheckJunkItemsUpdates"),
            new CommandOptionItemViewModel<int>("* Client Animation Frame-rate", "Client side animation frame-rate setting", "ClientAnim", "FPS", new RelayCommand<string>(value =>
            {
                if (!int.TryParse(value, out int result) || result < 1)
                    return;
                settings.Set("AnimationFrameRate", result);
            }), settings.Get<int>("AnimationFrameRate")),
            new CommandOptionItemViewModel<int>("Relogin Try Delay", "Delay in milliseconds between login attempts when disconnected", "ReloginTryDelay", "ms", new RelayCommand<string>(value =>
            {
                if (!int.TryParse(value, out int result) || result < 0)
                    return;
                settings.Set("ReloginTryDelay", result);
            }), settings.Get<int>("ReloginTryDelay")),
            CreateSettingOptionItem<bool>("Relogin Watchdog", "Watch for unexpected disconnections, even with no script running, and relog when Auto Relogin (Game Options) is on. Off leaves relogs to kicks and server logouts", "ReloginWatchdog"),
            new CommandOptionItemViewModel<IRelayCommand>("Clear Flash Cache", "ClearFlashCache", new RelayCommand(() =>
            {
                string ruffleCache = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cache", "ruffle");
                string ruffleSharedObjects = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ruffle", "shared_objects");

                if (Directory.Exists(ruffleCache))
                    Directory.Delete(ruffleCache, true);
                if (Directory.Exists(ruffleSharedObjects))
                    Directory.Delete(ruffleSharedObjects, true);
            }))
        };

        bool syncingMugetsu = false;

        var perfChoice = new CBOChoiceOptionItemViewModel(
            "Performance Mode",
            "Fewer pixels: faster on weak graphics (Off, Balanced 75%, Fast 50%). Applies immediately to all tabs.",
            "MugetsuPerformanceMode",
            new List<string> { "Off", "Balanced", "Fast" },
            mugetsuStore.ReadPerformanceIndex());
        perfChoice.PropertyChanged += (_, e) =>
        {
            if (syncingMugetsu || e.PropertyName != nameof(DisplayOptionItemViewModelBase.Value))
                return;
            string val = mugetsuStore.WritePerformanceMode(Convert.ToInt32(perfChoice.Value));
            Views.MainWindow.BroadcastMugetsuSetting("performance", val);
        };
        appOptions.Add(perfChoice);

        var graphicsChoice = new CBOChoiceOptionItemViewModel(
            "* Graphics API",
            "Graphics backend for Mugetsu (Auto, Vulkan, OpenGL). Requires tab restart to take effect.",
            "GraphicsApi",
            new List<string> { "Auto", "Vulkan", "OpenGL" },
            mugetsuStore.ReadGraphicsApiIndex());
        graphicsChoice.PropertyChanged += (_, e) =>
        {
            if (syncingMugetsu || e.PropertyName != nameof(DisplayOptionItemViewModelBase.Value))
                return;
            mugetsuStore.WriteGraphicsApi(Convert.ToInt32(graphicsChoice.Value));
        };
        appOptions.Add(graphicsChoice);

        var interpOption = new CommandOptionItemViewModel<bool>(
            "* Frame Interpolation",
            "Smoother motion, best on strong PCs. Applies to all tabs; enabling requires tab restart if Mugetsu started without it.",
            "MugetsuFrameInterpolation",
            (IRelayCommand)new RelayCommand<bool>(on =>
            {
                if (syncingMugetsu)
                    return;
                mugetsuStore.WriteFrameInterpolation(on);
                Views.MainWindow.BroadcastMugetsuSetting("interpolation", on ? "true" : "false");
            }),
            mugetsuStore.ReadFrameInterpolation());
        appOptions.Add(interpOption);

        var pacingChoice = new CBOChoiceOptionItemViewModel(
            "Frame Pacing",
            "V-sync or Uncapped (for G-Sync / FreeSync when Frame Interpolation is on). Applies immediately to all tabs.",
            "MugetsuFramePacing",
            new List<string> { "V-sync", "Uncapped" },
            mugetsuStore.ReadFramePacingIndex());
        pacingChoice.PropertyChanged += (_, e) =>
        {
            if (syncingMugetsu || e.PropertyName != nameof(DisplayOptionItemViewModelBase.Value))
                return;
            bool on = pacingChoice.Value is 1;
            mugetsuStore.WriteFramePacing(on);
            Views.MainWindow.BroadcastMugetsuSetting("uncapped", on ? "true" : "false");
        };
        appOptions.Add(pacingChoice);

        var fpsLimitChoice = new CBOChoiceOptionItemViewModel(
            "FPS Limit",
            "Caps uncapped interpolated frames (Off, Screen refresh rate, or fixed FPS). Applies immediately to all tabs.",
            "MugetsuFpsLimit",
            new List<string> { "Off", "Screen", "60", "120", "144", "165", "240", "360" },
            mugetsuStore.ReadFpsLimitIndex());
        fpsLimitChoice.PropertyChanged += (_, e) =>
        {
            if (syncingMugetsu || e.PropertyName != nameof(DisplayOptionItemViewModelBase.Value))
                return;
            string val = mugetsuStore.WriteFpsLimit(Convert.ToInt32(fpsLimitChoice.Value));
            Views.MainWindow.BroadcastMugetsuSetting("fps_limit", val);
        };
        appOptions.Add(fpsLimitChoice);

        var memLimitChoice = new CBOChoiceOptionItemViewModel(
            "Memory Limit",
            "Mugetsu tries to stay under this limit by trimming unused shapes, textures, and heap pages. Applies immediately to all tabs.",
            "MugetsuMemoryLimitMb",
            new List<string> { "Off", "1 GB", "2 GB", "3 GB", "4 GB" },
            mugetsuStore.ReadMemoryLimitIndex());
        memLimitChoice.PropertyChanged += (_, e) =>
        {
            if (syncingMugetsu || e.PropertyName != nameof(DisplayOptionItemViewModelBase.Value))
                return;
            string mb = mugetsuStore.WriteMemoryLimit(Convert.ToInt32(memLimitChoice.Value));
            Views.MainWindow.BroadcastMugetsuSetting("memory_limit", mb);
        };
        appOptions.Add(memLimitChoice);

        appOptions.Add(new CommandOptionItemViewModel<IRelayCommand>(
            "Free Memory Now",
            "Lets go of what the game is not using across all tabs.",
            "MugetsuFreeMemoryNow",
            new RelayCommand(() => Views.MainWindow.BroadcastMugetsuSetting("free_memory", "1"))));

        var showFpsOption = new CommandOptionItemViewModel<bool>(
            "Show FPS",
            "Show Mugetsu's corner FPS counter overlay. Applies immediately to all tabs.",
            "MugetsuShowFps",
            (IRelayCommand)new RelayCommand<bool>(on =>
            {
                if (syncingMugetsu)
                    return;
                mugetsuStore.WriteShowFps(on);
                Views.MainWindow.BroadcastMugetsuSetting("show_fps", on ? "true" : "false");
            }),
            mugetsuStore.ReadShowFps());
        appOptions.Add(showFpsOption);

        void RefreshMugetsuFromDisk()
        {
            syncingMugetsu = true;
            try
            {
                perfChoice.Value = mugetsuStore.ReadPerformanceIndex();
                graphicsChoice.Value = mugetsuStore.ReadGraphicsApiIndex();
                interpOption.Value = mugetsuStore.ReadFrameInterpolation();
                pacingChoice.Value = mugetsuStore.ReadFramePacingIndex();
                fpsLimitChoice.Value = mugetsuStore.ReadFpsLimitIndex();
                memLimitChoice.Value = mugetsuStore.ReadMemoryLimitIndex();
                showFpsOption.Value = mugetsuStore.ReadShowFps();
            }
            finally
            {
                syncingMugetsu = false;
            }
        }

        return new ApplicationOptionsViewModel(appOptions, RefreshMugetsuFromDisk);

        RelayCommand<T> CreateSettingCommand<T>(string key) => new(b =>
        {
            settings.Set(key, b);
            StrongReferenceMessenger.Default.Send(new AppSettingChangedMessage(key, b));
        });
        CommandOptionItemViewModel<T> CreateSettingOptionItem<T>(string content, string description, string key, T defaultValue = default!) => new(content, description, key, (IRelayCommand)CreateSettingCommand<T>(key), settings.Get(key, defaultValue));
    }
}
