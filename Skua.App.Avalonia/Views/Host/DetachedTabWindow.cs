using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Skua.App.Avalonia.Controls;
using Skua.App.Avalonia.Services.Host;
using Skua.Shared.Avalonia.Controls.Icons;
using Skua.Shared.Avalonia.Controls.Shell;
using System;

namespace Skua.App.Avalonia.Views;

/// <summary>
/// Self-contained detached tab window shell replacing 4 parallel host dictionaries.
/// </summary>
internal sealed class DetachedTabWindow
{
    public required IntPtr ChildHwnd { get; init; }
    public required int ChildPid { get; init; }
    public required Window Window { get; init; }
    public required Grid Layout { get; init; }
    public required WindowTitleBar TitleBar { get; init; }
    public required ContentControl ViewportHost { get; init; }
    public required Grid ViewportContainer { get; init; }
    public required GameHost Viewport { get; init; }
    public required Border HeadlessOverlay { get; init; }
    public required TabbedHostWindow.QuickBarControls QuickBar { get; init; }

    public Border? StatusBarBorder { get; set; }
    public Codicon? ButlerIcon { get; set; }
    public TextBlock? ButlerText { get; set; }
    public Button? ButlerButton { get; set; }
    public Codicon? WatchdogIcon { get; set; }
    public TextBlock? WatchdogText { get; set; }
    public Button? WatchdogButton { get; set; }
    public Codicon? LocationIcon { get; set; }
    public TextBlock? LocationText { get; set; }
    public Button? LocationButton { get; set; }
    public Codicon? ScriptIcon { get; set; }
    public TextBlock? ScriptText { get; set; }
    public Button? ScriptButton { get; set; }
    public Button? AutoButton { get; set; }
    public Codicon? HeadlessIcon { get; set; }
    public TextBlock? HeadlessText { get; set; }
    public Button? HeadlessButton { get; set; }
    public TextBlock? GameSizeText { get; set; }
    public Button? GameSizeButton { get; set; }
    public bool StretchGame { get; set; } = true;

    private readonly FullscreenStateMachine _fullscreen = new();

    public bool GameOnly => _fullscreen.GameOnly;

    public void ApplyViewportSizing()
    {
        if (StretchGame || GameOnly)
        {
            ViewportContainer.Width = double.NaN;
            ViewportContainer.Height = double.NaN;
            ViewportContainer.HorizontalAlignment = HorizontalAlignment.Stretch;
            ViewportContainer.VerticalAlignment = VerticalAlignment.Stretch;
            return;
        }

        double cw = ViewportHost.Bounds.Width;
        double ch = ViewportHost.Bounds.Height;
        if (cw <= 1 || ch <= 1)
            return;

        var (_, _, targetW, targetH) = ViewportSizingCalculator.ComputeFitRect(cw, ch);
        ViewportContainer.HorizontalAlignment = HorizontalAlignment.Center;
        ViewportContainer.VerticalAlignment = VerticalAlignment.Center;
        ViewportContainer.Width = targetW;
        ViewportContainer.Height = targetH;
    }

    public void ToggleFullScreen() => _fullscreen.ToggleFullScreen(Window, ApplyGameOnly);

    public void ToggleGameOnly() => _fullscreen.ToggleGameOnly(Window, ApplyGameOnly);

    private void ApplyGameOnly(bool on)
    {
        Layout.RowDefinitions = on ? new RowDefinitions("0,*,0") : new RowDefinitions("Auto,*,Auto");
        TitleBar.IsVisible = !on;
        if (StatusBarBorder != null)
            StatusBarBorder.IsVisible = !on;
        ApplyViewportSizing();
        if (!on)
        {
            TitleBar.InvalidateMeasure();
            TitleBar.InvalidateVisual();
        }
    }

    public void Raise()
    {
        if (Window.WindowState == WindowState.Minimized)
            Window.WindowState = WindowState.Normal;
        Window.Activate();
    }

    public void ReleaseAndClose()
    {
        ViewportContainer.Children.Clear();
        ViewportHost.Content = null;
        try { Window.Close(); } catch { }
    }
}
