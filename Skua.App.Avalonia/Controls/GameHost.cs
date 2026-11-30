using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Media;
using Avalonia.Rendering;
using Avalonia.Threading;
using Skua.Backend.Flash;
using Skua.Backend.Input;
using Skua.Backend.Ipc;
using Skua.Backend.Perf;
using System;
using System.Collections.Generic;
using System.Threading;

namespace Skua.App.Avalonia.Controls;

public class GameHost : Control, ICustomHitTest
{
    public bool HitTest(Point point) => new Rect(Bounds.Size).Contains(point);

    private const uint BtnLeft = 0x110;
    private const uint BtnRight = 0x111;
    private const uint BtnMiddle = 0x112;

    private static GameHost? _activeInstance;

    public static event Action? GameClicked;

    public static void SetAllUncapped(bool uncapped) => WaylandSessionAdapter.SetAllUncapped(uncapped);
    public static void SetAllInterpolation(bool enabled) => WaylandSessionAdapter.SetAllInterpolation(enabled);
    public static uint DetectDisplayRefreshMhz(Window? window = null) => WaylandSessionAdapter.DetectDisplayRefreshMhz(window);
    public static (IntPtr Handle, string Socket) CreateWaylandHostForChild(uint width = 1280, uint height = 720) =>
        WaylandSessionAdapter.CreateForChild(width, height);
    public static void RegisterPendingWaylandHost(int childPid, IntPtr handle, string socket) =>
        WaylandSessionAdapter.RegisterPending(childPid, handle, socket);
    public static void ReleasePendingWaylandHost(IntPtr handle) =>
        WaylandSessionAdapter.ReleasePending(handle);

    private FlashUtil? _flash;
    private readonly int _remoteChildPid;
    private WaylandSessionAdapter? _wayland;
    private Control? _glViewport;
    private TopLevel? _trackedTopLevel;
    private Func<bool>? _hasPendingFrame;
    private Action? _requestNextFrame;
    private DispatcherTimer? _resizeDebounceTimer;
    private int _pendingResizeW;
    private int _pendingResizeH;
    private long _lastSeq;
    private uint _lastSentRefreshMhz;
    private int _lastSentWidth;
    private int _lastSentHeight;
    private bool? _lastSentVisible;
    private bool _stretchToFill;
    private double _renderResolutionScale = 1.0;
    private bool _pasteInFlight;
    private bool _pasteReleasePending;
    private readonly HashSet<uint> _pressedEvdevKeys = new();
    private readonly HostFrameTelemetryRecorder _telemetry = new();

    public GameHost() : this(0) { }

    public GameHost(int remoteChildPid)
    {
        Focusable = true;
        ClipToBounds = true;
        _remoteChildPid = remoteChildPid;

        if (remoteChildPid <= 0)
            _activeInstance = this;

        _wayland = WaylandSessionAdapter.TryAcquire(remoteChildPid);
        if (_wayland is not null)
        {
            _wayland.AttachCallbacks(
                text => _ = (_trackedTopLevel ?? TopLevel.GetTopLevel(this))?.Clipboard?.SetTextAsync(text),
                cursor =>
                {
                    if (!ReferenceEquals(Cursor, cursor))
                        Cursor = cursor;
                });

            var dmaVp = new WaylandDmabufViewport(
                _wayland.Handle,
                static () => { },
                seq => OnWaylandViewportRendered(seq, "Wayland DMA-BUF"));
            _glViewport = dmaVp;
            _hasPendingFrame = dmaVp.HasPendingFrame;
            _requestNextFrame = dmaVp.RequestNextFrameRendering;
            LogicalChildren.Add(_glViewport);
            VisualChildren.Add(_glViewport);
        }
    }

    private static bool IsTopLevelVisible(TopLevel? tl) =>
        tl is { IsVisible: true } && (tl is not Window w || w.WindowState != WindowState.Minimized);

    private void OnWaylandViewportRendered(ulong seq, string mode)
    {
        WaylandSessionAdapter? wayland = _wayland;
        if (wayland is null)
            return;

        wayland.NotifyPresented(seq);

        if (seq != 0 && (long)seq != Volatile.Read(ref _lastSeq))
        {
            Volatile.Write(ref _lastSeq, (long)seq);
            int targetPid = _remoteChildPid > 0 ? _remoteChildPid : Environment.ProcessId;
            _telemetry.RecordPresentedFrame(mode, targetPid);
        }
    }

    private void SyncPollTimerState()
    {
        bool shouldRun = IsVisible && IsTopLevelVisible(_trackedTopLevel ?? TopLevel.GetTopLevel(this));
        if (_glViewport != null && _glViewport.IsVisible != shouldRun)
            _glViewport.IsVisible = shouldRun;
        if (_wayland is not null && _lastSentVisible != shouldRun)
        {
            _lastSentVisible = shouldRun;
            _wayland.SetVisible(shouldRun);
        }
    }

    public void SetActiveInstance() => _activeInstance = this;

    public void DisposeResources()
    {
        _resizeDebounceTimer?.Stop();
        DetachTopLevelHandlers();
        if (_glViewport is WaylandDmabufViewport vp)
            vp.DisposeRenderer();
        if (_activeInstance == this)
            _activeInstance = null;
        _flash = null;
        _wayland?.Dispose();
        _wayland = null;
        HostFrameTelemetryRecorder.TryDeletePerfFile(_remoteChildPid > 0 ? _remoteChildPid : Environment.ProcessId);
    }

    private void DispatchInput(object payload)
    {
        if (_flash != null)
            _flash.SendInput(payload);
        else if (_remoteChildPid > 0)
            TabIpc.SendInput(_remoteChildPid, payload);
    }

    public void AttachFlash(FlashUtil flash)
    {
        _flash = flash;
        if (_wayland is { SocketName.Length: > 0 })
            flash.WaylandDisplay = _wayland.SocketName;
        SendResizeIfNeeded();
    }

    private async void SyncHostClipboardToWaylandAsync()
    {
        WaylandSessionAdapter? wayland = _wayland;
        if (wayland is null)
            return;
        try
        {
            var clipboard = (_trackedTopLevel ?? TopLevel.GetTopLevel(this))?.Clipboard;
            if (clipboard == null)
                return;
            string? text = await clipboard.TryGetTextAsync();
            if (ReferenceEquals(_wayland, wayland))
                wayland.SetClipboard(text ?? string.Empty);
        }
        catch { }
    }

    private async void SyncClipboardAndForwardPasteAsync(WaylandSessionAdapter wayland)
    {
        _pasteInFlight = true;
        _pasteReleasePending = false;
        try
        {
            var clipboard = (_trackedTopLevel ?? TopLevel.GetTopLevel(this))?.Clipboard;
            string? text = clipboard != null ? await clipboard.TryGetTextAsync() : null;
            if (ReferenceEquals(_wayland, wayland))
                wayland.SetClipboard(text ?? string.Empty);
        }
        catch { }
        finally
        {
            _pasteInFlight = false;
            if (ReferenceEquals(_wayland, wayland))
            {
                wayland.Key(47, true);
                if (_pasteReleasePending)
                {
                    _pasteReleasePending = false;
                    _pressedEvdevKeys.Remove(47);
                    wayland.Key(47, false);
                }
            }
        }
    }

    public static void ForwardKey(bool down, string physical, string logical, bool ctrl, bool shift, bool alt)
    {
        if (_activeInstance is { _wayland: { } wayland })
        {
            uint evdev = GameInputAndViewportMapper.MapKeyToEvdev(physical, logical);
            if (evdev != 0)
            {
                if (evdev == 47 && down && ctrl && !alt && !_activeInstance._pasteInFlight)
                {
                    _activeInstance._pressedEvdevKeys.Add(evdev);
                    _activeInstance.SyncClipboardAndForwardPasteAsync(wayland);
                    return;
                }
                if (evdev == 47 && !down && _activeInstance._pasteInFlight)
                {
                    _activeInstance._pasteReleasePending = true;
                    return;
                }
                if (down)
                    _activeInstance._pressedEvdevKeys.Add(evdev);
                else
                    _activeInstance._pressedEvdevKeys.Remove(evdev);
                wayland.Key(evdev, down);
            }
            return;
        }

        _activeInstance?.DispatchInput(new { input = "key", down, code = physical, key = logical, ctrl, shift, alt });
        if (down && !ctrl && !alt && logical.Length == 1 && !char.IsControl(logical[0]))
            _activeInstance?.DispatchInput(new { input = "text", text = logical });
    }

    public static void ForwardText(string text)
    {
        if (_activeInstance is { _wayland: not null } || string.IsNullOrEmpty(text))
            return;
        _activeInstance?.DispatchInput(new { input = "text", text });
    }

    public static void ForwardFocus(bool focused) { }

    public static void ForwardClearKeys()
    {
        if (_activeInstance is { _wayland: { } wayland })
        {
            foreach (uint code in _activeInstance._pressedEvdevKeys)
                wayland.Key(code, false);
            _activeInstance._pressedEvdevKeys.Clear();
        }
    }

    public void SetScaleMode(bool isExactFit = false) { }

    public void RefreshLayout()
    {
        SyncPollTimerState();
        SendResizeIfNeeded();
        if (_hasPendingFrame != null && _hasPendingFrame() && _requestNextFrame != null)
            _requestNextFrame();
    }

    public void ForceRefreshFrame()
    {
        SyncPollTimerState();
        _resizeDebounceTimer?.Stop();
        _lastSentWidth = -1;
        _lastSentHeight = -1;
        Volatile.Write(ref _lastSeq, 0);
        SendResizeIfNeeded();
        _requestNextFrame?.Invoke();
    }

    public void SetHostedVisible(bool visible)
    {
        if (_remoteChildPid > 0)
            return;
        DispatchInput(new { input = "visible", visible });
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsVisibleProperty)
        {
            SyncPollTimerState();
            if (IsVisible)
            {
                UpdateRefreshRateForWindow();
                SendResizeIfNeeded();
                _requestNextFrame?.Invoke();
            }
        }
    }

    private void AttachTopLevelHandlers(TopLevel? tl)
    {
        if (ReferenceEquals(_trackedTopLevel, tl))
            return;

        DetachTopLevelHandlers();
        _trackedTopLevel = tl;
        if (tl is Window w)
        {
            w.Opened += OnTrackedTopLevelOpened;
            w.Activated += OnTrackedTopLevelActivated;
            w.PositionChanged += OnTrackedTopLevelPositionChanged;
        }
        if (tl != null)
            tl.PropertyChanged += OnTrackedTopLevelPropertyChanged;
    }

    private void DetachTopLevelHandlers()
    {
        if (_trackedTopLevel is Window w)
        {
            w.Opened -= OnTrackedTopLevelOpened;
            w.Activated -= OnTrackedTopLevelActivated;
            w.PositionChanged -= OnTrackedTopLevelPositionChanged;
        }
        if (_trackedTopLevel != null)
            _trackedTopLevel.PropertyChanged -= OnTrackedTopLevelPropertyChanged;
        _trackedTopLevel = null;
    }

    private void OnTrackedTopLevelOpened(object? sender, EventArgs e)
    {
        SyncPollTimerState();
        UpdateRefreshRateForWindow();
        if (IsVisible)
            _requestNextFrame?.Invoke();
        SendResizeIfNeeded();
    }

    private void OnTrackedTopLevelActivated(object? sender, EventArgs e)
    {
        UpdateRefreshRateForWindow();
        SyncHostClipboardToWaylandAsync();
    }

    private void OnTrackedTopLevelPositionChanged(object? sender, PixelPointEventArgs e)
    {
        if (IsVisible)
            UpdateRefreshRateForWindow();
    }

    private void OnTrackedTopLevelPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == IsVisibleProperty || e.Property == Window.WindowStateProperty)
        {
            SyncPollTimerState();
            if (IsVisible && IsTopLevelVisible(_trackedTopLevel))
                _requestNextFrame?.Invoke();
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (_remoteChildPid <= 0 || IsVisible)
            _activeInstance = this;
        AttachTopLevelHandlers(TopLevel.GetTopLevel(this));
        SyncPollTimerState();
        UpdateRefreshRateForWindow();
        if (IsVisible)
            _requestNextFrame?.Invoke();
        SendResizeIfNeeded();
    }

    private void UpdateRefreshRateForWindow()
    {
        if (_wayland is null)
            return;
        Window? win = (_trackedTopLevel ?? TopLevel.GetTopLevel(this)) as Window;
        uint mhz = WaylandSessionAdapter.DetectDisplayRefreshMhz(win);
        if (mhz != _lastSentRefreshMhz)
        {
            _lastSentRefreshMhz = mhz;
            _wayland.SetRefreshMhz(mhz);
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        DetachTopLevelHandlers();
        if (_glViewport != null)
            _glViewport.IsVisible = false;
        if (_wayland is not null && _lastSentVisible != false)
        {
            _lastSentVisible = false;
            _wayland.SetVisible(false);
        }
        _resizeDebounceTimer?.Stop();
        if (_activeInstance == this)
            _activeInstance = null;
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        UpdateRefreshRateForWindow();
        SendResizeIfNeeded();
        if (_requestNextFrame != null)
            _requestNextFrame();
        else
            InvalidateVisual();
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_flash is null && _remoteChildPid <= 0 && _wayland is null)
            return;
        double scale = (_trackedTopLevel ?? TopLevel.GetTopLevel(this))?.RenderScaling ?? 1.0;
        Point p = e.GetPosition(this);
        (double x, double y) = GameInputAndViewportMapper.MapPointerPosition(
            p.X, p.Y, Bounds.Width, Bounds.Height, scale, _stretchToFill, _renderResolutionScale, _lastSentWidth, _lastSentHeight);
        if (_wayland is not null)
            _wayland.PointerMotion(x, y);
        else
            DispatchInput(new { input = "mouse_move", x, y });
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        _activeInstance = this;
        Focus();
        GameClicked?.Invoke();
        if (_flash is null && _remoteChildPid <= 0 && _wayland is null)
            return;

        double scale = (_trackedTopLevel ?? TopLevel.GetTopLevel(this))?.RenderScaling ?? 1.0;
        Point p = e.GetPosition(this);
        (double x, double y) = GameInputAndViewportMapper.MapPointerPosition(
            p.X, p.Y, Bounds.Width, Bounds.Height, scale, _stretchToFill, _renderResolutionScale, _lastSentWidth, _lastSentHeight);
        PointerUpdateKind kind = e.GetCurrentPoint(this).Properties.PointerUpdateKind;

        if (_wayland is not null)
        {
            UpdateRefreshRateForWindow();
            _wayland.PointerMotion(x, y);
            uint wlBtn = kind switch
            {
                PointerUpdateKind.RightButtonPressed => BtnRight,
                PointerUpdateKind.MiddleButtonPressed => BtnMiddle,
                _ => BtnLeft
            };
            _wayland.PointerButton(wlBtn, true);
            return;
        }

        DispatchInput(new { input = "mouse_move", x, y });
        string button = kind switch
        {
            PointerUpdateKind.RightButtonPressed => "right",
            PointerUpdateKind.MiddleButtonPressed => "middle",
            _ => "left"
        };
        DispatchInput(new { input = "mouse_btn", button, down = true });
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_flash is null && _remoteChildPid <= 0 && _wayland is null)
            return;
        PointerUpdateKind kind = e.GetCurrentPoint(this).Properties.PointerUpdateKind;
        if (_wayland is not null)
        {
            uint wlBtn = kind switch
            {
                PointerUpdateKind.RightButtonReleased => BtnRight,
                PointerUpdateKind.MiddleButtonReleased => BtnMiddle,
                _ => BtnLeft
            };
            _wayland.PointerButton(wlBtn, false);
            return;
        }
        string button = kind switch
        {
            PointerUpdateKind.RightButtonReleased => "right",
            PointerUpdateKind.MiddleButtonReleased => "middle",
            _ => "left"
        };
        DispatchInput(new { input = "mouse_btn", button, down = false });
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (_wayland is not null)
        {
            _wayland.PointerScroll(e.Delta.X * 15.0, e.Delta.Y * 15.0);
            return;
        }
        DispatchInput(new { input = "mouse_wheel", dx = e.Delta.X * 40.0, dy = e.Delta.Y * 40.0 });
    }

    protected override void OnGotFocus(FocusChangedEventArgs e)
    {
        base.OnGotFocus(e);
        _activeInstance = this;
        SyncHostClipboardToWaylandAsync();
    }

    protected override void OnLostFocus(FocusChangedEventArgs e)
    {
        base.OnLostFocus(e);
        if (_wayland is not null && _pressedEvdevKeys.Count > 0)
        {
            foreach (uint code in _pressedEvdevKeys)
                _wayland.Key(code, false);
            _pressedEvdevKeys.Clear();
        }
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        _glViewport?.Arrange(new Rect(finalSize));
        return base.ArrangeOverride(finalSize);
    }

    public bool StretchToFill
    {
        get => _stretchToFill;
        set
        {
            if (_stretchToFill == value)
                return;
            _stretchToFill = value;
            if (_glViewport is WaylandDmabufViewport dmaVp)
                dmaVp.StretchToFill = value;
            SendResizeIfNeeded();
        }
    }

    public double RenderResolutionScale
    {
        get => _renderResolutionScale;
        set
        {
            double clamped = Math.Clamp(value, 0.5, 1.0);
            if (Math.Abs(_renderResolutionScale - clamped) < 0.001)
                return;
            _renderResolutionScale = clamped;
            if (_glViewport is WaylandDmabufViewport dmaVp)
                dmaVp.ForceScaleToBounds = clamped < 0.999;
            SendResizeIfNeeded();
        }
    }

    private void SendResizeIfNeeded()
    {
        if ((_flash is null && _remoteChildPid <= 0 && _wayland is null) || !IsVisible)
            return;

        double renderScaling = (_trackedTopLevel ?? TopLevel.GetTopLevel(this))?.RenderScaling ?? 1.0;
        (int w, int h) = GameInputAndViewportMapper.ComputeRenderSurfaceSize(
            Bounds.Width, Bounds.Height, renderScaling, _stretchToFill, _renderResolutionScale);

        if (w <= 2 || h <= 2 || (w == _lastSentWidth && h == _lastSentHeight))
            return;

        if (_lastSentWidth <= 0 || _lastSentHeight <= 0)
        {
            _lastSentWidth = w;
            _lastSentHeight = h;
            if (_wayland is not null)
                _wayland.Resize((uint)w, (uint)h);
            else
                DispatchInput(new { input = "resize", w, h });
            return;
        }

        _pendingResizeW = w;
        _pendingResizeH = h;
        _resizeDebounceTimer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        _resizeDebounceTimer.Tick -= OnResizeDebounceTick;
        _resizeDebounceTimer.Tick += OnResizeDebounceTick;
        _resizeDebounceTimer.Stop();
        _resizeDebounceTimer.Start();
    }

    private void OnResizeDebounceTick(object? sender, EventArgs e)
    {
        _resizeDebounceTimer?.Stop();
        if ((_flash is null && _remoteChildPid <= 0 && _wayland is null) || !IsVisible)
            return;
        int w = _pendingResizeW;
        int h = _pendingResizeH;
        if (w <= 2 || h <= 2 || (w == _lastSentWidth && h == _lastSentHeight))
            return;
        _lastSentWidth = w;
        _lastSentHeight = h;
        if (_wayland is not null)
            _wayland.Resize((uint)w, (uint)h);
        else
            DispatchInput(new { input = "resize", w, h });
    }
}
