using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input.Platform;
using Avalonia.Threading;
using Skua.Core.Interfaces;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading.Tasks;

namespace Skua.Shared.Avalonia.Services;

public class ClipboardService : IClipboardService
{
    private readonly ConcurrentDictionary<string, object> _data = new();

    public void SetText(string text)
    {
        if (Dispatcher.UIThread.CheckAccess())
        {
            _ = GetClipboard()?.SetTextAsync(text);
            return;
        }

        Dispatcher.UIThread.Post(() => _ = GetClipboard()?.SetTextAsync(text));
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
        if (!Dispatcher.UIThread.CheckAccess())
            return Dispatcher.UIThread.InvokeAsync(GetTextAsync).GetAwaiter().GetResult() ?? string.Empty;

        // Pump a nested DispatcherFrame so Avalonia's async clipboard continuation can run without deadlocking the UI thread.
        DispatcherFrame frame = new();
        string? result = null;
        Task<string?> task = GetTextAsync();
        task.ContinueWith(
            t =>
            {
                if (t.IsCompletedSuccessfully)
                    result = t.Result;
                frame.Continue = false;
            },
            TaskScheduler.Default);
        Dispatcher.UIThread.PushFrame(frame);
        return result ?? string.Empty;
    }

    private static async Task<string?> GetTextAsync()
    {
        global::Avalonia.Input.Platform.IClipboard? clipboard = GetClipboard();
        return clipboard is null ? null : await clipboard.TryGetTextAsync();
    }

    private static global::Avalonia.Input.Platform.IClipboard? GetClipboard()
    {
        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop)
            return null;

        Window? target = desktop.Windows.FirstOrDefault(w => w.IsActive && w.IsVisible)
            ?? desktop.Windows.FirstOrDefault(w => w.IsVisible)
            ?? desktop.MainWindow;
        return target is null ? null : TopLevel.GetTopLevel(target)?.Clipboard;
    }
}
