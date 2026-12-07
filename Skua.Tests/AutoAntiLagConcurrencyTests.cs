using CommunityToolkit.Mvvm.Messaging;
using Skua.Core.Interfaces;
using Skua.Core.Messaging;
using Skua.Core.Models;
using Skua.Core.Scripts;
using System.Collections.Concurrent;
using System.Xml.Linq;
using Xunit;

namespace Skua.Tests;

public sealed class AutoAntiLagConcurrencyTests
{
    [Fact]
    public void HeadlessModeIsStandaloneAndDoesNotMutateAutoHeadless()
    {
        BlockingFlashUtil flash = new();
        using ScriptOption options = new(new Lazy<IFlashUtil>(() => flash), new TestSettingsService());
        IScriptOption scriptOptions = options;

        Assert.True(options.OptionDictionary.ContainsKey(nameof(IScriptOption.HeadlessMode)));
        Assert.True(scriptOptions.AutoHeadless);
        Assert.False(scriptOptions.HeadlessMode);
        Assert.False(options.IsHeadlessNow());

        scriptOptions.HeadlessMode = true;
        Assert.True(scriptOptions.HeadlessMode);
        Assert.True(scriptOptions.AutoHeadless);
        Assert.True(options.IsHeadlessNow());

        options.SetAutoHeadless(true);
        scriptOptions.HeadlessMode = false;
        Assert.False(scriptOptions.HeadlessMode);
        Assert.True(scriptOptions.AutoHeadless);
        Assert.True(options.IsHeadlessNow());
    }

    [Fact]
    public void AntiLagIsStandaloneAndDoesNotMutateAutoAntiLag()
    {
        BlockingFlashUtil flash = new();
        using ScriptOption options = new(new Lazy<IFlashUtil>(() => flash), new TestSettingsService());
        IScriptOption scriptOptions = options;

        Assert.True(options.OptionDictionary.ContainsKey(nameof(IScriptOption.AntiLag)));
        Assert.True(scriptOptions.AutoAntiLag);
        Assert.False(scriptOptions.AntiLag);

        scriptOptions.AutoAntiLag = false;
        scriptOptions.AntiLag = true;
        Assert.True(scriptOptions.AntiLag);
        Assert.False(scriptOptions.AutoAntiLag);
        Assert.True(flash.ApplyPaused.Wait(TimeSpan.FromSeconds(5)));

        flash.ContinueApply.Set();
        scriptOptions.AntiLag = false;
        Assert.False(scriptOptions.AntiLag);
        Assert.False(scriptOptions.AutoAntiLag);
    }

    [Fact]
    public async Task ExcludingFocusedTabLeavesBundleOffAfterInflightEnableCompletes()
    {
        BlockingFlashUtil flash = new();
        using ScriptOption options = new(new Lazy<IFlashUtil>(() => flash), new TestSettingsService());

        options.SetAutoAntiLagContext(isFocusedTab: false, isGridTile: false);
        Assert.True(flash.ApplyPaused.Wait(TimeSpan.FromSeconds(5)));

        options.SetAutoAntiLagContext(isFocusedTab: true, isGridTile: false);
        await Task.Delay(450);
        flash.ContinueApply.Set();

        DateTime deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline &&
               (options.LagKiller || options.DisableFX || options.HidePlayers
                || flash.GetBoolean("litePreference.data.bDisMonAnim")
                || flash.GetBoolean("world.rootClass.crowdOn")))
        {
            await Task.Delay(20);
        }

        Assert.False(options.LagKiller);
        Assert.False(options.DisableFX);
        Assert.False(options.HidePlayers);
        Assert.False(flash.GetBoolean("litePreference.data.bFreezeMons"));
        Assert.False(flash.GetBoolean("litePreference.data.bDisMonAnim"));
        Assert.False(flash.GetBoolean("world.rootClass.crowdOn"));
        Assert.Equal("off", flash.GetString("litePreference.data.sCrowd"));
    }

    [Fact]
    public async Task DisablingAntiLagRestoresAndFlushesPersistedBaselineAcrossRestart()
    {
        TestSettingsService settings = new();
        BlockingFlashUtil flash1 = new();
        flash1.SeedValue("litePreference.data.bFreezeMons", false);
        flash1.SeedValue("litePreference.data.bDisSkillAnim", true);
        flash1.SeedValue("litePreference.data.sCrowd", "off");

        using (ScriptOption options1 = new(new Lazy<IFlashUtil>(() => flash1), settings))
        {
            options1.SetAutoAntiLagContext(isFocusedTab: false, isGridTile: false);
            Assert.True(flash1.ApplyPaused.Wait(TimeSpan.FromSeconds(5)));
            flash1.ContinueApply.Set();

            DateTime deadline1 = DateTime.UtcNow.AddSeconds(5);
            while (DateTime.UtcNow < deadline1 && !flash1.GetBoolean("litePreference.data.bFreezeMons"))
                await Task.Delay(20);
        }

        // Simulate restart where Mugetsu .sol persisted the forced AntiLag state.
        BlockingFlashUtil flash2 = new();
        flash2.SeedValue("litePreference.data.bFreezeMons", true);
        flash2.SeedValue("litePreference.data.bDisSkillAnim", true);
        flash2.SeedValue("litePreference.data.sCrowd", "on");

        using ScriptOption options2 = new(new Lazy<IFlashUtil>(() => flash2), settings);
        options2.SetAutoAntiLagContext(isFocusedTab: false, isGridTile: false);
        Assert.True(flash2.ApplyPaused.Wait(TimeSpan.FromSeconds(5)));
        flash2.ContinueApply.Set();

        options2.AutoAntiLag = false;

        DateTime deadline2 = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline2 && flash2.LiteFlushCount == 0)
            await Task.Delay(20);

        Assert.False(flash2.GetBoolean("litePreference.data.bFreezeMons"));
        Assert.True(flash2.GetBoolean("litePreference.data.bDisSkillAnim"));
        Assert.Equal("off", flash2.GetString("litePreference.data.sCrowd"));
        Assert.True(flash2.LiteFlushCount >= 1);
    }

    [Fact]
    public void DisablingStreamerModeRestoresAndFlushesPersistedBaselineAcrossRestart()
    {
        TestSettingsService settings = new();
        BlockingFlashUtil flash1 = new();
        flash1.SeedValue("litePreference.data.bHidePlayers", false);
        flash1.SeedValue("litePreference.data.bHideNames", true);
        flash1.SeedValue("litePreference.data.dOptions.showShadows", true);

        using (ScriptOption options1 = new(new Lazy<IFlashUtil>(() => flash1), settings))
        {
            options1.StreamerMode = true;
        }

        // Simulate restart where Mugetsu .sol persisted StreamerMode overrides.
        BlockingFlashUtil flash2 = new();
        flash2.SeedValue("litePreference.data.bHidePlayers", true);
        flash2.SeedValue("litePreference.data.bHideNames", true);
        flash2.SeedValue("litePreference.data.dOptions.showShadows", false);

        using ScriptOption options2 = new(new Lazy<IFlashUtil>(() => flash2), settings);
        options2.StreamerMode = false;

        Assert.False(flash2.GetBoolean("litePreference.data.bHidePlayers"));
        Assert.True(flash2.GetBoolean("litePreference.data.bHideNames"));
        Assert.True(flash2.GetBoolean("litePreference.data.dOptions.showShadows"));
        Assert.True(flash2.LiteFlushCount >= 1);
    }

    [Fact]
    public void DisablingDamageNumbersRestoresAndFlushesPersistedBaselineAcrossRestart()
    {
        TestSettingsService settings = new();
        BlockingFlashUtil flash1 = new();
        flash1.SeedValue("litePreference.data.bDisDmgDisplay", false);
        flash1.SeedValue("litePreference.data.bDisDmgStrobe", false);

        using (ScriptOption options1 = new(new Lazy<IFlashUtil>(() => flash1), settings))
        {
            options1.DamageNumbers = false;
            options1.DamageNumbers = true;
            Assert.True(flash1.GetBoolean("litePreference.data.bDisDmgDisplay"));
            Assert.True(flash1.GetBoolean("litePreference.data.bDisDmgStrobe"));
        }

        // Simulate restart where Mugetsu .sol persisted DamageNumbers overrides.
        BlockingFlashUtil flash2 = new();
        flash2.SeedValue("litePreference.data.bDisDmgDisplay", true);
        flash2.SeedValue("litePreference.data.bDisDmgStrobe", true);

        using ScriptOption options2 = new(new Lazy<IFlashUtil>(() => flash2), settings);
        options2.DamageNumbers = false;

        Assert.False(flash2.GetBoolean("litePreference.data.bDisDmgDisplay"));
        Assert.False(flash2.GetBoolean("litePreference.data.bDisDmgStrobe"));
        Assert.True(flash2.LiteFlushCount >= 1);
    }

    private sealed class TestSettingsService : ISettingsService
    {
        private readonly ConcurrentDictionary<string, object?> _store = new();
        public void Set<T>(string key, T value) => _store[key] = value;
        public T? Get<T>(string key) => _store.TryGetValue(key, out object? v) && v is T typed ? typed : default;
        public T Get<T>(string key, T defaultValue) => _store.TryGetValue(key, out object? v) && v is T typed ? typed : defaultValue;
        public void Initialize(AppRole role) { }
        public SharedSettings GetShared() => null!;
        public ClientSettings GetClient() => null!;
        public ManagerSettings GetManager() => null!;
        public void SetApplicationVersion() { }
        public void ReloadSettings() { }
    }

    private sealed class BlockingFlashUtil : IFlashUtil
    {
        private readonly ConcurrentDictionary<string, object> _values = new();
        private int _pauseOnce;

        public ManualResetEventSlim ApplyPaused { get; } = new();
        public ManualResetEventSlim ContinueApply { get; } = new();
        public int LiteFlushCount { get; private set; }
        public bool IsWorldLoaded => true;
        public event FlashCallHandler? FlashCall { add { } remove { } }

        public void SeedValue(string path, object value) => _values[path] = value;

        public bool GetBoolean(string path) =>
            _values.TryGetValue(path, out object? value) && value is true;

        public string? GetString(string path) =>
            _values.TryGetValue(path, out object? value) ? value as string : null;

        public void InitializeFlash() { }
        public void Dispose() { }
        public object FromFlashXml(XElement el) => el;
        public IFlashObject<T> CreateFlashObject<T>(string path) => null!;
        public object? Call(string function, Type type, params object[] args) => null;

        public string? Call(string function, params object[] args)
        {
            if ((function == "callGameFunction0" || function == "callGameFunction")
                && args.Length >= 1 && args[0] is string fn && fn == "litePreference.flush")
            {
                LiteFlushCount++;
                return null;
            }
            if (function == "setGameObject" && args.Length >= 2 && args[0] is string path)
            {
                _values[path] = args[1];
                if (path == "litePreference.data.bFreezeMons" && args[1] is true
                    && Interlocked.Exchange(ref _pauseOnce, 1) == 0)
                {
                    ApplyPaused.Set();
                    ContinueApply.Wait(TimeSpan.FromSeconds(5));
                }
            }
            return function == "getGameObject" && args.Length > 0 && args[0] is string getPath
                && _values.TryGetValue(getPath, out object? value)
                    ? System.Text.Json.JsonSerializer.Serialize(value)
                    : "false";
        }

        public T? Call<T>(string function, params object[] args)
        {
            if (function == "isNull")
                return (T)(object)false;

            if (function == "getGameObject" && args.Length > 0 && args[0] is string path
                && _values.TryGetValue(path, out object? value) && value is T typed)
                return typed;

            return default;
        }

        public bool TryCall<T>(string function, TimeSpan timeout, CancellationToken cancellationToken, out T? result, params object[] args)
        {
            result = default;
            return false;
        }
    }

    [Fact]
    public void ScriptStoppedAndResetToDefaultClearAutoReloginLocally()
    {
        BlockingFlashUtil flash = new();
        using ScriptOption options = new(new Lazy<IFlashUtil>(() => flash), new TestSettingsService());
        options.AutoRelogin = true;
        Assert.True(options.AutoRelogin);

        StrongReferenceMessenger.Default.Send(new ScriptStoppedMessage(), (int)MessageChannels.ScriptStatus);
        Assert.False(options.AutoRelogin);

        options.AutoRelogin = true;
        options.ResetToDefault();
        Assert.False(options.AutoRelogin);
    }
}
