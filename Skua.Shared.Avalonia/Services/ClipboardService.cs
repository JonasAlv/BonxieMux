using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Threading;
using Skua.Core.Interfaces;
using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading.Tasks;

namespace Skua.Shared.Avalonia.Services;

public class ClipboardService : IClipboardService
{
    private readonly ConcurrentDictionary<string, object> _data = new();

    public void SetText(string text)
    {
        if (Dispatcher.UIThread.CheckAccess())
        {
            _ = SetTextCoreAsync(text);
            return;
        }

        Dispatcher.UIThread.Post(() => _ = SetTextCoreAsync(text));
    }

    private static async Task SetTextCoreAsync(string text)
    {
        try
        {
            if (GetClipboard() is { } clipboard)
                await clipboard.SetTextAsync(text);
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[ClipboardService] SetText failed: {ex.Message}");
        }
    }

    public void SetData(string format, object data)
    {
        _data[format] = data;
    }

    public object GetData(string format)
    {
        return _data.TryGetValue(format, out object? value) ? value : string.Empty;
    }

    public string GetText()
    {
        return DesktopLifetimeHelper.RunOnUIThread(GetTextAsync) ?? string.Empty;
    }

    private static async Task<string?> GetTextAsync()
    {
        try
        {
            IClipboard? clipboard = GetClipboard();
            return clipboard is null ? null : await clipboard.TryGetTextAsync();
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[ClipboardService] GetText failed: {ex.Message}");
            return null;
        }
    }

    private static IClipboard? GetClipboard()
    {
        Window? target = DesktopLifetimeHelper.GetActiveWindow();
        return target is null ? null : TopLevel.GetTopLevel(target)?.Clipboard;
    }
}
