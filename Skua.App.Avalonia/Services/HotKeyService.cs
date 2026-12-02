using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Skua.App.Avalonia.Services.HotKeys;
using Skua.Core.Interfaces;
using Skua.Core.Messaging;
using Skua.Core.Models;
using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Linq;

namespace Skua.App.Avalonia.Services;

/// <summary>
/// Deep hotkey module owning default binding seeding, settings parsing, gesture matching,
/// and Avalonia <see cref="Window.KeyDownEvent"/> dispatch.
/// </summary>
public class HotKeyService : IHotKeyService, IDisposable
{
    private sealed record ActiveHotKeyBinding(string Binding, IRelayCommand Command, Key Key, KeyModifiers Modifiers);

    private static readonly (string Action, string DefaultGesture)[] s_initialDefaults =
    [
        ("ToggleScript", "F5"),
        ("OpenBank", "F2"),
        ("LoadScript", "F4"),
        ("ToggleLagKiller", "F6"),
        ("OpenConsole", "Ctrl+Shift+C"),
        ("SearchScripts", "Ctrl+Shift+F"),
        ("OpenCommandPalette", "Ctrl+K"),
        ("OpenQuickLaunch", "Ctrl+Shift+L"),
        ("ToggleFullscreen", "F11"),
        ("ToggleGameFullScreen", "Shift+F11")
    ];

    private static readonly (string Action, string DefaultGesture)[] s_requiredDefaults =
    [
        ("OpenBank", "F2"),
        ("OpenCommandPalette", "Ctrl+K"),
        ("OpenQuickLaunch", "Ctrl+Shift+L"),
        ("ToggleFullscreen", "F11"),
        ("ToggleGameFullScreen", "Shift+F11")
    ];

    private readonly Dictionary<string, IRelayCommand> _hotKeys;
    private readonly ISettingsService _settingsService;
    private readonly object _lock = new();
    private ActiveHotKeyBinding[] _bindings = Array.Empty<ActiveHotKeyBinding>();
    private Window? _mainWindow;
    private volatile bool _disposed;

    public HotKeyService(Dictionary<string, IRelayCommand> hotKeys, ISettingsService settingsService)
    {
        _hotKeys = hotKeys;
        _settingsService = settingsService;
    }

    public void Reload()
    {
        if (_disposed)
            return;

        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(Reload, DispatcherPriority.Normal);
            return;
        }

        _settingsService.ReloadSettings();
        StringCollection hotkeys = _settingsService.Get<StringCollection>("HotKeys") ?? new StringCollection();
        EnsureDefaultBindingsExist(hotkeys);
        _settingsService.Set("HotKeys", hotkeys);

        AttachMainWindow();
        ReloadBindings(hotkeys, global::Skua.Core.AppStartup.HotKeys.GetRegistry());
    }

    public List<T> GetHotKeys<T>()
        where T : IHotKey, new()
    {
        StringCollection hotkeys = _settingsService.Get<StringCollection>("HotKeys") ?? new StringCollection();
        EnsureDefaultBindingsExist(hotkeys);

        Dictionary<string, IRelayCommand> registeredActions = global::Skua.Core.AppStartup.HotKeys.GetRegistry();
        List<T> parsed = [];
        StringCollection cleaned = new();

        foreach (string? hk in hotkeys)
        {
            if (!TrySplitEntry(hk, out string binding, out string gesture))
                continue;

            if (!_hotKeys.ContainsKey(binding) && !registeredActions.ContainsKey(binding))
                continue;

            string displayGesture = string.IsNullOrWhiteSpace(gesture) ? HotKeyGestureCodec.Unassigned : gesture;
            cleaned.Add($"{binding}|{displayGesture}");
            parsed.Add(new()
            {
                Binding = binding,
                Title = global::Skua.Core.AppStartup.HotKeys.GetFormattedTitle(binding),
                KeyGesture = displayGesture
            });
        }

        if (parsed.Count == 0)
        {
            EnsureDefaultBindingsExist(cleaned);
            foreach (string? hk in cleaned)
            {
                if (!TrySplitEntry(hk, out string binding, out string gesture))
                    continue;

                if (_hotKeys.ContainsKey(binding) || registeredActions.ContainsKey(binding))
                {
                    parsed.Add(new()
                    {
                        Binding = binding,
                        Title = global::Skua.Core.AppStartup.HotKeys.GetFormattedTitle(binding),
                        KeyGesture = gesture
                    });
                }
            }
        }

        _settingsService.Set("HotKeys", cleaned);
        return parsed;
    }

    public IReadOnlyDictionary<string, string> GetGestureMap()
    {
        StringCollection? hotkeys = _settingsService.Get<StringCollection>("HotKeys");
        Dictionary<string, string> map = new(StringComparer.OrdinalIgnoreCase);
        if (hotkeys is null)
            return map;

        foreach (string? entry in hotkeys)
        {
            if (TrySplitEntry(entry, out string action, out string gesture) && gesture.Length > 0)
                map[action] = gesture;
        }

        return map;
    }

    public List<string> GetAvailableHotKeyBindings() => _hotKeys.Keys
        .Concat(global::Skua.Core.AppStartup.HotKeys.GetRegistry().Keys)
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToList();

    public HotKey? ParseToHotKey(string keyGesture)
        => HotKeyGestureCodec.ToCoreHotKey(keyGesture);

    public void AttachMainWindow(Window? window = null)
    {
        Window? target = window ?? (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow;
        if (target is null)
            return;

        if (!ReferenceEquals(_mainWindow, target))
        {
            if (_mainWindow is not null)
                _mainWindow.RemoveHandler(InputElement.KeyDownEvent, MainWindowOnKeyDown);

            _mainWindow = target;
            _mainWindow.RemoveHandler(InputElement.KeyDownEvent, MainWindowOnKeyDown);
            _mainWindow.AddHandler(InputElement.KeyDownEvent, MainWindowOnKeyDown, RoutingStrategies.Tunnel, handledEventsToo: true);
        }
    }

    private void ReloadBindings(StringCollection hotkeys, IReadOnlyDictionary<string, IRelayCommand> fallbackCommands)
    {
        List<ActiveHotKeyBinding> active = [];

        foreach (string? entry in hotkeys)
        {
            if (!TrySplitEntry(entry, out string binding, out string gesture))
                continue;

            if (!_hotKeys.TryGetValue(binding, out IRelayCommand? command) &&
                !fallbackCommands.TryGetValue(binding, out command))
                continue;

            if (command is null ||
                string.IsNullOrWhiteSpace(gesture) ||
                gesture.Equals(HotKeyGestureCodec.Unassigned, StringComparison.OrdinalIgnoreCase))
                continue;

            ParsedKeyGesture? parsed = HotKeyGestureCodec.Parse(gesture);
            if (parsed is null)
            {
                StrongReferenceMessenger.Default.Send<HotKeyErrorMessage>(new(binding));
                continue;
            }

            active.Add(new ActiveHotKeyBinding(binding, command, parsed.Key, parsed.Modifiers));
        }

        lock (_lock)
            _bindings = active.ToArray();
    }

    private bool TryMatch(Key key, KeyModifiers rawModifiers, out ActiveHotKeyBinding? match)
    {
        ActiveHotKeyBinding[] snapshot;
        lock (_lock)
            snapshot = _bindings;

        if (snapshot.Length == 0)
        {
            match = null;
            return false;
        }

        KeyModifiers modifiers = HotKeyGestureCodec.NormalizeModifiers(rawModifiers);
        foreach (ActiveHotKeyBinding binding in snapshot)
        {
            if (binding.Modifiers == modifiers && HotKeyGestureCodec.IsKeyMatch(binding.Key, key))
            {
                match = binding;
                return true;
            }
        }

        match = null;
        return false;
    }

    private static void EnsureDefaultBindingsExist(StringCollection hotkeys)
    {
        if (hotkeys.Count == 0)
        {
            foreach ((string action, string gesture) in s_initialDefaults)
                hotkeys.Add($"{action}|{gesture}");
            return;
        }

        foreach ((string action, string gesture) in s_requiredDefaults)
        {
            if (!HasBinding(hotkeys, action))
                hotkeys.Add($"{action}|{gesture}");
        }
    }

    private static bool TrySplitEntry(string? entry, out string binding, out string gesture)
    {
        binding = string.Empty;
        gesture = string.Empty;
        if (string.IsNullOrWhiteSpace(entry))
            return false;

        int sep = entry.IndexOf('|');
        if (sep < 0)
        {
            binding = entry.Trim();
            return binding.Length > 0;
        }

        binding = entry[..sep].Trim();
        gesture = entry[(sep + 1)..].Trim();
        return binding.Length > 0;
    }

    private static bool HasBinding(StringCollection hotkeys, string name)
    {
        foreach (string? item in hotkeys)
        {
            if (TrySplitEntry(item, out string binding, out _) &&
                binding.Equals(name, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    private void MainWindowOnKeyDown(object? sender, KeyEventArgs e)
    {
        if (!TryMatch(e.Key, e.KeyModifiers, out ActiveHotKeyBinding? binding) || binding is null)
            return;

        if (ExecuteBinding(binding))
            e.Handled = true;
    }

    private bool ExecuteBinding(ActiveHotKeyBinding binding)
    {
        if (_disposed)
            return false;

        try
        {
            if (!binding.Command.CanExecute(null))
                return false;

            binding.Command.Execute(null);
            return true;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.WriteLine($"Hotkey '{binding.Binding}' failed: {ex}");
            return false;
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        if (_mainWindow is not null)
            _mainWindow.RemoveHandler(InputElement.KeyDownEvent, MainWindowOnKeyDown);

        lock (_lock)
            _bindings = Array.Empty<ActiveHotKeyBinding>();
        GC.SuppressFinalize(this);
    }
}
