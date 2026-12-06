using Skua.Core.Interfaces;
using Skua.Core.Models;
using Skua.Core.Utils;
using Skua.Manager.Avalonia.Services.Accounts;
using Skua.Manager.Avalonia.Services.ArmyQueue;
using Skua.Manager.Avalonia.Services.Processes;
using Skua.Manager.Avalonia.Services.Scheduler;
using Skua.Manager.Avalonia.Services.Servers;
using Skua.Manager.Avalonia.Services.Updates;
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Skua.Tests;

public sealed class ManagerAvaloniaTests
{
    [Fact]
    public void InstallDownloadedAppImages_StagesAtomicallyAndDeletesOnlyMatchingOlderBuilds()
    {
        string root = Path.Combine(Path.GetTempPath(), $"skua-appimage-test-{Guid.NewGuid():N}");
        string tempDir = Path.Combine(root, "temp");
        string targetDir = Path.Combine(root, "target");
        Directory.CreateDirectory(tempDir);
        Directory.CreateDirectory(targetDir);

        try
        {
            string oldManager = Path.Combine(targetDir, $"{AppImageUtils.ManagerPrefix}1.0.0.AppImage");
            string existingClient = Path.Combine(targetDir, $"{AppImageUtils.ClientPrefix}1.0.0.AppImage");
            string newManagerSrc = Path.Combine(tempDir, $"{AppImageUtils.ManagerPrefix}2.0.0.AppImage");
            string expectedDest = Path.Combine(targetDir, $"{AppImageUtils.ManagerPrefix}2.0.0.AppImage");

            File.WriteAllText(oldManager, "old-manager");
            File.WriteAllText(existingClient, "keep-client");
            File.WriteAllText(newManagerSrc, "new-manager");

            GitHubAppImageUpdater.InstallDownloadedAppImages(tempDir, targetDir);

            Assert.True(File.Exists(expectedDest));
            Assert.Equal("new-manager", File.ReadAllText(expectedDest));
            Assert.False(File.Exists(oldManager));
            Assert.True(File.Exists(existingClient));
            Assert.Empty(Directory.GetFiles(targetDir, "*.tmp"));
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    [Fact]
    public void SchedulerService_LoadJobs_ClearsInMemoryJobsWhenStoreBecomesEmpty()
    {
        string root = Path.Combine(Path.GetTempPath(), $"skua-scheduler-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);

        try
        {
            ScheduledJobStore store = new(root, root);
            ScheduledJobExecutor executor = new(
                CreateNoOp<IAccountStore>(),
                CreateNoOp<IClientProcessService>(),
                CreateNoOp<IArmyQueueStore>(),
                CreateNoOp<IArmyQueueRunner>(),
                store);
            using SchedulerService service = new(store, executor);

            service.AddJob(new ScheduledJob
            {
                Name = "Temp Job"
            });
            Assert.Single(service.Jobs);

            File.WriteAllText(Path.Combine(root, "scheduler_tasks.json"), "[]");
            service.LoadJobs();

            Assert.Empty(service.Jobs);
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task ServerCatalogService_ConcurrentLoadAndPing_DeduplicatesFetchAndUpdatesPing()
    {
        int fetchCount = 0;
        ServerCatalogService catalog = new(
            CreateNoOp<ISettingsService>(),
            new ImmediateDispatcher(),
            (_, _) => Task.FromResult<long?>(42),
            async () =>
            {
                Interlocked.Increment(ref fetchCount);
                await Task.Yield();
                return "[{\"sName\":\"Artix\",\"sIP\":\"127.0.0.1\",\"iPort\":5588,\"bOnline\":1}]";
            });

        await Task.WhenAll(
            catalog.LoadServersAsync(),
            catalog.LoadServersAsync());

        Assert.Equal(1, fetchCount);
        IReadOnlyList<string> names = catalog.GetServerNames();
        Assert.Equal(["Artix"], names);

        await catalog.RefreshPingsAsync(force: true);
        Assert.Equal(42, Assert.Single(catalog.Servers).Ping);
    }

    [Fact]
    public async Task SchedulerService_AbortJob_KeepsRunningStateUntilExecutionUnwinds()
    {
        string root = Path.Combine(Path.GetTempPath(), $"skua-scheduler-abort-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);

        try
        {
            ScheduledJobStore store = new(root, root);
            TaskCompletionSource<bool> entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource<bool> releaseUnwind = new(TaskCreationOptions.RunContinuationsAsynchronously);

            int runCount = 0;
            BlockingArmyRunner blockingRunner = new(entered, releaseUnwind, () => Interlocked.Increment(ref runCount));
            BlockingArmyStore blockingStore = new();

            ScheduledJobExecutor executor = new(
                CreateNoOp<IAccountStore>(),
                CreateNoOp<IClientProcessService>(),
                blockingStore,
                blockingRunner,
                store);
            using SchedulerService service = new(store, executor);

            ScheduledJob job = new()
            {
                Name = "Abort Race Job",
                Target = new ScheduleTargetConfig { TargetType = ScheduleTargetType.ArmyQueuePreset, TargetName = "Squad" }
            };
            service.AddJob(job);

            int stopEvents = 0;
            service.JobStatusChanged += (_, _, kind) =>
            {
                if (kind == JobStatusKind.Stopped)
                    Interlocked.Increment(ref stopEvents);
            };

            Task firstRun = service.RunJobNowAsync(job);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(2));

            service.AbortJob(job);
            Assert.Equal(1, stopEvents);

            // Second AbortJob or RunJobNowAsync while firstRun is still unwinding must not re-run or re-emit Stopped.
            service.AbortJob(job);
            Assert.Equal(1, stopEvents);
            await service.RunJobNowAsync(job);
            Assert.Equal(1, runCount);

            releaseUnwind.SetResult(true);
            await firstRun.WaitAsync(TimeSpan.FromSeconds(2));

            // Once unwound, the token is removed and the job can be run again.
            await service.RunJobNowAsync(job);
            Assert.Equal(2, runCount);
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    private sealed class BlockingArmyStore : IArmyQueueStore
    {
        public Dictionary<string, ArmyQueueConfig> LoadPresets() => new() { ["Squad"] = new() { Name = "Squad", Steps = [new ArmyQueueStep()] } };
        public ArmyQueueConfig? GetPreset(string name) => new() { Name = name, Steps = [new ArmyQueueStep()] };
        public void SavePreset(ArmyQueueConfig preset) { }
        public void DeletePreset(string name) { }
        public ArmyQueueConfig LoadActiveQueue() => new() { Name = "Active" };
        public void SaveActiveQueue(ArmyQueueConfig config) { }
    }

    private sealed class BlockingArmyRunner(
        TaskCompletionSource<bool> entered,
        TaskCompletionSource<bool> releaseUnwind,
        Action onRun) : IArmyQueueRunner
    {
        public Task RunAsync(
            ArmyQueueConfig queue,
            IArmyQueueRunObserver? observer,
            Func<string, string, CancellationToken, Task>? onStepStarted,
            CancellationToken ct)
        {
            onRun();
            entered.TrySetResult(true);
            return releaseUnwind.Task;
        }
    }

    private sealed class ImmediateDispatcher : IDispatcherService
    {
        public bool CheckAccess() => true;
        public void Invoke(Action action) => action();
        public Task InvokeAsync(Action action) { action(); return Task.CompletedTask; }
        public Task<T> InvokeAsync<T>(Func<T> func) => Task.FromResult(func());
        public void Post(Action action) => action();
    }

    private static T CreateNoOp<T>() where T : class => DispatchProxy.Create<T, NoOpProxy>();

    private class NoOpProxy : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod is null)
                return null;
            Type returnType = targetMethod.ReturnType;
            if (returnType == typeof(void))
                return null;
            if (returnType == typeof(Task))
                return Task.CompletedTask;
            if (returnType.IsValueType)
                return Activator.CreateInstance(returnType);
            return null;
        }
    }
}
