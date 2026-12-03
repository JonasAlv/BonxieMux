using Skua.Core.Interfaces;
using Skua.Core.Models;
using System.Collections.Specialized;
using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;

namespace Skua.Core.Services;

public class UnifiedSettingsService : ISettingsService, IDisposable
{
    private readonly object _lock = new();
    private SettingsRoot _root = SettingsRoot.CreateDefaults();
    private AppRole _currentRole;
    private bool _initialized = false;
    private readonly string _lockFilePath;
    private FileStream? _heldLockStream;
    private int _heldLockDepth;

    public UnifiedSettingsService()
    {
        ClientFileSources.EnsureInitialized();
        _lockFilePath = Path.Combine(ClientFileSources.SkuaDIR, ".settings.lock");

        Directory.CreateDirectory(ClientFileSources.SkuaDIR);
        ClientFileSources.RestrictDirectoryPermissions(ClientFileSources.SkuaDIR);
        Directory.CreateDirectory(ClientFileSources.ManagerDIR);
        ClientFileSources.RestrictDirectoryPermissions(ClientFileSources.ManagerDIR);
    }

    public UnifiedSettingsService(AppRole role) : this()
    {
        Initialize(role);
    }

    private bool AcquireSettingsLock()
    {
        if (_heldLockDepth > 0)
        {
            _heldLockDepth++;
            return true;
        }

        DateTime deadline = DateTime.UtcNow.AddSeconds(5);
        while (true)
        {
            try
            {
                Directory.CreateDirectory(ClientFileSources.SkuaDIR);
                ClientFileSources.RestrictDirectoryPermissions(ClientFileSources.SkuaDIR);
                _heldLockStream = new FileStream(_lockFilePath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                ClientFileSources.RestrictFilePermissions(_lockFilePath);
                _heldLockDepth = 1;
                return true;
            }
            catch (IOException) when (DateTime.UtcNow < deadline)
            {
                Thread.Sleep(15);
            }
            catch
            {
                return false;
            }
        }
    }

    private void ReleaseSettingsLock(bool acquired)
    {
        if (!acquired || _heldLockDepth <= 0)
            return;

        _heldLockDepth--;
        if (_heldLockDepth > 0)
            return;

        try { _heldLockStream?.Dispose(); } catch { }
        _heldLockStream = null;
    }

    public void Initialize(AppRole role)
    {
        lock (_lock)
        {
            if (_initialized)
                return;

            _currentRole = role;
            bool acquired = false;

            try
            {
                acquired = AcquireSettingsLock();

                if (!File.Exists(ClientFileSources.SkuaSettingsDIR))
                {
                    _root = SettingsRoot.CreateDefaults();
                }
                else
                {
                    LoadSettings();
                }

                EnsureRoleDefaults();
                _initialized = true;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error initializing settings: {ex.Message}");
                _root = SettingsRoot.CreateDefaults();
                _initialized = true;
            }
            finally
            {
                ReleaseSettingsLock(acquired);
            }
        }
    }

    public T? Get<T>(string key)
    {
        lock (_lock)
        {
            try
            {
                PropertyInfo? sharedProp = FindPropertyByJsonName(_root.Shared.GetType(), key);
                if (sharedProp?.GetValue(_root.Shared) is object sharedVal && !IsDefaultOrEmpty(sharedVal))
                {
                    if (typeof(T).IsAssignableFrom(sharedVal.GetType()))
                        return (T)sharedVal;
                }

                if (_currentRole == AppRole.Manager)
                {
                    PropertyInfo? managerProp = FindPropertyByJsonName(_root.Manager.GetType(), key);
                    if (managerProp?.GetValue(_root.Manager) is object managerVal && !IsDefaultOrEmpty(managerVal))
                        if (typeof(T).IsAssignableFrom(managerVal.GetType()))
                            return (T)managerVal;

                    PropertyInfo? clientProp = FindPropertyByJsonName(_root.Client.GetType(), key);
                    if (clientProp?.GetValue(_root.Client) is object clientVal && !IsDefaultOrEmpty(clientVal))
                        if (typeof(T).IsAssignableFrom(clientVal.GetType()))
                            return (T)clientVal;
                }
                else
                {
                    PropertyInfo? clientProp = FindPropertyByJsonName(_root.Client.GetType(), key);
                    if (clientProp?.GetValue(_root.Client) is object clientVal && !IsDefaultOrEmpty(clientVal))
                        if (typeof(T).IsAssignableFrom(clientVal.GetType()))
                            return (T)clientVal;

                    PropertyInfo? managerProp = FindPropertyByJsonName(_root.Manager.GetType(), key);
                    if (managerProp?.GetValue(_root.Manager) is object managerVal && !IsDefaultOrEmpty(managerVal))
                        if (typeof(T).IsAssignableFrom(managerVal.GetType()))
                            return (T)managerVal;
                }

                if (sharedProp?.GetValue(_root.Shared) is object sVal && typeof(T).IsAssignableFrom(sVal.GetType()))
                    return (T)sVal;
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"Error reading setting '{key}': {ex.Message}");
            }

            return default;
        }
    }

    private static bool IsDefaultOrEmpty(object val)
    {
        if (val is string s)
            return string.IsNullOrEmpty(s);
        if (val is StringCollection sc)
            return sc.Count == 0;
        return false;
    }

    private bool TryGet<T>(string key, out T? value)
    {
        lock (_lock)
        {
            try
            {
                PropertyInfo? sharedProp = FindPropertyByJsonName(_root.Shared.GetType(), key);
                if (sharedProp?.GetValue(_root.Shared) is object sharedVal && !IsDefaultOrEmpty(sharedVal) && typeof(T).IsAssignableFrom(sharedVal.GetType()))
                {
                    value = (T)sharedVal;
                    return true;
                }

                PropertyInfo? primaryProp = _currentRole == AppRole.Manager
                    ? FindPropertyByJsonName(_root.Manager.GetType(), key)
                    : FindPropertyByJsonName(_root.Client.GetType(), key);
                object primaryTarget = _currentRole == AppRole.Manager ? _root.Manager : _root.Client;
                if (primaryProp?.GetValue(primaryTarget) is object primaryVal && !IsDefaultOrEmpty(primaryVal) && typeof(T).IsAssignableFrom(primaryVal.GetType()))
                {
                    value = (T)primaryVal;
                    return true;
                }

                PropertyInfo? secondaryProp = _currentRole == AppRole.Manager
                    ? FindPropertyByJsonName(_root.Client.GetType(), key)
                    : FindPropertyByJsonName(_root.Manager.GetType(), key);
                object secondaryTarget = _currentRole == AppRole.Manager ? _root.Client : _root.Manager;
                if (secondaryProp?.GetValue(secondaryTarget) is object secondaryVal && !IsDefaultOrEmpty(secondaryVal) && typeof(T).IsAssignableFrom(secondaryVal.GetType()))
                {
                    value = (T)secondaryVal;
                    return true;
                }

                if (sharedProp?.GetValue(_root.Shared) is object sVal && typeof(T).IsAssignableFrom(sVal.GetType()))
                {
                    value = (T)sVal;
                    return true;
                }
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"Error reading setting '{key}': {ex.Message}");
            }

            value = default;
            return false;
        }
    }

    public T Get<T>(string key, T defaultValue)
    {
        return TryGet(key, out T? value) && value is not null ? value : defaultValue;
    }

    public void Set<T>(string key, T value)
    {
        lock (_lock)
        {
            bool acquired = false;
            try
            {
                acquired = AcquireSettingsLock();
                if (!acquired)
                {
                    Console.WriteLine($"Skipping settings save for '{key}': settings lock timeout.");
                    return;
                }

                LoadSettingsFromDisk();

                PropertyInfo? sharedProp = FindPropertyByJsonName(_root.Shared.GetType(), key);
                if (sharedProp != null)
                {
                    sharedProp.SetValue(_root.Shared, value);
                }

                PropertyInfo? clientProp = FindPropertyByJsonName(_root.Client.GetType(), key);
                if (clientProp != null)
                {
                    clientProp.SetValue(_root.Client, value);
                }

                PropertyInfo? managerProp = FindPropertyByJsonName(_root.Manager.GetType(), key);
                if (managerProp != null)
                {
                    managerProp.SetValue(_root.Manager, value);
                }

                SaveSettings();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error setting value for key '{key}': {ex.Message}");
            }
            finally
            {
                ReleaseSettingsLock(acquired);
            }
        }
    }

    public SharedSettings GetShared()
    {
        lock (_lock)
            return _root.Shared;
    }

    public ClientSettings GetClient()
    {
        lock (_lock)
            return _root.Client;
    }

    public ManagerSettings GetManager()
    {
        lock (_lock)
            return _root.Manager;
    }

    private void LoadSettings()
    {
        if (LoadSettingsFromDisk())
            SaveSettings();
    }

    private bool LoadSettingsFromDisk()
    {
        try
        {
            if (File.Exists(ClientFileSources.SkuaSettingsDIR))
            {
                string json = File.ReadAllText(ClientFileSources.SkuaSettingsDIR);
                JsonSerializerOptions options = GetJsonOptions();
                SettingsRoot? loaded = JsonSerializer.Deserialize<SettingsRoot>(json, options);

                if (loaded != null)
                {
                    _root = loaded;
                    if (_root.FormatVersion == 0)
                        _root.FormatVersion = 1;

                    _root.Shared ??= new SharedSettings();
                    _root.Client ??= new ClientSettings();
                    _root.Manager ??= new ManagerSettings();

                    _root.Shared.InitializeDefaults();
                    _root.Client.InitializeDefaults();
                    _root.Manager.InitializeDefaults();

                    return CleanupDeprecatedKeys();
                }

                _root = SettingsRoot.CreateDefaults();
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Error loading settings: {ex.Message}");
            BackupCorruptFile();
            _root = SettingsRoot.CreateDefaults();
        }
        return false;
    }

    private void SaveSettings()
    {
        bool acquired = false;
        string? tempFile = null;
        try
        {
            acquired = AcquireSettingsLock();
            if (!acquired)
            {
                Console.WriteLine("Skipping settings save: settings lock timeout.");
                return;
            }

            ClientFileSources.RestrictDirectoryPermissions(ClientFileSources.SkuaDIR);
            tempFile = $"{ClientFileSources.SkuaSettingsDIR}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp";

            JsonSerializerOptions options = GetJsonOptions();
            string json = JsonSerializer.Serialize(_root, options);
            File.WriteAllText(tempFile, json);
            ClientFileSources.RestrictFilePermissions(tempFile);

            File.Move(tempFile, ClientFileSources.SkuaSettingsDIR, overwrite: true);
            tempFile = null;
            ClientFileSources.RestrictFilePermissions(ClientFileSources.SkuaSettingsDIR);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Error saving settings: {ex.Message}");
        }
        finally
        {
            if (tempFile is not null)
            {
                try { File.Delete(tempFile); } catch { }
            }
            ReleaseSettingsLock(acquired);
        }
    }

    private void EnsureRoleDefaults()
    {
        if (_currentRole == AppRole.Client)
        {
            _root.Client.InitializeDefaults();
        }
        else if (_currentRole == AppRole.Manager)
        {
            _root.Manager.InitializeDefaults();
        }

        _root.Shared.InitializeDefaults();
    }

    private bool CleanupDeprecatedKeys()
    {
        bool changed = false;

        if (_root.Shared.ExtensionData != null)
        {
            if (_root.Shared.ExtensionData.ContainsKey("DefaultBackground"))
            {
                if (_root.Shared.ExtensionData.TryGetValue("DefaultBackground", out object? oldValue))
                {
                    string? oldBg = oldValue?.ToString();
                    if (!string.IsNullOrEmpty(oldBg) && string.IsNullOrEmpty(_root.Shared.sBG))
                        _root.Shared.sBG = oldBg;
                }
                _root.Shared.ExtensionData.Remove("DefaultBackground");
                changed = true;
            }
        }

        if (_root.Client.ExtensionData != null)
        {
            if (_root.Client.ExtensionData.ContainsKey("CustomBackgroundPath"))
            {
                if (_root.Client.ExtensionData.TryGetValue("CustomBackgroundPath", out object? oldCustomPath))
                {
                    string? customPath = oldCustomPath?.ToString();
                    if (!string.IsNullOrEmpty(customPath) && string.IsNullOrEmpty(_root.Shared.CustomBackgroundPath))
                        _root.Shared.CustomBackgroundPath = customPath;
                }
                _root.Client.ExtensionData.Remove("CustomBackgroundPath");
                changed = true;
            }
        }

        return changed;
    }

    private void BackupCorruptFile()
    {
        try
        {
            if (File.Exists(ClientFileSources.SkuaSettingsDIR))
            {
                string backupPath = ClientFileSources.SkuaSettingsDIR + ".corrupt";
                File.Copy(ClientFileSources.SkuaSettingsDIR, backupPath, overwrite: true);
                ClientFileSources.RestrictFilePermissions(backupPath);
                File.Delete(ClientFileSources.SkuaSettingsDIR);
            }
        }
        catch { }
    }

    private JsonSerializerOptions GetJsonOptions()
    {
        JsonSerializerOptions options = new()
        {
            WriteIndented = true,
            PropertyNamingPolicy = null,
            PropertyNameCaseInsensitive = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
        };

        options.Converters.Add(new StringCollectionJsonConverter());
        options.Converters.Add(new JsonStringEnumConverter());

        return options;
    }

    private System.Reflection.PropertyInfo? FindPropertyByJsonName(Type type, string jsonName)
    {
        PropertyInfo[] properties = type.GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
        foreach (PropertyInfo prop in properties)
        {
            if (prop.GetCustomAttributes(typeof(System.Text.Json.Serialization.JsonPropertyNameAttribute), false)
                .FirstOrDefault() is System.Text.Json.Serialization.JsonPropertyNameAttribute jsonAttr && jsonAttr.Name == jsonName)
                return prop;
        }
        return null;
    }

    public void SetApplicationVersion()
    {
        lock (_lock)
        {
            bool acquired = false;
            try
            {
                acquired = AcquireSettingsLock();
                if (!acquired)
                {
                    Console.WriteLine("Skipping SetApplicationVersion: settings lock timeout.");
                    return;
                }

                LoadSettingsFromDisk();
                _root.Shared.ApplicationVersion = ClientFileSources.AssemblyVersion;
                SaveSettings();
            }
            finally
            {
                ReleaseSettingsLock(acquired);
            }
        }
    }

    public void ReloadSettings()
    {
        lock (_lock)
        {
            bool acquired = false;
            try
            {
                acquired = AcquireSettingsLock();
                LoadSettings();
            }
            finally
            {
                ReleaseSettingsLock(acquired);
            }
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            try { _heldLockStream?.Dispose(); } catch { }
            _heldLockStream = null;
            _heldLockDepth = 0;
        }
    }
}
