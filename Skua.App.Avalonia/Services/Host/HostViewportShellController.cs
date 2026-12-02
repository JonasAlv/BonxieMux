using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Skua.App.Avalonia.Controls;
using Skua.App.Avalonia.Views;
using Skua.Core.Interfaces;
using Skua.Core.Services;
using Skua.Shared.Avalonia.Controls.Icons;
using Skua.Shared.Avalonia.Theming;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Skua.App.Avalonia.Services.Host;

/// <summary>
/// Deep controller owning <see cref="GameHost"/> viewports, headless overlays, detached tab windows,
/// and pending Wayland host cleanup behind a single atomic lifecycle seam.
/// </summary>
internal sealed class HostViewportShellController
{
    private readonly Dictionary<IntPtr, GameHost> _viewports = new();
    private readonly Dictionary<IntPtr, Border> _headlessOverlays = new();
    private readonly Dictionary<IntPtr, DetachedTabWindow> _detachedTabs = new();
    private readonly Dictionary<IntPtr, bool> _manualHeadlessStates = new();
    private readonly Dictionary<IntPtr, bool> _autoHeadlessStates = new();
    private readonly Dictionary<IntPtr, long> _headlessSeq = new();

    public IReadOnlyCollection<DetachedTabWindow> DetachedWindows => _detachedTabs.Values;
    public IEnumerable<KeyValuePair<IntPtr, GameHost>> Viewports => _viewports;

    public bool HasViewport(IntPtr childHwnd) => _viewports.ContainsKey(childHwnd);
    public bool IsDetached(IntPtr childHwnd) => _detachedTabs.ContainsKey(childHwnd);
    public bool TryGetViewport(IntPtr childHwnd, out GameHost? viewport) => _viewports.TryGetValue(childHwnd, out viewport);
    public bool TryGetOverlay(IntPtr childHwnd, out Border? overlay) => _headlessOverlays.TryGetValue(childHwnd, out overlay);
    public bool TryGetDetached(IntPtr childHwnd, out DetachedTabWindow? detached) => _detachedTabs.TryGetValue(childHwnd, out detached);

    public void RegisterViewport(IntPtr childHwnd, Panel viewportCanvas, GameHost viewport)
    {
        _viewports[childHwnd] = viewport;
        viewportCanvas.Children.Add(viewport);

        Border headlessOverlay = CreateHeadlessOverlay();
        _headlessOverlays[childHwnd] = headlessOverlay;
        viewportCanvas.Children.Add(headlessOverlay);
    }

    public Border GetOrCreateOverlay(IntPtr childHwnd)
    {
        if (_headlessOverlays.TryGetValue(childHwnd, out Border? overlay))
            return overlay;

        overlay = CreateHeadlessOverlay();
        _headlessOverlays[childHwnd] = overlay;
        return overlay;
    }

    public void SetDetached(IntPtr childHwnd, DetachedTabWindow detached) =>
        _detachedTabs[childHwnd] = detached;

    public bool ApplyChildHeadlessUpdate(IntPtr childHwnd, bool manual, bool auto, long seq, bool onlyIfShown)
    {
        if (_headlessSeq.TryGetValue(childHwnd, out long prevSeq) && seq < prevSeq)
            return false;

        _headlessSeq[childHwnd] = seq;
        _manualHeadlessStates[childHwnd] = manual;
        _autoHeadlessStates[childHwnd] = auto;
        ApplyHeadlessState(childHwnd, manual || auto, onlyIfShown);
        return true;
    }

    public bool PredictEffectiveHeadless(
        IntPtr childHwnd,
        bool isGrid,
        bool isShownTile,
        bool isWindowVisible,
        bool isWindowFocused,
        IntPtr activeChildHwnd,
        IScriptOption? options)
    {
        bool manual = _manualHeadlessStates.TryGetValue(childHwnd, out bool m) && m;
        bool auto = false;
        if (options is not null)
        {
            TabVisibilityMode mode = isGrid
                ? (childHwnd == activeChildHwnd
                    ? TabVisibilityMode.GridActive
                    : TabVisibilityMode.GridInactive)
                : (isShownTile
                    ? TabVisibilityMode.DockedActive
                    : TabVisibilityMode.DockedBackground);

            var ctx = new TabPresentationContext(
                mode,
                IsStandaloneOrDetached: _detachedTabs.ContainsKey(childHwnd),
                IsWindowVisible: isWindowVisible,
                IsWindowFocused: isWindowFocused,
                ManualHeadless: manual);
            auto = TabPresentationPolicy.Evaluate(ctx, options).AutoHeadless;
        }
        _autoHeadlessStates[childHwnd] = auto;
        return manual || auto;
    }

    public void ApplyHeadlessState(IntPtr childHwnd, bool isHeadless, bool onlyIfShown)
    {
        if (!_viewports.TryGetValue(childHwnd, out GameHost? viewport) ||
            !_headlessOverlays.TryGetValue(childHwnd, out Border? overlay))
        {
            return;
        }

        if (onlyIfShown && !viewport.IsVisible && !overlay.IsVisible)
            return;

        viewport.IsVisible = !isHeadless;
        overlay.IsVisible = isHeadless;
        if (!isHeadless)
            viewport.ForceRefreshFrame();
    }

    public void RefreshAllHeadless(Func<IntPtr, bool, bool> predictHeadless, bool isGridViewEnabled)
    {
        foreach (KeyValuePair<IntPtr, GameHost> kvp in _viewports)
        {
            IntPtr childHwnd = kvp.Key;
            GameHost viewport = kvp.Value;
            if (!_headlessOverlays.TryGetValue(childHwnd, out Border? overlay))
                continue;

            bool isDetached = _detachedTabs.ContainsKey(childHwnd);
            if (!isDetached && !viewport.IsVisible && !overlay.IsVisible)
                continue;

            bool isHeadless = predictHeadless(childHwnd, !isDetached && isGridViewEnabled);
            viewport.IsVisible = !isHeadless;
            overlay.IsVisible = isHeadless;
            if (!isHeadless)
                viewport.ForceRefreshFrame();
        }
    }

    public void HideChild(IntPtr childHwnd)
    {
        if (_viewports.TryGetValue(childHwnd, out GameHost? viewport))
            viewport.IsVisible = false;
        if (_headlessOverlays.TryGetValue(childHwnd, out Border? overlay))
            overlay.IsVisible = false;
    }

    public void HideOtherChildren(IntPtr activeChildHwnd)
    {
        foreach (KeyValuePair<IntPtr, GameHost> kvp in _viewports)
        {
            if (kvp.Key != activeChildHwnd)
                kvp.Value.IsVisible = false;
        }

        foreach (KeyValuePair<IntPtr, Border> kvp in _headlessOverlays)
        {
            if (kvp.Key != activeChildHwnd)
                kvp.Value.IsVisible = false;
        }
    }

    public void ReattachChild(IntPtr childHwnd, Panel? viewportCanvas, Action afterLayout)
    {
        if (_detachedTabs.Remove(childHwnd, out DetachedTabWindow? detached))
            detached.ReleaseAndClose();

        if (_viewports.TryGetValue(childHwnd, out GameHost? viewport) &&
            viewportCanvas != null &&
            !viewportCanvas.Children.Contains(viewport))
        {
            viewportCanvas.Children.Insert(0, viewport);
        }

        if (_headlessOverlays.TryGetValue(childHwnd, out Border? overlay) &&
            viewportCanvas != null &&
            !viewportCanvas.Children.Contains(overlay))
        {
            viewportCanvas.Children.Add(overlay);
        }

        Dispatcher.UIThread.Post(() =>
        {
            afterLayout();
            if (_viewports.TryGetValue(childHwnd, out GameHost? vp) && vp.IsVisible)
                vp.ForceRefreshFrame();
        }, DispatcherPriority.Background);
    }

    public void RaiseChild(IntPtr childHwnd)
    {
        if (_detachedTabs.TryGetValue(childHwnd, out DetachedTabWindow? detached))
            detached.Raise();
    }

    public void UnmapChild(IntPtr childHwnd, Panel? viewportCanvas)
    {
        if (childHwnd != IntPtr.Zero)
            WaylandSessionAdapter.ReleasePendingByPid((int)childHwnd.ToInt64());

        if (_detachedTabs.Remove(childHwnd, out DetachedTabWindow? det))
            det.ReleaseAndClose();

        if (_viewports.Remove(childHwnd, out GameHost? viewport))
        {
            viewport.IsVisible = false;
            viewportCanvas?.Children.Remove(viewport);
            viewport.DisposeResources();
        }

        if (_headlessOverlays.Remove(childHwnd, out Border? overlay))
        {
            overlay.IsVisible = false;
            viewportCanvas?.Children.Remove(overlay);
        }

        _manualHeadlessStates.Remove(childHwnd);
        _autoHeadlessStates.Remove(childHwnd);
        _headlessSeq.Remove(childHwnd);
    }

    public void ClearAll(Panel? viewportCanvas)
    {
        WaylandSessionAdapter.ReleaseAllPending();

        foreach (DetachedTabWindow det in _detachedTabs.Values.ToList())
            det.ReleaseAndClose();
        _detachedTabs.Clear();

        foreach (GameHost viewport in _viewports.Values)
        {
            viewport.IsVisible = false;
            viewportCanvas?.Children.Remove(viewport);
            viewport.DisposeResources();
        }
        _viewports.Clear();

        foreach (Border overlay in _headlessOverlays.Values)
        {
            overlay.IsVisible = false;
            viewportCanvas?.Children.Remove(overlay);
        }
        _headlessOverlays.Clear();
        _manualHeadlessStates.Clear();
        _autoHeadlessStates.Clear();
        _headlessSeq.Clear();
    }

    private static Border CreateHeadlessOverlay()
    {
        var icon = new Codicon
        {
            Kind = CodiconKind.EyeClosed,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        UiTokens.Bind(icon, Codicon.WidthProperty, UiTokens.UiActivityBarWidth);
        UiTokens.Bind(icon, Codicon.HeightProperty, UiTokens.UiActivityBarWidth);
        UiTokens.Bind(icon, Codicon.ForegroundProperty, UiTokens.SkuaMutedTextBrush);

        var title = new TextBlock
        {
            Text = "Headless Mode Active",
            FontWeight = FontWeight.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        UiTokens.Bind(title, TextBlock.FontSizeProperty, UiTokens.UiFontDisplay);
        UiTokens.Bind(title, TextBlock.ForegroundProperty, UiTokens.SkuaTextBrush);

        var subtitle = new TextBlock
        {
            Text = "Viewport suspended to minimize CPU and GPU usage",
            HorizontalAlignment = HorizontalAlignment.Center
        };
        UiTokens.Bind(subtitle, TextBlock.FontSizeProperty, UiTokens.UiFontBody);
        UiTokens.Bind(subtitle, TextBlock.ForegroundProperty, UiTokens.SkuaMutedTextBrush);

        var stack = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Spacing = UiTokens.GetDouble(UiTokens.UiGapMd, 8)
        };
        stack.Children.Add(icon);
        stack.Children.Add(title);
        stack.Children.Add(subtitle);

        var overlay = new Border
        {
            Child = stack,
            IsVisible = false,
            IsHitTestVisible = true
        };
        UiTokens.Bind(overlay, Border.BackgroundProperty, UiTokens.SkuaPageBrush);
        return overlay;
    }
}
