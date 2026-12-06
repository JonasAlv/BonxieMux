using CommunityToolkit.Mvvm.Messaging;
using Skua.Core.Interfaces;
using Skua.Core.Models;
using Skua.Core.Models.GitHub;
using Skua.Shared.Avalonia.Services.Scripts;
using Skua.Shared.Avalonia.Services.Theming;
using Skua.Shared.Avalonia.ViewModels;
using Skua.Shared.Avalonia.ViewModels.ScriptRepo;
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Skua.Tests;

public sealed class SharedAvaloniaTests
{
    [Fact]
    public void ThemeStateCoordinator_PreservesExplicitActiveThemeNameOnReload()
    {
        string tempFile = Path.Combine(Path.GetTempPath(), $"skua-theme-test-{Guid.NewGuid():N}.json");
        try
        {
            InMemorySettingsService settings = new();
            ThemeStateStore store = new(AppRole.Client, tempFile);

            ThemeStateCoordinator writer = new(settings, store, AppRole.Client)
            {
                IsDarkTheme = true,
                PreferredDarkTheme = "Dark Modern",
                PreferredLightTheme = "Light Modern",
                ActiveThemeName = "Custom QuickPick Theme"
            };
            writer.Save();

            ThemeStateCoordinator reader = new(settings, store, AppRole.Client);
            reader.Load();

            Assert.Equal("Custom QuickPick Theme", reader.ActiveThemeName);
        }
        finally
        {
            if (File.Exists(tempFile))
                File.Delete(tempFile);
        }
    }

    [Fact]
    public void ThemeStateCoordinator_DerivesActiveThemeWhenEmptyOnReload()
    {
        string tempFile = Path.Combine(Path.GetTempPath(), $"skua-theme-test-{Guid.NewGuid():N}.json");
        try
        {
            InMemorySettingsService settings = new();
            ThemeStateStore store = new(AppRole.Client, tempFile);

            store.Save(new ProcessThemeFileState
            {
                IsDarkTheme = false,
                PreferredDarkTheme = "Dark Modern",
                PreferredLightTheme = "Light Modern",
                ActiveThemeName = ""
            });

            ThemeStateCoordinator reader = new(settings, store, AppRole.Client);
            reader.Load();

            Assert.Equal("Light Modern", reader.ActiveThemeName);
        }
        finally
        {
            if (File.Exists(tempFile))
                File.Delete(tempFile);
        }
    }

    [Fact]
    public void ScriptPlaylistStore_SaveAndLoad_RoundTripsAtomicallyWithoutTempLeftovers()
    {
        string root = Path.Combine(Path.GetTempPath(), $"skua-playlist-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            string scriptA = Path.Combine(root, "Alpha.cs");
            string scriptB = Path.Combine(root, "Beta.cs");
            File.WriteAllText(scriptA, "// alpha");
            File.WriteAllText(scriptB, "// beta");

            string playlistPath = Path.Combine(root, "nested", "playlist.json");
            Guid idA = Guid.NewGuid();
            Guid idB = Guid.NewGuid();
            List<ScriptItemViewModel> items =
            [
                new ScriptItemViewModel(scriptA) { Id = idA, Name = "Alpha Script" },
                new ScriptItemViewModel(scriptB) { Id = idB, Name = "Beta Script" }
            ];

            ScriptPlaylistStore.Save(playlistPath, items);

            Assert.True(File.Exists(playlistPath));
            Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(playlistPath)!, "*.tmp"));

            List<ScriptItemViewModel> loaded = ScriptPlaylistStore.Load(playlistPath);
            Assert.Equal(2, loaded.Count);
            Assert.Equal(idA, loaded[0].Id);
            Assert.Equal("Alpha Script", loaded[0].Name);
            Assert.Equal(scriptB, loaded[1].Path);
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task ScriptQueueRunner_RunAsync_DoesNotHangWhenScriptStopsBeforeWaitPublish()
    {
        string tempScript = Path.Combine(Path.GetTempPath(), $"skua-queue-test-{Guid.NewGuid():N}.cs");
        File.WriteAllText(tempScript, "// test");
        try
        {
            ScriptManagerStubProxy proxy = (ScriptManagerStubProxy)(object)DispatchProxy.Create<IScriptManager, ScriptManagerStubProxy>();
            proxy.LoadedScriptPath = tempScript;
            // First ScriptRunning check returns true (RunAsync enters WaitForScriptStopAsync), second returns false (stopped before TCS publish).
            proxy.RunningChecksBeforeStop = 1;

            ScriptQueueRunner runner = new((IScriptManager)proxy, player: null);
            NoOpQueueObserver observer = new();

            using CancellationTokenSource cts = new(TimeSpan.FromSeconds(2));
            await runner.RunAsync([(tempScript, "Test", "default")], observer, cts.Token);

            Assert.Equal("Completed", observer.LastStatus);
        }
        finally
        {
            if (File.Exists(tempScript))
                File.Delete(tempScript);
        }
    }

    private sealed class NoOpQueueObserver : IScriptQueueObserver
    {
        public string? LastStatus { get; private set; }
        public void OnIndexChanged(int index) { }
        public void OnItemStatus(int index, string status, string? duration = null) => LastStatus = status;
    }

    public class ScriptManagerStubProxy : DispatchProxy
    {
        public string LoadedScriptPath { get; set; } = string.Empty;
        public int RunningChecksBeforeStop { get; set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.Name == $"get_{nameof(IScriptManager.ScriptRunning)}")
            {
                if (RunningChecksBeforeStop > 0)
                {
                    RunningChecksBeforeStop--;
                    return true;
                }
                return false;
            }
            if (targetMethod?.Name == $"get_{nameof(IScriptManager.LoadedScript)}")
                return LoadedScriptPath;

            Type? ret = targetMethod?.ReturnType;
            return ret != null && ret.IsValueType && ret != typeof(void) ? Activator.CreateInstance(ret) : null;
        }
    }

    private sealed class ImmediateDispatcherService : IDispatcherService
    {
        public void Invoke(Action action) => action();
    }

    [Fact]
    public void ScriptInfo_QueueScriptCommand_AddsScriptToSchedulerQueue()
    {
        StrongReferenceMessenger messenger = new();
        using ScriptSchedulerViewModel scheduler = new(
            manager: null!,
            fileDialog: null!,
            windowService: null!,
            dialogService: null!,
            dispatcher: new ImmediateDispatcherService(),
            player: null,
            messenger: messenger);

        string tempFile = Path.Combine(Path.GetTempPath(), $"skua-queue-test-{Guid.NewGuid():N}.cs");
        File.WriteAllText(tempFile, "// test");
        try
        {
            ScriptInfo info = new() { Name = "TestScript.cs", FilePath = "Evil/TestScript.cs", Size = 7 };
            ScriptInfoViewModel item = new(info, localFileOverride: tempFile, isCustom: true, isDownloaded: true, localSize: 7, isPinned: false, messenger: messenger);

            item.QueueScriptCommand.Execute(null);

            Assert.Single(scheduler.ScriptQueue);
            Assert.Equal(tempFile, scheduler.ScriptQueue[0].Path);
            Assert.Equal("1 script", scheduler.QueueSummary);
        }
        finally
        {
            if (File.Exists(tempFile))
                File.Delete(tempFile);
        }
    }

    private sealed class InMemorySettingsService : ISettingsService
    {
        private readonly Dictionary<string, object?> _values = new();

        public void Set<T>(string key, T value) => _values[key] = value;

        public T? Get<T>(string key) => _values.TryGetValue(key, out object? v) && v is T typed ? typed : default;

        public T Get<T>(string key, T defaultValue) => _values.TryGetValue(key, out object? v) && v is T typed ? typed : defaultValue;

        public void Initialize(AppRole role) { }
        public SharedSettings GetShared() => new();
        public ClientSettings GetClient() => new();
        public ManagerSettings GetManager() => new();
        public void SetApplicationVersion() { }
        public void ReloadSettings() { }
    }
}
