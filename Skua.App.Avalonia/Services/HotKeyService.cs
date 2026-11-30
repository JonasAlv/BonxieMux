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
/// Thin Avalonia <see cref="Window.KeyDownEvent"/> and <see cref="ISettingsService"/> adapter
/// backed by <see cref="HotKeyRegistry"/> and <see cref="HotKeyGestureCodec"/>.
/// </summary>
public class HotKeyService : IHotKeyService, IDisposable
{
    private readonly Dictionary<string, IRelayCommand> _hotKeys;
    private readonly ISettingsService _settingsService;
    private readonly HotKeyRegistry _registry = new();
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
        HotKeyRegistry.EnsureDefaultBindingsExist(hotkeys);
        _settingsService.Set("HotKeys", hotkeys);

        AttachMainWindow();
        _registry.Reload(
            hotkeys,
            _hotKeys,
            global::Skua.Core.AppStartup.HotKeys.GetRegistry(),
            onParseError: binding => StrongReferenceMessenger.Default.Send<HotKeyErrorMessage>(new(binding)));
    }

    public List<T> GetHotKeys<T>()
        where T : IHotKey, new()
    {
        StringCollection hotkeys = _settingsService.Get<StringCollection>("HotKeys") ?? new StringCollection();
        HotKeyRegistry.EnsureDefaultBindingsExist(hotkeys);

        Dictionary<string, IRelayCommand> registeredActions = global::Skua.Core.AppStartup.HotKeys.GetRegistry();
        List<T> parsed = [];
        StringCollection cleaned = new();

        foreach (string? hk in hotkeys)
        {
            if (!HotKeyRegistry.TrySplitEntry(hk, out string binding, out string gesture))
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
            HotKeyRegistry.EnsureDefaultBindingsExist(cleaned);
            foreach (string? hk in cleaned)
            {
                if (!HotKeyRegistry.TrySplitEntry(hk, out string binding, out string gesture))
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

    public List<string> GetAvailableHotKeyBindings() => _hotKeys.Keys
        .Concat(global::Skua.Core.AppStartup.HotKeys.GetRegistry().Keys)
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToList();

    public HotKey? ParseToHotKey(string keyGesture)
        => HotKeyGestureCodec.ToCoreHotKey(keyGesture);

    private void AttachMainWindow()
    {
        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop || desktop.MainWindow is null)
            return;

        if (!ReferenceEquals(_mainWindow, desktop.MainWindow))
        {
            if (_mainWindow is not null)
                _mainWindow.RemoveHandler(InputElement.KeyDownEvent, MainWindowOnKeyDown);

            _mainWindow = desktop.MainWindow;
            _mainWindow.RemoveHandler(InputElement.KeyDownEvent, MainWindowOnKeyDown);
            _mainWindow.AddHandler(InputElement.KeyDownEvent, MainWindowOnKeyDown, RoutingStrategies.Tunnel, handledEventsToo: true);
        }
    }

    private void MainWindowOnKeyDown(object? sender, KeyEventArgs e)
    {
        if (!_registry.TryMatch(e.Key, e.KeyModifiers, out ActiveHotKeyBinding? binding) || binding is null)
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

        _registry.Clear();
        GC.SuppressFinalize(this);
    }
}
