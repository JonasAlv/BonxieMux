using CommunityToolkit.Mvvm.DependencyInjection;
using CommunityToolkit.Mvvm.Messaging;
using Skua.Core.Interfaces;
using Skua.Core.Messaging;
using Skua.Core.Models;
using Skua.Core.Utils;
using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;

namespace Skua.Core.Plugins;

public class PluginManager : IPluginManager
{
    private readonly Dictionary<ISkuaPlugin, IPluginContainer> _plugins = new();
    private readonly object _pluginsLock = new();

    public List<IPluginContainer> Containers
    {
        get
        {
            lock (_pluginsLock)
                return _plugins.Values.ToList();
        }
    }

    private const string BuiltInManifestFile = ".builtin-plugins";
    private const string SyncLockFile = ".builtin-sync.lock";

    public static string GetPluginFolderName(string dllOrName)
    {
        string name = Path.GetFileNameWithoutExtension(dllOrName).Trim();
        const string prefix = "Skua.Plugin.";
        if (name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            name = name[prefix.Length..];

        char[] invalid = Path.GetInvalidFileNameChars();
        string cleaned = new string(name.ToLowerInvariant()
            .Select(ch => invalid.Contains(ch) || ch == Path.DirectorySeparatorChar || ch == Path.AltDirectorySeparatorChar ? '_' : ch)
            .ToArray());
        return string.IsNullOrWhiteSpace(cleaned) ? "plugin" : cleaned;
    }

    public static string GetPluginDataDirectory(ISkuaPlugin plugin)
    {
        string? asmDir = Path.GetDirectoryName(plugin.GetType().Assembly.Location);
        string pluginsRoot = Path.GetFullPath(ClientFileSources.SkuaPluginsDIR)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!string.IsNullOrEmpty(asmDir) &&
            Path.GetFullPath(asmDir).StartsWith(pluginsRoot, StringComparison.OrdinalIgnoreCase))
        {
            Directory.CreateDirectory(asmDir);
            return asmDir;
        }

        string fallbackDir = Path.Combine(ClientFileSources.SkuaPluginsDIR, GetPluginFolderName(plugin.OptionsStorage));
        Directory.CreateDirectory(fallbackDir);
        return fallbackDir;
    }

    public void Initialize()
    {
        Directory.CreateDirectory(ClientFileSources.SkuaPluginsDIR);

        string localPluginsDir = Path.Combine(AppContext.BaseDirectory, "plugins");
        if (Directory.Exists(localPluginsDir))
            SyncBuiltInPlugins(localPluginsDir, ClientFileSources.SkuaPluginsDIR);

        RouteStrayPlugins(ClientFileSources.SkuaPluginsDIR);

        Directory.EnumerateDirectories(ClientFileSources.SkuaPluginsDIR)
            .SelectMany(d => Directory.GetFiles(d, "*.dll"))
            .ForEach(f =>
            {
                Exception? e = Load(f);
                if (e is not null)
                    Trace.WriteLine($"Error while loading plugin '{f}': {e.Message}");
            });
    }

    /// <summary>
    /// Moves any loose user <c>.dll</c> files placed directly in <paramref name="userPluginsDir"/>
    /// into <paramref name="userPluginsDir"/>/<c>&lt;lowercase-name&gt;/</c> under the cross-process sync lock.
    /// </summary>
    public static void RouteStrayPlugins(string userPluginsDir)
    {
        if (!Directory.Exists(userPluginsDir))
            return;

        string[] strayDlls = Directory.GetFiles(userPluginsDir, "*.dll", SearchOption.TopDirectoryOnly);
        if (strayDlls.Length == 0)
            return;

        using FileStream syncLock = AcquireSyncLock(Path.Combine(userPluginsDir, SyncLockFile), TimeSpan.FromSeconds(15));
        foreach (string srcFile in Directory.EnumerateFiles(userPluginsDir, "*.dll", SearchOption.TopDirectoryOnly))
        {
            string fileName = Path.GetFileName(srcFile);
            string destDir = Path.Combine(userPluginsDir, GetPluginFolderName(fileName));
            string destFile = Path.Combine(destDir, fileName);

            try
            {
                Directory.CreateDirectory(destDir);
                File.Move(srcFile, destFile, overwrite: true);
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"Error while routing stray plugin '{srcFile}' to '{destFile}': {ex.Message}");
            }
        }
    }

    /// <summary>
    /// Syncs built-in plugins into <paramref name="userPluginsDir"/>/<c>&lt;plugin&gt;/</c> by SHA-256 content hash
    /// (ignoring filesystem timestamps) and removes previously synced built-ins that are no
    /// longer shipped, while preserving third-party plugins and per-plugin config files.
    /// </summary>
    public static void SyncBuiltInPlugins(string localPluginsDir, string userPluginsDir)
    {
        if (!Directory.Exists(localPluginsDir))
            return;

        Directory.CreateDirectory(userPluginsDir);
        using FileStream syncLock = AcquireSyncLock(Path.Combine(userPluginsDir, SyncLockFile), TimeSpan.FromSeconds(15));

        string manifestPath = Path.Combine(userPluginsDir, BuiltInManifestFile);
        HashSet<string> previousBuiltIns = ReadManifest(manifestPath);
        HashSet<string> currentBuiltIns = new(StringComparer.OrdinalIgnoreCase);

        foreach (string srcFile in Directory.EnumerateFiles(localPluginsDir, "*.dll", SearchOption.AllDirectories))
        {
            string fileName = Path.GetFileName(srcFile);
            string folderName = GetPluginFolderName(fileName);
            string relativeDest = Path.Combine(folderName, fileName);
            currentBuiltIns.Add(relativeDest);

            string destDir = Path.Combine(userPluginsDir, folderName);
            Directory.CreateDirectory(destDir);
            string destFile = Path.Combine(destDir, fileName);

            try
            {
                if (!File.Exists(destFile) || !FilesHaveSameSha256(srcFile, destFile))
                    CopyAtomically(srcFile, destFile);

                string legacyRootCopy = Path.Combine(userPluginsDir, fileName);
                if (File.Exists(legacyRootCopy))
                    File.Delete(legacyRootCopy);
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"Error while syncing plugin '{srcFile}' to '{destFile}': {ex.Message}");
            }
        }

        foreach (string obsoleteBuiltIn in previousBuiltIns)
        {
            if (currentBuiltIns.Contains(obsoleteBuiltIn))
                continue;

            string obsoletePath = Path.Combine(userPluginsDir, obsoleteBuiltIn);
            try
            {
                if (File.Exists(obsoletePath))
                    File.Delete(obsoletePath);
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"Error while removing retired built-in plugin '{obsoletePath}': {ex.Message}");
            }
        }

        try
        {
            WriteManifestAtomically(manifestPath, currentBuiltIns);
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"Error while writing built-in plugin manifest '{manifestPath}': {ex.Message}");
        }
    }

    internal static FileStream AcquireSyncLock(string lockPath, TimeSpan timeout)
    {
        DateTime deadline = DateTime.UtcNow + timeout;
        while (true)
        {
            try
            {
                return new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException) when (DateTime.UtcNow < deadline)
            {
                Thread.Sleep(50);
            }
            catch (IOException ex)
            {
                throw new TimeoutException($"Timed out after {timeout.TotalSeconds:0.#}s waiting for plugin sync lock '{lockPath}'.", ex);
            }
        }
    }

    private static HashSet<string> ReadManifest(string manifestPath)
    {
        HashSet<string> set = new(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(manifestPath))
            return set;

        try
        {
            foreach (string line in File.ReadAllLines(manifestPath))
            {
                string trimmed = line.Trim();
                if (!string.IsNullOrEmpty(trimmed))
                    set.Add(trimmed);
            }
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"Error while reading built-in plugin manifest '{manifestPath}': {ex.Message}");
        }

        return set;
    }

    private static void WriteManifestAtomically(string manifestPath, IEnumerable<string> fileNames)
    {
        string tempPath = $"{manifestPath}.{Environment.ProcessId}.tmp";
        File.WriteAllLines(tempPath, fileNames.OrderBy(static n => n, StringComparer.OrdinalIgnoreCase));
        File.Move(tempPath, manifestPath, overwrite: true);
    }

    private static void CopyAtomically(string sourceFile, string destFile)
    {
        string tempPath = $"{destFile}.{Environment.ProcessId}.tmp";
        File.Copy(sourceFile, tempPath, overwrite: true);
        File.Move(tempPath, destFile, overwrite: true);
    }

    private static bool FilesHaveSameSha256(string leftPath, string rightPath)
    {
        byte[] leftHash = ComputeSha256(leftPath);
        byte[] rightHash = ComputeSha256(rightPath);
        return leftHash.AsSpan().SequenceEqual(rightHash);
    }

    private static byte[] ComputeSha256(string path)
    {
        using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        return SHA256.HashData(stream);
    }

    public Exception? Load(string path)
    {
        ISkuaPlugin? plugin = null;

        try
        {
            Assembly asm = Assembly.LoadFrom(path);
            TypeInfo? type = asm.DefinedTypes.FirstOrDefault(t => !t.IsInterface && !t.IsAbstract && typeof(ISkuaPlugin).IsAssignableFrom(t));
            if (type is null)
                return new Exception("Plugin class not found.");

            if (Activator.CreateInstance(type) is not ISkuaPlugin pluginInstance)
                return new Exception("Failed to create plugin instance.");

            plugin = pluginInstance;
            PluginContainer? container = new(plugin);

            // Add to dictionary first to ensure proper tracking
            lock (_pluginsLock)
                _plugins.Add(plugin, container);

            try
            {
                plugin.Load(Ioc.Default, Ioc.Default.GetRequiredService<IPluginHelper>());
                container.OptionContainer.SetDefaults();
                container.OptionContainer.Load();
                StrongReferenceMessenger.Default.Send<PluginLoadedMessage, int>(new(container), (int)MessageChannels.Plugins);
                return null;
            }
            catch (Exception loadException)
            {
                // If plugin.Load() fails, remove from dictionary to prevent partial state
                lock (_pluginsLock)
                    _plugins.Remove(plugin);

                // Attempt to unload the plugin gracefully
                try
                {
                    plugin.Unload();
                }
                catch
                {
                    // Ignore unload exceptions since loading already failed
                }

                throw new Exception($"Failed to initialize plugin: {loadException.Message}", loadException);
            }
        }
        catch (Exception e)
        {
            // Ensure cleanup if we have references but something went wrong
            if (plugin != null)
            {
                lock (_pluginsLock)
                    _plugins.Remove(plugin);
            }

            return e;
        }
    }

    /// <summary>
    /// Unloads the given plugin.
    /// </summary>
    /// <param name="plugin">The plugin to unload.</param>
    public void Unload(ISkuaPlugin plugin)
    {
        IPluginContainer? container;
        lock (_pluginsLock)
        {
            if (!_plugins.TryGetValue(plugin, out container))
                return;
        }

        StrongReferenceMessenger.Default.Send<PluginUnloadedMessage, int>(new(container), (int)MessageChannels.Plugins);
        try
        {
            plugin.Unload();
        }
        finally
        {
            lock (_pluginsLock)
                _plugins.Remove(plugin);
        }
    }

    /// <summary>
    /// Unloads the plugin by it's given name.
    /// </summary>
    /// <param name="pluginName">The name o the plugin to unload.</param>
    public void Unload(string pluginName)
    {
        ISkuaPlugin? plugin = GetContainer(pluginName)?.Plugin;
        if (plugin is null)
            return;

        Unload(plugin);
    }

    /// <summary>
    /// Gets the container for the given plugin.
    /// </summary>
    /// <param name="plugin">The plugin to get the container for.</param>
    /// <returns>The plugin's container.</returns>
    public IPluginContainer? GetContainer(ISkuaPlugin plugin)
    {
        lock (_pluginsLock)
            return _plugins.TryGetValue(plugin, out IPluginContainer? container) ? container : null;
    }

    /// <summary>
    /// Gets the container for the given plugin name.
    /// </summary>
    /// <param name="pluginName">Name of the plugin to get the container for.</param>
    /// <returns>The plugin's container</returns>
    public IPluginContainer? GetContainer(string pluginName)
    {
        lock (_pluginsLock)
            return _plugins.Values.FirstOrDefault(x => x.ToString() == pluginName);
    }

    /// <summary>
    /// Gets the container for the plugin with the given type.
    /// </summary>
    /// <typeparam name="T">The type of the plugin to get the container for.</typeparam>
    /// <returns>The container for the plugin with the given type.</returns>
    public IPluginContainer? GetContainer<T>() where T : ISkuaPlugin
    {
        lock (_pluginsLock)
            return _plugins.FirstOrDefault(kvp => kvp.Key is T).Value;
    }
}