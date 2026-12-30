using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform;
using Avalonia.Threading;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace Skua.App.Avalonia.Controls;

/// <summary>
/// Adapter owning the native Wayland DMA-BUF host lifecycle, display output refresh probing,
/// and unmanaged clipboard/cursor callbacks behind a single seam for <see cref="GameHost"/>.
/// </summary>
internal sealed unsafe class WaylandSessionAdapter : IDisposable
{
    private static readonly ConcurrentDictionary<int, (IntPtr Handle, string Socket)> s_pendingHosts = new();
    private static readonly ConcurrentDictionary<IntPtr, byte> s_liveHosts = new();
    private static readonly object s_liveHostsGate = new();
    private static (PixelRect Bounds, uint RefreshMhz)[] s_cachedOutputs = Array.Empty<(PixelRect, uint)>();
    private static volatile bool s_uncapped = ReadInitialUncapped();
    private static volatile bool s_interpolation = ReadInitialInterpolation();

    private static readonly Cursor s_cursorHidden = new(StandardCursorType.None);
    private static readonly Cursor s_cursorHand = new(StandardCursorType.Hand);
    private static readonly Cursor s_cursorIBeam = new(StandardCursorType.Ibeam);
    private static readonly Cursor s_cursorGrab = new(StandardCursorType.DragMove);
    private static readonly Cursor s_cursorCross = new(StandardCursorType.Cross);
    private static readonly Cursor s_cursorWait = new(StandardCursorType.Wait);
    private static readonly Cursor s_cursorNo = new(StandardCursorType.No);
    private static readonly Cursor s_cursorHelp = new(StandardCursorType.Help);

    private IntPtr _handle;
    private GCHandle _callbackHandle;
    private Action<string>? _onClipboardCopy;
    private Action<Cursor>? _onCursorShape;

    public IntPtr Handle => _handle;
    public string SocketName { get; }

    private WaylandSessionAdapter(IntPtr handle, string socketName)
    {
        _handle = handle;
        SocketName = socketName;
    }

    private static string GetRuffleConfigDir()
    {
        string? xdg = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
        string configRoot = !string.IsNullOrEmpty(xdg)
            ? xdg
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");
        return Path.Combine(configRoot, "ruffle");
    }

    private static bool ReadInitialUncapped()
    {
        try
        {
            string path = Path.Combine(GetRuffleConfigDir(), "mugetsu-uncapped.txt");
            return File.Exists(path) && File.ReadAllText(path).Trim().Equals("on", StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    private static bool ReadInitialInterpolation()
    {
        try
        {
            return File.Exists(Path.Combine(GetRuffleConfigDir(), "mugetsu-interpolation.txt"));
        }
        catch { return false; }
    }

    public static void SetAllUncapped(bool uncapped)
    {
        s_uncapped = uncapped;
        byte flag = uncapped ? (byte)1 : (byte)0;
        lock (s_liveHostsGate)
        {
            foreach (IntPtr handle in s_liveHosts.Keys)
            {
                try { BonxieWaylandNative.SetUncapped(handle, flag); } catch { }
            }
        }
    }

    public static void SetAllInterpolation(bool enabled)
    {
        s_interpolation = enabled;
        byte flag = enabled ? (byte)1 : (byte)0;
        lock (s_liveHostsGate)
        {
            foreach (IntPtr handle in s_liveHosts.Keys)
            {
                try { BonxieWaylandNative.SetInterpolation(handle, flag); } catch { }
            }
        }
    }

    public static uint DetectDisplayRefreshMhz(Window? window = null)
    {
        (PixelRect Bounds, uint RefreshMhz)[] outputs = GetDisplayOutputs();
        if (outputs.Length == 0)
            return 60_000;

        if (window != null)
        {
            Screen? screen = window.Screens?.ScreenFromWindow(window) ?? window.Screens?.Primary;
            if (screen != null)
            {
                PixelRect sb = screen.Bounds;
                for (int i = 0; i < outputs.Length; i++)
                    if (outputs[i].Bounds == sb)
                        return outputs[i].RefreshMhz;
                PixelPoint center = sb.Center;
                for (int i = 0; i < outputs.Length; i++)
                    if (outputs[i].Bounds.Contains(center))
                        return outputs[i].RefreshMhz;
                for (int i = 0; i < outputs.Length; i++)
                    if (outputs[i].Bounds.Intersects(sb))
                        return outputs[i].RefreshMhz;
            }
        }

        return outputs[0].RefreshMhz;
    }

    private static (PixelRect Bounds, uint RefreshMhz)[] GetDisplayOutputs()
    {
        if (s_cachedOutputs.Length > 0)
            return s_cachedOutputs;

        var list = new List<(PixelRect Bounds, uint RefreshMhz)>();
        try
        {
            const int MaxOutputs = 16;
            BonxieOutputInfo* buf = stackalloc BonxieOutputInfo[MaxOutputs];
            int count = BonxieWaylandNative.QueryOutputs(buf, MaxOutputs);
            for (int i = 0; i < count; i++)
            {
                uint mhz = Math.Clamp(buf[i].RefreshMhz, 24_000u, 360_000u);
                list.Add((new PixelRect(buf[i].X, buf[i].Y, buf[i].Width, buf[i].Height), mhz));
            }
        }
        catch { }

        if (list.Count > 0)
            s_cachedOutputs = list.ToArray();
        return s_cachedOutputs;
    }

    public static (IntPtr Handle, string Socket) CreateForChild(uint width = 1280, uint height = 720)
    {
        try
        {
            bool enableDmabuf = !string.Equals(Environment.GetEnvironmentVariable("BONXIE_WL_DISABLE_DMABUF"), "1", StringComparison.Ordinal)
            && new Skua.App.Avalonia.Services.MugetsuConfigStore().ReadGraphicsApiIndex() != 1;
        var (handle, socket) = BonxieWaylandNative.StartHost(width, height, enableDmabuf);
            if (handle != IntPtr.Zero)
            {
                lock (s_liveHostsGate)
                {
                    s_liveHosts[handle] = 0;
                    BonxieWaylandNative.SetRefreshMhz(handle, DetectDisplayRefreshMhz());
                    BonxieWaylandNative.SetUncapped(handle, s_uncapped ? (byte)1 : (byte)0);
                    BonxieWaylandNative.SetInterpolation(handle, s_interpolation ? (byte)1 : (byte)0);
                }
            }
            return (handle, socket);
        }
        catch
        {
            return (IntPtr.Zero, string.Empty);
        }
    }

    public static void RegisterPending(int childPid, IntPtr handle, string socket)
    {
        if (handle != IntPtr.Zero && childPid > 0)
            s_pendingHosts[childPid] = (handle, socket);
    }

    public static void ReleasePending(IntPtr handle)
    {
        if (handle != IntPtr.Zero)
        {
            lock (s_liveHostsGate)
            {
                s_liveHosts.TryRemove(handle, out _);
                try { BonxieWaylandNative.Stop(handle); } catch { }
            }
        }
    }

    public static void ReleasePendingByPid(int childPid)
    {
        if (childPid > 0 && s_pendingHosts.TryRemove(childPid, out var pending))
            ReleasePending(pending.Handle);
    }

    public static void ReleaseAllPending()
    {
        foreach (int pid in s_pendingHosts.Keys)
        {
            if (s_pendingHosts.TryRemove(pid, out var pending))
                ReleasePending(pending.Handle);
        }
    }

    public static WaylandSessionAdapter? TryAcquire(int remoteChildPid)
    {
        if (remoteChildPid <= 0)
        {
            if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("BONXIE_WL_DISPLAY")))
                return null;

            var (handle, socket) = CreateForChild(1280, 720);
            if (handle == IntPtr.Zero)
                return null;

            if (!string.IsNullOrEmpty(socket))
                Environment.SetEnvironmentVariable("BONXIE_WL_DISPLAY", socket);

            return new WaylandSessionAdapter(handle, socket);
        }

        if (s_pendingHosts.TryRemove(remoteChildPid, out var pending) && pending.Handle != IntPtr.Zero)
            return new WaylandSessionAdapter(pending.Handle, pending.Socket);

        return null;
    }

    public void AttachCallbacks(Action<string> onClipboardCopy, Action<Cursor> onCursorShape)
    {
        if (_handle == IntPtr.Zero || _callbackHandle.IsAllocated)
            return;

        _onClipboardCopy = onClipboardCopy;
        _onCursorShape = onCursorShape;
        _callbackHandle = GCHandle.Alloc(this);
        nuint userData = (nuint)GCHandle.ToIntPtr(_callbackHandle);
        BonxieWaylandNative.SetClipboardCallback(_handle, &OnNativeClipboardCopy, userData);
        BonxieWaylandNative.SetCursorShapeCallback(_handle, &OnNativeCursorShape, userData);
    }

    public void SetVisible(bool visible)
    {
        if (_handle != IntPtr.Zero)
            BonxieWaylandNative.SetVisible(_handle, visible ? (byte)1 : (byte)0);
    }

    public void SetRefreshMhz(uint mhz)
    {
        if (_handle != IntPtr.Zero)
            BonxieWaylandNative.SetRefreshMhz(_handle, mhz);
    }

    public void Resize(uint width, uint height)
    {
        if (_handle != IntPtr.Zero)
            BonxieWaylandNative.Resize(_handle, width, height);
    }

    public void NotifyPresented(ulong seq)
    {
        if (_handle == IntPtr.Zero)
            return;
        if (seq != 0)
            BonxieWaylandNative.NotifyPresentedSeq(_handle, seq);
        else
            BonxieWaylandNative.NotifyPresented(_handle);
    }

    public void SetClipboard(string text)
    {
        if (_handle != IntPtr.Zero)
            BonxieWaylandNative.SetClipboard(_handle, text);
    }

    public void PointerMotion(double x, double y)
    {
        if (_handle != IntPtr.Zero)
            BonxieWaylandNative.PointerMotion(_handle, x, y);
    }

    public void PointerButton(uint button, bool pressed)
    {
        if (_handle != IntPtr.Zero)
            BonxieWaylandNative.PointerButton(_handle, button, pressed ? (byte)1 : (byte)0);
    }

    public void PointerScroll(double dx, double dy)
    {
        if (_handle != IntPtr.Zero)
            BonxieWaylandNative.PointerScroll(_handle, dx, dy);
    }

    public void Key(uint evdevCode, bool pressed)
    {
        if (_handle != IntPtr.Zero)
            BonxieWaylandNative.Key(_handle, evdevCode, pressed ? (byte)1 : (byte)0);
    }

    private static Cursor MapCursorShape(uint shape) => shape switch
    {
        0 => s_cursorHidden,
        2 => s_cursorHand,
        3 => s_cursorIBeam,
        4 => s_cursorGrab,
        5 => s_cursorCross,
        6 => s_cursorWait,
        7 => s_cursorNo,
        8 => s_cursorHelp,
        _ => Cursor.Default
    };

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnNativeCursorShape(nuint userData, uint shape)
    {
        try
        {
            if (userData == 0)
                return;
            GCHandle handle = GCHandle.FromIntPtr((IntPtr)userData);
            if (handle.Target is not WaylandSessionAdapter adapter || adapter._onCursorShape is null)
                return;
            Cursor cursor = MapCursorShape(shape);
            Action<Cursor> callback = adapter._onCursorShape;
            Dispatcher.UIThread.Post(() => callback(cursor));
        }
        catch { }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnNativeClipboardCopy(nuint userData, byte* utf8Ptr, nuint len)
    {
        try
        {
            if (userData == 0)
                return;
            GCHandle handle = GCHandle.FromIntPtr((IntPtr)userData);
            if (handle.Target is not WaylandSessionAdapter adapter || adapter._onClipboardCopy is null)
                return;
            string text = (utf8Ptr != null && len > 0)
                ? Encoding.UTF8.GetString(utf8Ptr, (int)Math.Min(len, 4 * 1024 * 1024))
                : string.Empty;
            Action<string> callback = adapter._onClipboardCopy;
            Dispatcher.UIThread.Post(() =>
            {
                try
                {
                    callback(text);
                    adapter.SetClipboard(text);
                }
                catch { }
            });
        }
        catch { }
    }

    public void Dispose()
    {
        IntPtr h = _handle;
        _handle = IntPtr.Zero;
        if (h != IntPtr.Zero)
        {
            lock (s_liveHostsGate)
            {
                BonxieWaylandNative.SetClipboardCallback(h, null, 0);
                BonxieWaylandNative.SetCursorShapeCallback(h, null, 0);
                s_liveHosts.TryRemove(h, out _);
                try { BonxieWaylandNative.Stop(h); } catch { }
            }
        }
        if (_callbackHandle.IsAllocated)
        {
            _callbackHandle.Free();
            _callbackHandle = default;
        }
        _onClipboardCopy = null;
        _onCursorShape = null;
    }
}
