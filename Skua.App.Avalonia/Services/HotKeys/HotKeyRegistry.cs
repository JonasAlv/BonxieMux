using Avalonia.Input;
using CommunityToolkit.Mvvm.Input;
using System;
using System.Collections.Generic;
using System.Collections.Specialized;

namespace Skua.App.Avalonia.Services.HotKeys;

public sealed record ActiveHotKeyBinding(string Binding, IRelayCommand Command, Key Key, KeyModifiers Modifiers);

/// <summary>
/// Pure in-process hotkey registry owning default binding seeding, settings entry parsing,
/// gesture map loading, and thread-safe key/modifier lookup.
/// </summary>
public sealed class HotKeyRegistry
{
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

    private readonly object _lock = new();
    private ActiveHotKeyBinding[] _bindings = Array.Empty<ActiveHotKeyBinding>();

    public static void EnsureDefaultBindingsExist(StringCollection hotkeys)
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

    public static bool TrySplitEntry(string? entry, out string binding, out string gesture)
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

    public static Dictionary<string, string> LoadGestureMap(StringCollection? hotkeys)
    {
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

    public void Reload(
        StringCollection hotkeys,
        IReadOnlyDictionary<string, IRelayCommand> primaryCommands,
        IReadOnlyDictionary<string, IRelayCommand> fallbackCommands,
        Action<string>? onParseError = null)
    {
        List<ActiveHotKeyBinding> active = [];

        foreach (string? entry in hotkeys)
        {
            if (!TrySplitEntry(entry, out string binding, out string gesture))
                continue;

            if (!primaryCommands.TryGetValue(binding, out IRelayCommand? command) &&
                !fallbackCommands.TryGetValue(binding, out command))
                continue;

            if (command is null ||
                string.IsNullOrWhiteSpace(gesture) ||
                gesture.Equals(HotKeyGestureCodec.Unassigned, StringComparison.OrdinalIgnoreCase))
                continue;

            ParsedKeyGesture? parsed = HotKeyGestureCodec.Parse(gesture);
            if (parsed is null)
            {
                onParseError?.Invoke(binding);
                continue;
            }

            active.Add(new ActiveHotKeyBinding(binding, command, parsed.Key, parsed.Modifiers));
        }

        lock (_lock)
            _bindings = active.ToArray();
    }

    public bool TryMatch(Key key, KeyModifiers rawModifiers, out ActiveHotKeyBinding? match)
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

    public void Clear()
    {
        lock (_lock)
            _bindings = Array.Empty<ActiveHotKeyBinding>();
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
}
