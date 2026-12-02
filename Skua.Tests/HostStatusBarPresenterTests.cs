using Skua.App.Avalonia.Services.Host;
using Skua.Backend.Army;
using Skua.Core.Scripts;
using Skua.Core.Services;
using Skua.Shared.Avalonia.Theming;
using System;
using System.Collections.Generic;
using Xunit;

namespace Skua.Tests;

public sealed class HostStatusBarPresenterTests
{
    [Fact]
    public void BuildSnapshotHidesTabSpecificItemsWhenNoTab()
    {
        HostStatusBarCoordinator coordinator = new();
        HostStatusSnapshot snap = coordinator.BuildSnapshot(
            hasTab: false,
            tabTitle: string.Empty,
            isStarting: false,
            charKey: string.Empty,
            pid: 0,
            location: null,
            autoRunning: false,
            autoHeadless: false,
            isHeadless: false,
            isGridView: false,
            gridLayout: "auto",
            stretchGame: false,
            follows: new Dictionary<string, string>());

        Assert.False(snap.Butler.IsVisible);
        Assert.Equal("No tab", snap.Location.Text);
        Assert.False(snap.Script.IsVisible);
        Assert.False(snap.Headless.IsVisible);
    }

    [Fact]
    public void BuildSnapshotFormatsMasterAndFollowerCount()
    {
        var follows = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Leader"] = "Boss",
            ["Alt1"] = "Leader",
            ["Alt2"] = "Leader"
        };

        var location = new ArmyClientLocation
        {
            Map = "battleon",
            Room = "1",
            Cell = "Enter",
            Pad = "Spawn",
            Username = "Leader",
            UpdatedUtc = DateTime.UtcNow
        };

        HostStatusBarCoordinator coordinator = new()
        {
            ActiveFollowGroupCount = 1,
            WatchdogEnabled = true
        };
        coordinator.UpdateChildScriptState(42, "Farm.cs", isRunning: true, isPaused: false);

        HostStatusSnapshot snap = coordinator.BuildSnapshot(
            hasTab: true,
            tabTitle: "Leader",
            isStarting: false,
            charKey: "Leader",
            pid: 42,
            location: location,
            autoRunning: true,
            autoHeadless: true,
            isHeadless: true,
            isGridView: false,
            gridLayout: "auto",
            stretchGame: true,
            follows: follows);

        Assert.True(snap.Butler.IsVisible);
        Assert.Contains("Following Boss (+2)", snap.Butler.Text, StringComparison.Ordinal);
        Assert.Contains("battleon", snap.Location.Text, StringComparison.Ordinal);
        Assert.Equal("Farm.cs", snap.Script.Text);
        Assert.Equal(UiTokens.SkuaTextBrush, snap.Script.IconBrushToken);
    }

    [Fact]
    public void TabPresentationPolicyShownModesMatchContract()
    {
        Assert.True(TabPresentationPolicy.IsShownMode(TabVisibilityMode.DockedActive));
        Assert.True(TabPresentationPolicy.IsShownMode(TabVisibilityMode.GridActive));
        Assert.True(TabPresentationPolicy.IsShownMode(TabVisibilityMode.GridInactive));
        Assert.False(TabPresentationPolicy.IsShownMode(TabVisibilityMode.DockedBackground));
        Assert.False(TabPresentationPolicy.IsShownMode(TabVisibilityMode.HostMinimized));
    }
}
