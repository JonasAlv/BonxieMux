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
    private static readonly Dictionary<string, (string Label, string Description)> HeadlessTexts = new()
    {
        [nameof(IScriptOption.HeadlessMode)] = ("Headless Mode", "Manual. Hides this client's game and suspends GPU rendering while keeping game/script ticks at full speed until you turn it off. Automatic headless never turns it off."),
        [nameof(IScriptOption.AutoHeadless)] = ("Auto Headless", "Master switch. Puts all tabs in headless automatically based on focus, using the exclusions below."),
        [nameof(IScriptOption.AutoHeadlessExcludeFocused)] = ("Exclude focused tab", "Needs Auto Headless. Focusing a tab disables Auto Headless for that tab."),
        [nameof(IScriptOption.AutoHeadlessExcludeGridView)] = ("Exclude Grid View", "Needs Auto Headless. Keeps Grid View tiles out of Auto Headless while the window is focused."),
        [nameof(IScriptOption.AntiLag)] = ("Anti-Lag", "Manual. Applies the full Anti-Lag bundle (Lag Killer, disabled animations, hidden monsters, Crowd Mode) across all tabs until you turn it off."),
        [nameof(IScriptOption.AutoAntiLag)] = ("Auto Anti-Lag", "Master switch. Applies Anti-Lag to all tabs automatically based on focus, using the exclusions below."),
        [nameof(IScriptOption.AutoAntiLagExcludeFocused)] = ("Exclude focused tab", "Needs Auto Anti-Lag. Focusing a tab disables Auto Anti-Lag for that tab."),
        [nameof(IScriptOption.AutoAntiLagExcludeGridView)] = ("Exclude Grid View", "Needs Auto Anti-Lag. Keeps Grid View tiles out of Auto Anti-Lag while the window is focused."),
        [nameof(IScriptOption.AutoMute)] = ("Auto Mute", "Master switch. Mutes Mugetsu game audio in all tabs automatically based on focus (pauses audio stream and skips sound decoding), using the exclusions below."),
        [nameof(IScriptOption.AutoMuteExcludeFocused)] = ("Exclude focused tab", "Needs Auto Mute. Focusing a tab unmutes game audio for that tab."),
        [nameof(IScriptOption.AutoMuteExcludeGridView)] = ("Exclude Grid View", "Needs Auto Mute. Keeps Grid View tiles unmuted while the window is focused.")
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
            options.Add(new CommandOptionItemViewModel<bool>("Upgrade Name Colour", "1", new RelayCommand<bool>(b => flash.SetGameObject("world.myAvatar.pMC.pname.ti.textColor", b ? 0x8CD5FF : 0xFFFFFF))));
            options.Add(new CommandOptionItemViewModel<bool>("Staff Name Colour", "1", new RelayCommand<bool>(b => flash.SetGameObject("world.myAvatar.pMC.pname.ti.textColor", b ? 0xFECB38 : 0xFFFFFF))));
            options.Add(new CommandOptionItemViewModel<IRelayCommand>("Reload Map", "4", new RelayCommand(map.Reload)) { ActionText = "Reload" });
        }

        foreach ((string name, Type type) in source.Properties)
        {
            if (name is nameof(ScriptOption.RescueDelayMinutes) or nameof(ScriptOption.RescueDeathsBeforeCalling) or nameof(ScriptOption.RescueCooldownEnabled) or nameof(ScriptOption.RescueCooldownMinutes) or nameof(ScriptOption.RescueHelperDeathLimit) or nameof(ScriptOption.RescueHoldLimitMinutes) or nameof(ScriptOption.RescueUseBossLoadout) or nameof(IScriptOption.OptionDictionary) or nameof(ObservableRecipient.IsActive) or nameof(IScriptOption.GuildColor) or nameof(IScriptOption.NameColor) or "IsIpcMessageProcessing" or nameof(IScriptOption.ReloginTryDelay) or nameof(IScriptOption.UseFunctionBasedSkills) or nameof(IScriptOption.ReloginServer) or nameof(IScriptOption.StageQuality) or nameof(IScriptOption.CanRenderFullQuality) or nameof(IScriptOption.AutoCrowdMode))
                continue;
            string binding = name;
            if (HeadlessTexts.TryGetValue(binding, out (string Label, string Description) headless))
            {
                options.Add(new BindingOptionItemViewModel<bool, OptionSource>(headless.Label, headless.Description, "1", binding, source, new RelayCommand<bool>(b => source.Set(binding, b))));
                continue;
            }
            if (type == typeof(bool))
                options.Add(new BindingOptionItemViewModel<bool, OptionSource>(Label(s, binding), "1", binding, source, new RelayCommand<bool>(b => source.Set(binding, b))));
            else if (type == typeof(string))
                options.Add(new BindingOptionItemViewModel<string, OptionSource>(Label(s, binding), "2", binding, source, new RelayCommand<string>(value => source.Set(binding, value))));
            else if (type == typeof(int))
            {
                string? suffixText = binding == nameof(IScriptOption.SetFPS) ? "FPS" : binding == nameof(IScriptOption.ScriptWatchdogTimeout) ? "s" : null;
                options.Add(new BindingOptionItemViewModel<int, OptionSource>(Label(s, binding), "3", binding, source, new RelayCommand<string>(value =>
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
