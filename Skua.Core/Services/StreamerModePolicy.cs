using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Reflection;
using Skua.Core.Interfaces;

namespace Skua.Core.Services;

/// <summary>
/// Central, event-driven policy for options tokenized with <see cref="StreamerModeOverrideAttribute"/>
/// or registered by setting key. Ensures Streamer Mode forces safe values without clobbering
/// the user's saved preferences.
/// </summary>
public static class StreamerModePolicy
{
    public sealed record SettingOverride(string Key, object? ForcedValue, string Reason);

    private static readonly ConcurrentDictionary<string, SettingOverride> _settingOverrides = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<Type, IReadOnlyList<(PropertyInfo Property, StreamerModeOverrideAttribute Attr)>> _propertyCache = new();

    static StreamerModePolicy()
    {
        RegisterSetting("ShowCharNameOnTabs", false, "Hidden automatically while Streamer Mode is active.");
        RegisterSetting("ShowCharNameInDetachedTitle", false, "Hidden automatically while Streamer Mode is active.");
    }

    public static void RegisterSetting(string key, object? forcedValue, string reason)
    {
        if (string.IsNullOrWhiteSpace(key))
            return;
        _settingOverrides[key] = new SettingOverride(key, forcedValue, reason);
    }

    public static bool IsSettingAffected(string key) =>
        !string.IsNullOrWhiteSpace(key) && _settingOverrides.ContainsKey(key);

    public static bool TryGetSettingOverride(string key, out SettingOverride? info) =>
        _settingOverrides.TryGetValue(key, out info);

    public static T GetEffectiveSetting<T>(ISettingsService? settings, IScriptOption? options, string key, T defaultValue = default!)
    {
        if (options?.StreamerMode == true &&
            _settingOverrides.TryGetValue(key, out SettingOverride? ov) &&
            ov.ForcedValue is T forced)
        {
            return forced;
        }

        return settings != null ? settings.Get(key, defaultValue) : defaultValue;
    }

    public static IReadOnlyList<(PropertyInfo Property, StreamerModeOverrideAttribute Attr)> GetPropertyOverrides(Type targetType)
    {
        return _propertyCache.GetOrAdd(targetType, static t =>
        {
            var list = new List<(PropertyInfo, StreamerModeOverrideAttribute)>();
            foreach (PropertyInfo prop in t.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (!prop.CanRead || !prop.CanWrite)
                    continue;
                var attr = prop.GetCustomAttribute<StreamerModeOverrideAttribute>();
                if (attr != null)
                    list.Add((prop, attr));
            }
            return list;
        });
    }
}
