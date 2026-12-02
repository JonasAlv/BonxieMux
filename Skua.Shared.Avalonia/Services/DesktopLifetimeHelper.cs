using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using System;
using System.Linq;
using System.Threading.Tasks;

namespace Skua.Shared.Avalonia.Services;

internal static class DesktopLifetimeHelper
{
    internal static Window? GetActiveWindow(Window? exclude = null, bool requireOnScreen = false)
    {
        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop)
            return null;

        bool IsEligible(Window w) =>
            w != exclude && w.IsVisible && (!requireOnScreen || w.Position.X > -10000);

        Window? active = desktop.Windows.FirstOrDefault(w => w.IsActive && IsEligible(w));
        if (active is not null)
            return active;

        Window? visible = desktop.Windows.LastOrDefault(IsEligible);
        if (visible is not null)
            return visible;

        Window? main = desktop.MainWindow;
        if (main is null || main == exclude)
            return null;

        return !requireOnScreen || (main.IsVisible && main.Position.X > -10000) ? main : null;
    }

    internal static T? RunOnUIThread<T>(Func<Task<T?>> action)
    {
        if (!Dispatcher.UIThread.CheckAccess())
            return Dispatcher.UIThread.InvokeAsync(() => RunOnUIThread(action)).GetAwaiter().GetResult();

        Task<T?> task = action();
        if (!task.IsCompleted)
        {
            DispatcherFrame frame = new();
            task.ContinueWith(_ => Dispatcher.UIThread.Post(() => frame.Continue = false), TaskScheduler.Default);
            Dispatcher.UIThread.PushFrame(frame);
        }

        return task.GetAwaiter().GetResult();
    }
}
