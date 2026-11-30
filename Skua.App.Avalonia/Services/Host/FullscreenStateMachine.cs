using Avalonia.Controls;
using System;

namespace Skua.App.Avalonia.Services.Host;

/// <summary>
/// Shared Fullscreen / Game-Only transition state machine for both docked and detached host windows.
/// </summary>
internal sealed class FullscreenStateMachine
{
    public bool GameOnly { get; private set; }
    private bool _gameOnlySetFullScreen;
    private WindowState _stateBeforeFullScreen = WindowState.Normal;

    public void ToggleFullScreen(Window window, Action<bool> applyGameOnly, bool keepGameOnly = false)
    {
        bool wasGameOnly = GameOnly && !keepGameOnly;
        if (wasGameOnly)
            _gameOnlySetFullScreen = false;

        if (window.WindowState == WindowState.FullScreen)
        {
            window.WindowState = (_stateBeforeFullScreen == WindowState.FullScreen || _stateBeforeFullScreen == WindowState.Minimized)
                ? WindowState.Normal
                : _stateBeforeFullScreen;
            if (wasGameOnly)
                SetGameOnly(false, applyGameOnly);
            return;
        }

        _stateBeforeFullScreen = window.WindowState == WindowState.Minimized ? WindowState.Normal : window.WindowState;
        window.WindowState = WindowState.FullScreen;
        if (wasGameOnly)
            SetGameOnly(false, applyGameOnly);
    }

    public void ToggleGameOnly(Window window, Action<bool> applyGameOnly)
    {
        if (GameOnly)
        {
            if (_gameOnlySetFullScreen && window.WindowState == WindowState.FullScreen)
                ToggleFullScreen(window, applyGameOnly, keepGameOnly: true);
            _gameOnlySetFullScreen = false;
            SetGameOnly(false, applyGameOnly);
            return;
        }

        _gameOnlySetFullScreen = window.WindowState != WindowState.FullScreen;
        if (_gameOnlySetFullScreen)
            ToggleFullScreen(window, applyGameOnly, keepGameOnly: true);
        SetGameOnly(true, applyGameOnly);
    }

    private void SetGameOnly(bool on, Action<bool> applyGameOnly)
    {
        GameOnly = on;
        applyGameOnly(on);
    }
}
