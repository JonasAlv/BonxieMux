using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Skua.App.Avalonia.Services.Host;
using Skua.Shared.Avalonia.Controls.Icons;
using Skua.Shared.Avalonia.Theming;
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace Skua.App.Avalonia.Controls;

public partial class HostStatusBarControl : UserControl
{
    private static readonly ConditionalWeakTable<AvaloniaObject, Dictionary<AvaloniaProperty, string>> s_boundTokenKeys = new();

    public event EventHandler? ButlerClicked;
    public event EventHandler? WatchdogClicked;
    public event EventHandler? LocationClicked;
    public event EventHandler? ScriptClicked;
    public event EventHandler? AutoClicked;
    public event EventHandler? HeadlessClicked;
    public event EventHandler? GridLayoutClicked;
    public event EventHandler? GameSizeClicked;

    public HostStatusBarControl()
    {
        InitializeComponent();
    }

    public void ApplySnapshot(HostStatusSnapshot snapshot)
    {
        ApplyItem(snapshot.Butler, StatusButlerButton, StatusButlerIcon, StatusButlerText);
        ApplyItem(snapshot.Watchdog, StatusWatchdogButton, StatusWatchdogIcon, StatusWatchdogText);
        ApplyItem(snapshot.Location, StatusLocationButton, StatusLocationIcon, StatusLocationText);
        ApplyItem(snapshot.Script, StatusScriptButton, StatusScriptIcon, StatusScriptText);
        SetVisibleIfChanged(StatusAutoButton, snapshot.IsAutoVisible);
        ApplyItem(snapshot.Headless, StatusHeadlessButton, StatusHeadlessIcon, StatusHeadlessText);
        ApplyItem(snapshot.GridLayout, StatusGridLayoutButton, StatusGridLayoutIcon, StatusGridLayoutText);
        ApplyItem(snapshot.GameSize, StatusGameSizeButton, StatusGameSizeIcon, StatusGameSizeText);
    }

    private static void ApplyItem(HostStatusItemState state, Button btn, Codicon icon, TextBlock text)
    {
        SetVisibleIfChanged(btn, state.IsVisible);
        if (!state.IsVisible)
            return;

        if (icon.Kind != state.Icon)
            icon.Kind = state.Icon;
        BindTokenIfChanged(icon, Codicon.ForegroundProperty, state.IconBrushToken);
        BindTokenIfChanged(text, TextBlock.ForegroundProperty, state.TextBrushToken);
        if (!string.Equals(text.Text, state.Text, StringComparison.Ordinal))
            text.Text = state.Text;
        if (!string.Equals(ToolTip.GetTip(btn) as string, state.Tooltip, StringComparison.Ordinal))
            ToolTip.SetTip(btn, state.Tooltip);
    }

    public static void ApplyScriptDot(Border dot, bool visible, bool isPaused, string? tip)
    {
        SetVisibleIfChanged(dot, visible);
        if (visible)
            BindTokenIfChanged(dot, Border.BackgroundProperty, isPaused ? UiTokens.SkuaWarningBrush : UiTokens.SkuaSuccessBrush);
        if (!string.Equals(ToolTip.GetTip(dot) as string, tip, StringComparison.Ordinal))
            ToolTip.SetTip(dot, tip);
    }

    private static void BindTokenIfChanged(AvaloniaObject target, AvaloniaProperty property, string tokenKey)
    {
        Dictionary<AvaloniaProperty, string> map = s_boundTokenKeys.GetOrCreateValue(target);
        if (map.TryGetValue(property, out string? existing) && string.Equals(existing, tokenKey, StringComparison.Ordinal))
            return;
        map[property] = tokenKey;
        UiTokens.Bind(target, property, tokenKey);
    }

    private static void SetVisibleIfChanged(Visual visual, bool visible)
    {
        if (visual.IsVisible != visible)
            visual.IsVisible = visible;
    }

    private void OnButlerClick(object? sender, RoutedEventArgs e) => ButlerClicked?.Invoke(this, EventArgs.Empty);
    private void OnWatchdogClick(object? sender, RoutedEventArgs e) => WatchdogClicked?.Invoke(this, EventArgs.Empty);
    private void OnLocationClick(object? sender, RoutedEventArgs e) => LocationClicked?.Invoke(this, EventArgs.Empty);
    private void OnScriptClick(object? sender, RoutedEventArgs e) => ScriptClicked?.Invoke(this, EventArgs.Empty);
    private void OnAutoClick(object? sender, RoutedEventArgs e) => AutoClicked?.Invoke(this, EventArgs.Empty);
    private void OnHeadlessClick(object? sender, RoutedEventArgs e) => HeadlessClicked?.Invoke(this, EventArgs.Empty);
    private void OnGridLayoutClick(object? sender, RoutedEventArgs e) => GridLayoutClicked?.Invoke(this, EventArgs.Empty);
    private void OnGameSizeClick(object? sender, RoutedEventArgs e) => GameSizeClicked?.Invoke(this, EventArgs.Empty);
}
