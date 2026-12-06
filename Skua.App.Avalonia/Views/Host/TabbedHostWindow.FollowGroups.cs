using Avalonia.Controls;
using Skua.Backend.Army;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace Skua.App.Avalonia.Views;

public partial class TabbedHostWindow
{
    private IReadOnlyDictionary<string, string> _follows = new Dictionary<string, string>();
    private long _followsReadTicks;
    private string _followSignature = "";
    private int _followTabCount = -1;

    private IReadOnlyDictionary<string, string>? TryReadFollowMapBackground()
    {
        long nowTicks = DateTime.UtcNow.Ticks;
        long prevTicks = Interlocked.Read(ref _followsReadTicks);
        if (new TimeSpan(nowTicks - prevTicks).TotalSeconds < 2)
            return null;

        Interlocked.Exchange(ref _followsReadTicks, nowTicks);
        try
        {
            return FollowGroups.ReadFollowMap(Skua.Core.Models.ClientFileSources.CharacterLocationsDIR);
        }
        catch
        {
            return null;
        }
    }

    private void UpdateFollowGroups()
    {

        List<TabItem> tabs = InstancesTabControl.Items.OfType<TabItem>().Where(_tabs.ContainsKey).ToList();
        List<string> names = tabs.Select(t => _tabs[t].AccountOrderKey).ToList();
        List<FollowGroups.Group> groups = FollowGroups.Build(names, _follows);
        string signature = FollowGroups.Signature(names, groups);
        if (signature == _followSignature && tabs.Count == _followTabCount)
            return;

        _followSignature = signature;
        _followTabCount = tabs.Count;
        if (BringGroupsTogether(tabs, groups))
        {
            tabs = InstancesTabControl.Items.OfType<TabItem>().Where(_tabs.ContainsKey).ToList();
            names = tabs.Select(t => _tabs[t].AccountOrderKey).ToList();
            groups = FollowGroups.Build(names, _follows);
        }
        ApplyGroupLook(tabs, groups);
        _statusBarCoordinator.ActiveFollowGroupCount = groups.Count;
        UpdateStatusBar();
    }

    private bool BringGroupsTogether(List<TabItem> tabs, List<FollowGroups.Group> groups)
    {
        List<int> want = FollowGroups.GroupedOrder(tabs.Count, groups);
        if (want.SequenceEqual(Enumerable.Range(0, tabs.Count)))
            return false;
        object? selected = InstancesTabControl.SelectedItem;
        _ignoreSelectionChange = true;
        try
        {
            foreach (TabItem tab in tabs)
                InstancesTabControl.Items.Remove(tab);
            foreach (int index in want)
                InstancesTabControl.Items.Add(tabs[index]);
            InstancesTabControl.SelectedItem = selected;
        }
        finally { _ignoreSelectionChange = false; }
        _lastActiveHwnd = IntPtr.Zero;
        _lastGridViewState = !_isGridViewEnabled;
        DoReposition();
        return true;
    }

    private void ApplyGroupLook(List<TabItem> tabs, List<FollowGroups.Group> groups)
    {
        for (int i = 0; i < tabs.Count; i++)
        {
            TabInfo info = _tabs[tabs[i]];
            if (info.HeaderPanel is null)
                continue;
            FollowGroups.Group? group = groups.FirstOrDefault(g => g.Tabs.Contains(i));
            string? tip = group is null
                ? null
                : (group.MasterTab == i ? $"Leading {group.Followers} follower(s)" : $"Following {group.Master}");
            if (!Equals(ToolTip.GetTip(info.HeaderPanel), tip))
                ToolTip.SetTip(info.HeaderPanel, tip);
        }
    }
}
