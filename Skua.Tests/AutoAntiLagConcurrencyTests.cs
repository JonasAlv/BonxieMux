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
    public void LegacyHeadlessModeAliasesAutoHeadless()
    {
        BlockingFlashUtil flash = new();
        using ScriptOption options = new(new Lazy<IFlashUtil>(() => flash), new TestSettingsService());
        IScriptOption scriptOptions = options;

        Assert.True(options.OptionDictionary.ContainsKey(nameof(IScriptOption.HeadlessMode)));
        Assert.Equal(scriptOptions.AutoHeadless, scriptOptions.HeadlessMode);

        scriptOptions.HeadlessMode = false;
        Assert.False(scriptOptions.AutoHeadless);

        scriptOptions.HeadlessMode = true;
        Assert.True(scriptOptions.AutoHeadless);
    }

    [Fact]
    public void LegacyAntiLagAliasesAutoAntiLag()
    {
        BlockingFlashUtil flash = new();
        using ScriptOption options = new(new Lazy<IFlashUtil>(() => flash), new TestSettingsService());
        IScriptOption scriptOptions = options;

        Assert.True(options.OptionDictionary.ContainsKey(nameof(IScriptOption.AntiLag)));
        Assert.Equal(scriptOptions.AutoAntiLag, scriptOptions.AntiLag);

        scriptOptions.AntiLag = false;
        Assert.False(scriptOptions.AutoAntiLag);

        scriptOptions.AntiLag = true;
        Assert.True(scriptOptions.AutoAntiLag);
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

    private sealed class TestSettingsService : ISettingsService
    {
        public void Set<T>(string key, T value) { }
        public T? Get<T>(string key) => default;
        public T Get<T>(string key, T defaultValue) => defaultValue;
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
        public bool IsWorldLoaded => true;
        public event FlashCallHandler? FlashCall { add { } remove { } }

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
