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
        HostStatusSnapshot snap = HostStatusBarPresenter.BuildSnapshot(new HostStatusInput(
            HasTab: false,
            TabTitle: string.Empty,
            IsStarting: false,
            CharKey: string.Empty,
            Location: null,
            Script: null,
            AutoRunning: false,
            AutoHeadless: false,
            IsHeadless: false,
            IsGridView: false,
            GridLayout: "auto",
            StretchGame: false,
            Follows: new Dictionary<string, string>(),
            ActiveFollowGroupCount: 0,
            WatchdogAccounts: new Dictionary<string, ScriptOption.RescueAccountInfo>(),
            WatchdogEnabled: false));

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

        HostStatusSnapshot snap = HostStatusBarPresenter.BuildSnapshot(new HostStatusInput(
            HasTab: true,
            TabTitle: "Leader",
            IsStarting: false,
            CharKey: "Leader",
            Location: location,
            Script: new ChildScriptStatusInput("Farm.cs", IsRunning: true, IsPaused: false),
            AutoRunning: true,
            AutoHeadless: true,
            IsHeadless: true,
            IsGridView: false,
            GridLayout: "auto",
            StretchGame: true,
            Follows: follows,
            ActiveFollowGroupCount: 1,
            WatchdogAccounts: new Dictionary<string, ScriptOption.RescueAccountInfo>(),
            WatchdogEnabled: true));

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
