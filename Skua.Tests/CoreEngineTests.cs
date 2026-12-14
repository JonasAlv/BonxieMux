using Skua.Core;
using Skua.Core.GameProxy;
using Skua.Core.Interfaces;
using Skua.Core.Models.Diagnostics;
using Skua.Core.Plugins;
using Skua.Core.Scripts;
using Skua.Core.Services;
using Skua.Core.Threading;
using WatchDog.Shared;
using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Skua.Tests;

public sealed class CoreEngineTests
{
    [Fact]
    public async Task GameStateChannelConcurrentPublishAndDisposeDoesNotThrow()
    {
        for (int i = 0; i < 200; i++)
        {
            using var channel = new GameStateChannel(_ => { });
            channel.Start();

            using var barrier = new System.Threading.ManualResetEventSlim(false);
            Task pubTask = Task.Run(async () =>
            {
                barrier.Wait();
                for (int j = 0; j < 20; j++)
                {
                    channel.Publish(new GameStateChange { Category = GameStateCategories.MapChanged });
                    await channel.PublishAsync(new GameStateChange { Category = GameStateCategories.CombatStart });
                }
            });

            Task stopTask = Task.Run(async () =>
            {
                barrier.Wait();
                await channel.StopAsync();
                channel.Dispose();
            });

            barrier.Set();
            await Task.WhenAll(pubTask, stopTask);
        }
    }

    [Fact]
    public void SyncBuiltInPluginsUpdatesByHashPrunesRemovedBuiltInsAndPreservesUserPlugins()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"skua-plugin-sync-{Guid.NewGuid():N}");
        string localDir = Path.Combine(tempRoot, "builtin");
        string userDir = Path.Combine(tempRoot, "user");
        string optionsDir = Path.Combine(userDir, "options");
        Directory.CreateDirectory(localDir);
        Directory.CreateDirectory(optionsDir);

        try
        {
            string localButler = Path.Combine(localDir, "ButlerV5.dll");
            string localPerf = Path.Combine(localDir, "Skua.Plugin.PerfRecorder.dll");
            string userThirdParty = Path.Combine(userDir, "CustomUserPlugin.dll");
            string userCfg = Path.Combine(optionsDir, "CustomUserPlugin.cfg");

            File.WriteAllText(localButler, "butler-v1");
            File.WriteAllText(localPerf, "perf-v1");
            File.WriteAllText(userThirdParty, "user-plugin");
            File.WriteAllText(userCfg, "setting=1");

            // Release 1 sync: copies both built-ins into per-plugin folders and records manifest
            PluginManager.SyncBuiltInPlugins(localDir, userDir);
            string butlerDest = Path.Combine(userDir, "butlerv5", "ButlerV5.dll");
            string perfDest = Path.Combine(userDir, "perfrecorder", "Skua.Plugin.PerfRecorder.dll");
            Assert.Equal("butler-v1", File.ReadAllText(butlerDest));
            Assert.True(File.Exists(perfDest));

            // Release 2: update ButlerV5 content with an OLDER mtime, and remove PerfRecorder
            File.WriteAllText(localButler, "butler-v2-updated");
            File.SetLastWriteTimeUtc(localButler, new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            File.SetLastWriteTimeUtc(butlerDest, new DateTime(2026, 12, 4, 0, 0, 0, DateTimeKind.Utc));
            File.Delete(localPerf);

            PluginManager.SyncBuiltInPlugins(localDir, userDir);

            Assert.Equal("butler-v2-updated", File.ReadAllText(butlerDest));
            Assert.False(File.Exists(perfDest));
            Assert.Equal("user-plugin", File.ReadAllText(userThirdParty));
            Assert.Equal("setting=1", File.ReadAllText(userCfg));
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    [Fact]
    public void CompilerRegisterLoadedUsesWeakReference()
    {
        string key = $"weak-test-{Guid.NewGuid():N}.dll";
        static WeakReference LoadInCollectibleContext(string path)
        {
            var alc = new ScriptLoadContext();
            Assembly asm = typeof(CoreEngineTests).Assembly;
            // Use the test assembly's bytes to load a collectible copy in alc.
            using FileStream fs = File.OpenRead(asm.Location);
            Assembly loaded = alc.LoadFromStream(fs);
            Compiler.RegisterLoaded(path, loaded);
            Assert.True(Compiler.IsLoaded(path));
            alc.Unload();
            return new WeakReference(alc, trackResurrection: true);
        }

        WeakReference alcRef = LoadInCollectibleContext(key);
        for (int i = 0; i < 10 && alcRef.IsAlive; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }

        Compiler.ClearSessionRegistries();
        Assert.False(alcRef.IsAlive);
    }

    [Fact]
    public void PluginManagerAcquireSyncLockThrowsTimeoutExceptionWhenContested()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"skua-sync-lock-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        string lockPath = Path.Combine(tempRoot, ".sync.lock");
        try
        {
            using var held = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            Assert.Throws<TimeoutException>(() => PluginManager.AcquireSyncLock(lockPath, TimeSpan.FromMilliseconds(100)));
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    [Fact]
    public void CaptureProxyPackAndTryUnpackRoundTripsCompressedEnvelope()
    {
        const string payload = "%xt%zm%1%test%payload%";
        string encoded = Encoding.ASCII.GetString(CaptureProxy.Pack(payload));
        Assert.StartsWith("Z", encoded);
        Assert.True(CaptureProxy.TryUnpack(encoded, out string decoded));
        Assert.Equal(payload, decoded);

        Assert.False(CaptureProxy.TryUnpack("Zshort", out string unchanged));
        Assert.Equal("Zshort", unchanged);
    }

    [Fact]
    public async Task GameStateChannelConcurrentStartAndDisposeDoesNotThrow()
    {
        for (int i = 0; i < 100; i++)
        {
            using var channel = new GameStateChannel(_ => { });
            using var barrier = new ManualResetEventSlim(false);
            Task t1 = Task.Run(() => { barrier.Wait(); channel.Start(); });
            Task t2 = Task.Run(() => { barrier.Wait(); channel.Start(); });
            Task t3 = Task.Run(async () => { barrier.Wait(); await channel.StopAsync(); channel.Dispose(); });
            barrier.Set();
            await Task.WhenAll(t1, t2, t3);
        }
    }

    [Fact]
    public void CaptureProxyStartAndStopRecordsNonNegativeActiveStreams()
    {
        var diagnostics = new RecordingDiagnosticsService();
        var proxy = new CaptureProxy(diagnostics)
        {
            Destination = new IPEndPoint(IPAddress.Loopback, 0)
        };
        proxy.Start();
        proxy.Stop();
        Assert.True(diagnostics.Events.TryGetValue("ActiveStreams", out double activeStreams));
        Assert.True(activeStreams >= 0);
    }

    private sealed class RecordingDiagnosticsService : IDiagnosticsService
    {
        public Dictionary<string, double> Events { get; } = new(StringComparer.Ordinal);
        public bool Enabled => true;
        public DiagnosticSnapshot? LatestSnapshot => null;
        public void Start() { }
        public void SetEnabled(bool enabled) { }
        public void RecordEvent(string category, string name, double? value = null, string? unit = null, string? correlationId = null)
        {
            if (value.HasValue)
                Events[name] = value.Value;
        }
        public IDiagnosticActivity BeginActivity(string category, string name, string? correlationId = null) => NullDiagnosticActivity.Instance;
        public IReadOnlyList<DiagnosticSnapshot> GetRecentSnapshots() => Array.Empty<DiagnosticSnapshot>();
        public IReadOnlyList<DiagnosticEvent> GetRecentEvents() => Array.Empty<DiagnosticEvent>();
        public Task ExportAsync(string path, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class NullDiagnosticActivity : IDiagnosticActivity
    {
        public static readonly NullDiagnosticActivity Instance = new();
        public void Dispose() { }
    }

    [Fact]
    public void RescueAccountHubConsumeManualHelpRequestIsAtomic()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"skua-rescue-hub-{Guid.NewGuid():N}");
        string? previousRoot = Environment.GetEnvironmentVariable("WATCHDOG_ACCOUNT_HUB_ROOT");
        Environment.SetEnvironmentVariable("WATCHDOG_ACCOUNT_HUB_ROOT", tempRoot);
        try
        {
            string account = $"test-acct-{Guid.NewGuid():N}";
            var status = new RescueStatusSnapshot(DateTime.UtcNow, true, true, 0, 0, 1, 2, false, true, false, string.Empty, string.Empty, string.Empty, Array.Empty<int>());
            RescueAccountHub.Publish(account, "Artix", "battleon", "Enter", status);

            string result = RescueAccountHub.RequestManualHelp(account);
            Assert.Contains("Manual help request sent", result);
            Assert.True(RescueAccountHub.ConsumeManualHelpRequest(account));
            Assert.False(RescueAccountHub.ConsumeManualHelpRequest(account));
        }
        finally
        {
            Environment.SetEnvironmentVariable("WATCHDOG_ACCOUNT_HUB_ROOT", previousRoot);
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task AuraMonitorServiceConcurrentEnsureStartStopAndDisposeDoesNotThrow()
    {
        var selfAuras = NoopProxy<IScriptSelfAuras>.Create();
        var targetAuras = NoopProxy<IScriptTargetAuras>.Create();
        for (int i = 0; i < 50; i++)
        {
            using var service = new AuraMonitorService(selfAuras, targetAuras);
            using var barrier = new ManualResetEventSlim(false);
            Task t1 = Task.Run(() => { barrier.Wait(); service.StartMonitoring(10); });
            Task t2 = Task.Run(() => { barrier.Wait(); service.EnsureMonitoring(10); });
            Task t3 = Task.Run(() => { barrier.Wait(); service.Dispose(); });
            barrier.Set();
            await Task.WhenAll(t1, t2, t3);
        }
    }

    [Fact]
    public async Task ScriptWatchdogServiceConcurrentStartStopDisposeDoesNotDeadlock()
    {
        var logger = NoopProxy<ILogService>.Create();
        var diagnostics = new RecordingDiagnosticsService();
        for (int i = 0; i < 50; i++)
        {
            using var watchdog = new ScriptWatchdogService(
                new Lazy<IScriptManager>(NoopProxy<IScriptManager>.Create),
                new Lazy<IScriptOption>(NoopProxy<IScriptOption>.Create),
                new Lazy<IScriptPlayer>(NoopProxy<IScriptPlayer>.Create),
                new Lazy<IScriptCombat>(NoopProxy<IScriptCombat>.Create),
                new Lazy<IScriptMap>(NoopProxy<IScriptMap>.Create),
                new Lazy<IScriptServers>(NoopProxy<IScriptServers>.Create),
                new Lazy<IFlashUtil>(NoopProxy<IFlashUtil>.Create),
                logger,
                diagnostics);
            using var barrier = new ManualResetEventSlim(false);
            Task t1 = Task.Run(() => { barrier.Wait(); watchdog.Start(); });
            Task t2 = Task.Run(() => { barrier.Wait(); watchdog.Stop(); });
            Task t3 = Task.Run(() => { barrier.Wait(); watchdog.Dispose(); });
            barrier.Set();
            await Task.WhenAll(t1, t2, t3);
        }
    }

    public class NoopProxy<T> : DispatchProxy where T : class
    {
        public static T Create() => Create<T, NoopProxy<T>>();

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            Type? returnType = targetMethod?.ReturnType;
            if (returnType is null || returnType == typeof(void))
                return null;
            return returnType.IsValueType ? Activator.CreateInstance(returnType) : null;
        }
    }

    [Fact]
    public async Task ConcurrentScriptExecutorFastCompletionAndDisposeDoesNotThrow()
    {
        using var executor = new ConcurrentScriptExecutor(2);
        ScriptExecutionContext ctx = await executor.StartScriptAsync("fast", _ => Task.CompletedTask);
        await ctx.WaitForCompletionAsync();
        Assert.False(ctx.CancellationToken.IsCancellationRequested);

        for (int i = 0; i < 20; i++)
        {
            using var raceExec = new ConcurrentScriptExecutor(1);
            using var barrier = new ManualResetEventSlim(false);
            Task t1 = Task.Run(async () =>
            {
                barrier.Wait();
                try { await raceExec.StartScriptAsync("s1", _ => Task.Delay(5)); }
                catch (ObjectDisposedException) { }
            });
            Task t2 = Task.Run(() =>
            {
                barrier.Wait();
                raceExec.Dispose();
            });
            barrier.Set();
            await Task.WhenAll(t1, t2);
        }
    }

    [Fact]
    public void ScriptInventoryHelperEmptyKeysShortCircuitsWithoutTouchingInventories()
    {
        var helper = new ScriptInventoryHelper(
            new Lazy<IScriptInventory>(NoopProxy<IScriptInventory>.Create),
            new Lazy<IScriptHouseInv>(NoopProxy<IScriptHouseInv>.Create),
            new Lazy<IScriptTempInv>(NoopProxy<IScriptTempInv>.Create),
            new Lazy<IScriptBank>(NoopProxy<IScriptBank>.Create));

        Assert.True(helper.HasAll(Array.Empty<string>()));
        Assert.True(helper.HasAny(Array.Empty<int>()));
    }

    [Fact]
    public void RouteStrayPluginsMovesLooseDllIntoLowercaseSubfolder()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"bonxie-plugin-route-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string stray = Path.Combine(tempDir, "SkuaSim.Collector.dll");
            File.WriteAllText(stray, "new");

            Skua.Core.Plugins.PluginManager.RouteStrayPlugins(tempDir);

            string expected = Path.Combine(tempDir, "skuasim.collector", "SkuaSim.Collector.dll");
            Assert.False(File.Exists(stray));
            Assert.True(File.Exists(expected));
            Assert.Equal("new", File.ReadAllText(expected));
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }
}
