using Skua.App.Avalonia.AppStartup;
using Skua.App.Avalonia.ViewModels;
using Skua.App.Avalonia.ViewModels.CoreBotsOptions;
using Skua.App.Avalonia.ViewModels.Grabber;
using Skua.App.Avalonia.ViewModels.Packets;
using Skua.Backend.Ipc;
using Skua.Core.Interfaces;
using Skua.Core.Models.Skills;
using Skua.Shared.Avalonia.Controls.Icons;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using Xunit;

namespace Skua.Tests;

public sealed class AppAvaloniaTests
{
    [Fact]
    public void CBOClassSelectViewModel_SetValuesHandlesMalformedBoolGracefully()
    {
        CBOClassSelectViewModel vm = new(CreateNoOp<IScriptInventory>(), CreateStubAdvancedSkills(), CreateNoOp<IScriptPlayer>());
        Dictionary<string, string> values = new()
        {
            ["SoloClassSelect"] = "Void Highlord",
            ["SoloEquipCheck"] = "not-a-bool",
            ["SoloModeSelect"] = "Atk"
        };

        vm.SetValues(values);

        Assert.Equal("Void Highlord", vm.Solo.SelectedClass);
        Assert.False(vm.Solo.UseEquipment);
        Assert.Equal(ClassUseMode.Atk, vm.Solo.SelectedUseMode);
        Assert.Contains("Void Highlord", vm.PlayerClasses);
    }

    [Fact]
    public void CBOClassSelectViewModel_SaveAndSetValuesRoundTrip()
    {
        CBOClassSelectViewModel writer = new(CreateNoOp<IScriptInventory>(), CreateStubAdvancedSkills(), CreateNoOp<IScriptPlayer>());
        writer.Boss.SelectedClass = "Legion Revenant";
        writer.Boss.UseEquipment = true;
        writer.Boss.SelectedUseMode = ClassUseMode.Def;

        StringBuilder sb = new();
        writer.Save(sb);

        Dictionary<string, string> parsed = new();
        foreach (string line in sb.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries))
        {
            int idx = line.IndexOf(": ", StringComparison.Ordinal);
            if (idx > 0)
                parsed[line[..idx]] = line[(idx + 2)..];
        }

        CBOClassSelectViewModel reader = new(CreateNoOp<IScriptInventory>(), CreateStubAdvancedSkills(), CreateNoOp<IScriptPlayer>());
        reader.SetValues(parsed);

        Assert.Equal("Legion Revenant", reader.Boss.SelectedClass);
        Assert.True(reader.Boss.UseEquipment);
        Assert.Equal(ClassUseMode.Def, reader.Boss.SelectedUseMode);
    }

    [Fact]
    public async Task SingleInstanceGate_TryAcquireOrForward_WaitsForDelayedPipeAndForwards()
    {
        string tabsDir = Path.Combine(Path.GetTempPath(), $"skua-gate-test-{Guid.NewGuid():N}");
        using SingleInstanceGate hostGate = new(tabsDir);
        using SingleInstanceGate clientGate = new(tabsDir);
        TaskCompletionSource<string> forwarded = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using HostIpcServer server = new(hostGate.HostPipeName, msg => forwarded.TrySetResult(msg));

        try
        {
            Assert.False(hostGate.TryAcquireOrForward(["--host-first"]));

            // Simulate host Avalonia startup delay before StartPipeServer() runs.
            _ = Task.Run(async () =>
            {
                await Task.Delay(250);
                server.Start();
            });

            bool didForward = await Task.Run(() =>
                clientGate.TryAcquireOrForward(["-s", "Artix"], maxAttempts: 20, connectTimeoutMs: 500, retryDelayMs: 100));

            Assert.True(didForward);
            string payload = await forwarded.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.Contains("Artix", payload);
        }
        finally
        {
            hostGate.Release();
            try { if (Directory.Exists(tabsDir)) Directory.Delete(tabsDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void PacketLogger_CreateFilters_HandlesShortPacketsAndMatchesMovement()
    {
        List<PacketLogFilterViewModel> filters = PacketLogger.CreateFilters();
        string[][] shortPackets =
        [
            [],
            ["xt"],
            ["xt", "zm"],
        ];

        foreach (PacketLogFilterViewModel filter in filters)
        {
            foreach (string[] packet in shortPackets)
                Assert.False(filter.Filter(packet));
        }

        PacketLogFilterViewModel movement = filters.Single(f => f.Content == "Movement");
        Assert.True(movement.Filter(["xt", "zm", "mv", "1", "100", "200", "8"]));
        Assert.True(movement.Filter(["xt", "zm", "mtcid", "1"]));
        Assert.False(movement.Filter(["xt", "zm", "gar", "1"]));
    }

    [Fact]
    public void CBOClassEquipmentViewModel_RefreshInventory_PreservesSelectedBankedOrRemoteItems()
    {
        CBOClassEquipmentViewModel vm = new(CreateNoOp<IScriptInventory>());
        vm.SetValues(new Dictionary<string, string>
        {
            ["Helm1Select"] = "Banked Helm",
            ["Weapon4Select"] = "Remote NSoD",
        });

        vm.RefreshInventoryCommand.Execute(null);

        Assert.Equal("Banked Helm", vm.SelectedSoloHelm);
        Assert.Contains("Banked Helm", vm.Helms);
        Assert.Equal("Remote NSoD", vm.SelectedBossWeapon);
        Assert.Contains("Remote NSoD", vm.Weapons);
    }

    [Fact]
    public void PacketInterceptorViewModel_FilterSearchText_FiltersVisiblePacketFilters()
    {
        PacketInterceptorViewModel vm = new(
            PacketLogger.CreateFilters(),
            CreateNoOp<ICaptureProxy>(),
            CreateNoOp<IScriptServers>(),
            CreateNoOp<IScriptOption>(),
            CreateNoOp<IFileDialogService>(),
            CreateNoOp<IClipboardService>());

        Assert.Equal(vm.PacketFilters.Count, vm.VisiblePacketFilters.Count);

        vm.FilterSearchText = "Move";
        Assert.Single(vm.VisiblePacketFilters);
        Assert.Equal("Movement", vm.VisiblePacketFilters[0].Content);

        vm.FilterSearchText = string.Empty;
        Assert.Equal(vm.PacketFilters.Count, vm.VisiblePacketFilters.Count);
    }

    [Fact]
    public async Task PacketSpammerViewModel_Spammer_ExitsCleanlyWhenPacketsCleared()
    {
        PacketSpammerViewModel vm = new(CreateNoOp<IScriptSend>(), CreateNoOp<IFileDialogService>())
        {
            SpamDelay = 20
        };
        vm.Packets.Add("%xt%zm%cmd%1%");

        Task spamTask = vm.SpammerCommand.ExecuteAsync(null);
        await Task.Delay(5);
        vm.Packets.Clear();

        await spamTask.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.False(vm.SpammerCommand.IsRunning);
    }

    [Fact]
    public async Task GrabberTaskViewModel_GrabberTask_ResetsIsBusyOnCancellationAndException()
    {
        GrabberTaskViewModel cancelledVm = new("Cancel", (_, _, _) => Task.FromCanceled(new System.Threading.CancellationToken(canceled: true)));
        await Assert.ThrowsAsync<TaskCanceledException>(() => cancelledVm.GrabberTaskCommand.ExecuteAsync(null));
        Assert.False(cancelledVm.IsBusy);

        GrabberTaskViewModel failingVm = new("Fail", (_, _, _) => Task.FromException(new InvalidOperationException("boom")));
        await Assert.ThrowsAsync<InvalidOperationException>(() => failingVm.GrabberTaskCommand.ExecuteAsync(null));
        Assert.False(failingVm.IsBusy);
    }

    [Fact]
    public void UltraWikiViewModel_BuildStarIcons_MapsFullAndEmptyStars()
    {
        IReadOnlyList<CodiconKind> stars = UltraWikiViewModel.BuildStarIcons(3.6, 5);
        Assert.Equal(5, stars.Count);
        Assert.Equal([CodiconKind.StarFull, CodiconKind.StarFull, CodiconKind.StarFull, CodiconKind.StarFull, CodiconKind.StarEmpty], stars);
    }

    private static IAdvancedSkillContainer CreateStubAdvancedSkills()
    {
        NoOpDispatchProxy proxy = (NoOpDispatchProxy)(object)DispatchProxy.Create<IAdvancedSkillContainer, NoOpDispatchProxy>();
        proxy.Overrides[nameof(IAdvancedSkillContainer.LoadedSkills)] = new List<AdvancedSkill>();
        proxy.Overrides[nameof(IAdvancedSkillContainer.GetAvailableClassModes)] = new Dictionary<string, List<string>>();
        return (IAdvancedSkillContainer)proxy;
    }

    private static T CreateNoOp<T>() where T : class =>
        DispatchProxy.Create<T, NoOpDispatchProxy>();

    public class NoOpDispatchProxy : DispatchProxy
    {
        public Dictionary<string, object?> Overrides { get; } = new();

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod is null)
                return null;

            string key = targetMethod.Name.StartsWith("get_", StringComparison.Ordinal)
                ? targetMethod.Name[4..]
                : targetMethod.Name;
            if (Overrides.TryGetValue(key, out object? val))
                return val;

            Type ret = targetMethod.ReturnType;
            return ret.IsValueType && ret != typeof(void) ? Activator.CreateInstance(ret) : null;
        }
    }
}
