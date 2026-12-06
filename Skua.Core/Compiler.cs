using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Emit;
using Skua.Core.Models;
using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Text;
using Westwind.Scripting;

namespace Skua.Core;

/// <summary>
/// "Slightly" modified compiler based on Westwind.Scripting (https://github.com/RickStrahl/Westwind.Scripting)
/// </summary>
public class Compiler : CSharpScriptExecution
{
    private const int _maxCachedAssemblies = 1024;
    private static readonly string _cacheDirectory = Path.Combine(ClientFileSources.SkuaScriptsDIR, "Cached-Scripts");
    private static readonly TimeSpan _cacheExpiration = TimeSpan.FromDays(7);
    private static readonly TimeSpan _cleanupThrottle = TimeSpan.FromMinutes(5);
    private static DateTime _lastCleanupTime = DateTime.MinValue;
    private static readonly object _cleanupLock = new();
    private static readonly CSharpCompilationOptions _compilationOptions = new(
        OutputKind.DynamicallyLinkedLibrary,
        optimizationLevel: OptimizationLevel.Release,
        concurrentBuild: true,
        deterministic: true,
        reportSuppressedDiagnostics: false);
    private static readonly CSharpParseOptions _parseOptions = new(
        LanguageVersion.Latest,
        DocumentationMode.None);
    private static readonly SyntaxTree? _nonWindowsFormsStubTree = OperatingSystem.IsWindows()
        ? null
        : CSharpSyntaxTree.ParseText("""
            namespace System.Windows.Forms
            {
                internal enum FormStartPosition { Manual, CenterScreen, WindowsDefaultLocation, WindowsDefaultBounds, CenterParent }
                internal enum FormBorderStyle { None, FixedSingle, Fixed3D, FixedDialog, Sizable, FixedToolWindow, SizableToolWindow }
                internal enum DockStyle { None, Top, Bottom, Left, Right, Fill }
                internal enum ProgressBarStyle { Blocks, Continuous, Marquee }
                internal enum DialogResult { None, OK, Cancel, Abort, Retry, Ignore, Yes, No }
                internal enum MessageBoxButtons { OK, OKCancel, AbortRetryIgnore, YesNoCancel, YesNo, RetryCancel }
                internal enum MessageBoxIcon { None, Hand, Question, Exclamation, Asterisk, Stop, Error, Warning, Information }

                internal delegate void MethodInvoker();
                internal class PaintEventArgs : EventArgs { public object? Graphics { get; } }
                internal delegate void PaintEventHandler(object? sender, PaintEventArgs e);

                internal class Control : IDisposable
                {
                    public string Text { get; set; } = string.Empty;
                    public System.Drawing.Size Size { get; set; }
                    public DockStyle Dock { get; set; }
                    public int Width { get; set; }
                    public int Height { get; set; }
                    public System.Drawing.Color ForeColor { get; set; }
                    public System.Drawing.Color BackColor { get; set; }
                    public ControlCollection Controls { get; } = new();
                    public event PaintEventHandler? Paint { add { } remove { } }
                    public object? Invoke(Delegate method) => method.DynamicInvoke();
                    public virtual void Dispose() { }
                    public class ControlCollection
                    {
                        public void Add(Control? value) { }
                    }
                }

                internal class Form : Control
                {
                    public FormStartPosition StartPosition { get; set; }
                    public FormBorderStyle FormBorderStyle { get; set; }
                    public bool MaximizeBox { get; set; }
                    public bool MinimizeBox { get; set; }
                    public event EventHandler? Shown { add { } remove { } }
                    public void Show() { }
                    public DialogResult ShowDialog() => DialogResult.None;
                    public void Close() { }
                }

                internal class ProgressBar : Control
                {
                    public int Minimum { get; set; }
                    public int Maximum { get; set; }
                    public int Value { get; set; }
                    public ProgressBarStyle Style { get; set; }
                }

                internal static class Application
                {
                    public static void Run(Form mainForm) { }
                    public static void DoEvents() { }
                    public static void Exit() { }
                }

                internal static class MessageBox
                {
                    public static DialogResult Show(string text, string caption = "", MessageBoxButtons buttons = MessageBoxButtons.OK, MessageBoxIcon icon = MessageBoxIcon.None) => DialogResult.OK;
                }
            }
            """, _parseOptions);

    private static IEnumerable<SyntaxTree> WithPlatformStubs(SyntaxTree tree)
        => _nonWindowsFormsStubTree is null ? [tree] : [tree, _nonWindowsFormsStubTree];
    private readonly object _namespaceCacheLock = new();
    private string? _cachedNamespacePrefix = null;
    private int _lastNamespaceHash = 0;

    private static readonly ConcurrentDictionary<int, string> _compiledRegistry = new();
    private static readonly ConcurrentDictionary<string, WeakReference<Assembly>> _loadedAssemblies = new(StringComparer.OrdinalIgnoreCase);

    public static bool FastVerifyAssembly(string path)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
            return false;

        try
        {
            AssemblyName.GetAssemblyName(path);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static bool IsCompiled(int hash) => _compiledRegistry.ContainsKey(hash) || TryLoadFromDiskCache(hash, null) != null;

    public static bool IsLoaded(string assemblyPath) => _loadedAssemblies.TryGetValue(assemblyPath, out WeakReference<Assembly>? weakRef) && weakRef.TryGetTarget(out _);

    public static void RegisterCompiled(int hash, string cachePath)
    {
        _compiledRegistry[hash] = cachePath;
    }

    public static void RegisterLoaded(string assemblyPath, Assembly assembly)
    {
        _loadedAssemblies[assemblyPath] = new WeakReference<Assembly>(assembly);
    }

    public static void ClearSessionRegistries()
    {
        _loadedAssemblies.Clear();
    }

    /// <summary>
    /// This method compiles a class and hands back a
    /// dynamic reference to that class that you can
    /// call members on.
    ///
    /// Must have include parameterless ctor()
    /// </summary>
    /// <param name="code">Fully self-contained C# class</param>
    /// <param name="cacheHash">Optional hash for disk cache lookup</param>
    /// <param name="loadContext">Optional AssemblyLoadContext for loading the assembly</param>
    /// <param name="scriptName">Optional script name for cache file naming</param>
    /// <returns>Instance of that class or null</returns>
    [RequiresUnreferencedCode("This method may require code that cannot be statically analyzed for trimming. Use with caution.")]
    public new dynamic? CompileClass(string code, int? cacheHash = null, ScriptLoadContext? loadContext = null, string? scriptName = null)
    {
        Type? type = CompileClassToType(code, cacheHash, loadContext, scriptName);
        if (type == null)
            return null;

        GeneratedClassName = type.Name;
        GeneratedNamespace = type.Namespace;

        return CreateInstance();
    }

    /// <summary>
    /// This method compiles a class and hands back a
    /// dynamic reference to that class that you can
    /// call members on.
    /// </summary>
    /// <param name="code">Fully self-contained C# class</param>
    /// <param name="cacheHash">Optional hash for disk cache lookup</param>
    /// <param name="loadContext">Optional AssemblyLoadContext for loading the assembly</param>
    /// <param name="scriptName">Optional script name for cache file naming</param>
    /// <returns>Instance of that class or null</returns>
    [RequiresUnreferencedCode("This method may require code that cannot be statically analyzed for trimming. Use with caution.")]
    public new Type? CompileClassToType(string code, int? cacheHash = null, ScriptLoadContext? loadContext = null, string? scriptName = null)
    {
        int hash = cacheHash ?? BitConverter.ToInt32(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(code)), 0);

        if (loadContext != null || !CachedAssemblies.TryGetValue(hash, out Assembly? cachedAssembly))
        {
            string? cachedAssemblyPath = TryLoadFromDiskCache(hash, scriptName);

            if (cachedAssemblyPath != null)
            {
                try
                {
                    if (loadContext != null)
                    {
                        using FileStream stream = File.OpenRead(cachedAssemblyPath);
                        Assembly = loadContext.LoadFromStream(stream);
                    }
                    else
                    {
                        Assembly = Assembly.LoadFrom(cachedAssemblyPath);
                    }
                    RegisterCompiled(hash, cachedAssemblyPath);
                    RegisterLoaded(cachedAssemblyPath, Assembly);
                }
                catch
                {
                    try
                    {
                        File.Delete(cachedAssemblyPath);
                    }
                    catch
                    {
                    }
                    cachedAssemblyPath = null;
                }
            }

            if (cachedAssemblyPath == null)
            {
                code = PrependNamespaces(code);
                GeneratedClassCode = code;
                string diskCachePath = GetDiskCachePath(hash, scriptName);

                if (!CompileOrWaitForAssembly(code, diskCachePath, loadContext, hash, scriptName))
                    return null;

                RegisterCompiled(hash, diskCachePath);
                RegisterLoaded(diskCachePath, Assembly);
            }

            if (loadContext == null)
            {
                lock (CachedAssemblies)
                {
                    if (CachedAssemblies.Count >= _maxCachedAssemblies)
                    {
                        int oldestKey = CachedAssemblies.Keys.Min();
                        CachedAssemblies.TryRemove(oldestKey, out _);
                    }

                    CachedAssemblies[hash] = Assembly;
                }
            }
        }
        else
        {
            Assembly = cachedAssembly!;
        }

        Type? firstType = Assembly.ExportedTypes.FirstOrDefault();
        if (firstType == null)
            throw new InvalidOperationException($"Assembly '{Assembly.FullName}' contains no exported types.");
        return firstType;
    }

    /// <summary>
    /// <para>
    /// Compiles a class and creates an assembly from the compiled class.</para>
    /// <para>
    /// Assembly is stored on the `.Assembly` property. Use `noLoad()`
    /// to bypass loading of the assembly
    /// </para>
    /// <para>Must include parameterless ctor()</para>
    /// </summary>
    /// <param name="source">Source code</param>
    /// <param name="noLoad">if set doesn't load the assembly (useful only when OutputAssembly is set)</param>
    /// <returns></returns>
    [RequiresUnreferencedCode("This method may require code that cannot be statically analyzed for trimming. Use with caution.")]
    public new bool CompileAssembly(string source, bool noLoad = false)
    {
        ClearErrors();
        string sourceWithNamespaces = PrependNamespaces(source);

        SyntaxTree tree = CSharpSyntaxTree.ParseText(sourceWithNamespaces.Trim(), _parseOptions);

        CSharpCompilation compilation = CSharpCompilation.Create(GeneratedClassName + ".cs")
            .WithOptions(_compilationOptions)
            .WithReferences(References)
            .AddSyntaxTrees(WithPlatformStubs(tree));

        if (SaveGeneratedCode)
            GeneratedClassCode = sourceWithNamespaces;

        bool isFileAssembly = !string.IsNullOrEmpty(OutputAssembly);
        byte[]? assemblyBytes = null;

        if (!isFileAssembly)
        {
            using MemoryStream codeStream = new();
            if (!EmitCompilationToStream(compilation, codeStream))
                return false;
            if (!noLoad)
                assemblyBytes = codeStream.ToArray();
        }
        else
        {
            using (FileStream codeStream = new(OutputAssembly, FileMode.Create, FileAccess.Write))
            {
                if (!EmitCompilationToStream(compilation, codeStream))
                    return false;
            }
        }

        if (!noLoad)
        {
            Assembly = !isFileAssembly ? Assembly.Load(assemblyBytes!) : Assembly.LoadFrom(OutputAssembly);
        }

        return true;
    }

    private bool EmitCompilationToStream(CSharpCompilation compilation, Stream codeStream)
    {
        EmitResult compilationResult = CompileWithDebug
            ? compilation.Emit(codeStream, options: new EmitOptions(debugInformationFormat: DebugInformationFormat.Embedded))
            : compilation.Emit(codeStream);

        if (!compilationResult.Success)
        {
            StringBuilder sb = new();
            foreach (Diagnostic diag in
                compilationResult.Diagnostics
                    .Where(diagnostic => diagnostic.IsWarningAsError || diagnostic.Severity == DiagnosticSeverity.Error))
            {
                sb.AppendLine(diag.ToString());
            }

            ErrorType = ExecutionErrorTypes.Compilation;
            ErrorMessage = sb.ToString();
            SetErrors(new ApplicationException(ErrorMessage));
            return false;
        }

        return true;
    }

    private void ClearErrors()
    {
        LastException = null;
        Error = false;
        ErrorMessage = null;
        ErrorType = ExecutionErrorTypes.None;
    }

    private void SetErrors(Exception ex)
    {
        Error = true;
        LastException = ex.GetBaseException();
        ErrorMessage = LastException.Message;

        if (ThrowExceptions)
            throw LastException;
    }

    private string PrependNamespaces(string source)
    {
        if (Namespaces == null || Namespaces.Count == 0)
            return source;

        int currentHash = Namespaces.Count > 0 ? string.Join(";", Namespaces).GetHashCode() : 0;

        lock (_namespaceCacheLock)
        {
            if (_cachedNamespacePrefix == null || _lastNamespaceHash != currentHash)
            {
                StringBuilder sb = new(Namespaces.Count * 40);
                foreach (string ns in Namespaces)
                {
                    sb.Append("using ");
                    sb.Append(ns);
                    sb.AppendLine(";");
                }
                sb.AppendLine();
                _cachedNamespacePrefix = sb.ToString();
                _lastNamespaceHash = currentHash;
            }

            return _cachedNamespacePrefix + source;
        }
    }

    /// <summary>
    /// Clears the cached assemblies to free memory
    /// </summary>
    public static void ClearAssemblyCache()
    {
        CachedAssemblies?.Clear();
    }

    private static string? TryLoadFromDiskCache(int hash, string? scriptName = null)
    {
        try
        {
            if (!Directory.Exists(_cacheDirectory))
                return null;

            TryRunCleanup();

            string fileName = string.IsNullOrEmpty(scriptName) ? $"{hash}.dll" : $"{hash}-{scriptName}.dll";
            string cachedPath = Path.Combine(_cacheDirectory, fileName);

            if (File.Exists(cachedPath))
            {
                if (FastVerifyAssembly(cachedPath))
                {
                    return cachedPath;
                }
                else
                {
                    try
                    {
                        File.Delete(cachedPath);
                    }
                    catch
                    {
                    }
                    return null;
                }
            }

            return null;
        }
        catch
        {
            return null;
        }
    }

    private static string GetDiskCachePath(int hash, string? scriptName = null)
    {
        if (!Directory.Exists(_cacheDirectory))
            Directory.CreateDirectory(_cacheDirectory);

        string fileName = string.IsNullOrEmpty(scriptName) ? $"{hash}.dll" : $"{hash}-{scriptName}.dll";
        return Path.Combine(_cacheDirectory, fileName);
    }

    private bool CompileOrWaitForAssembly(string source, string outputPath, ScriptLoadContext? loadContext, int hash, string? scriptName)
    {
        string lockPath = outputPath + ".lock";
        FileStream? lockStream = null;

        try
        {
            string? lockDir = Path.GetDirectoryName(lockPath);
            if (!string.IsNullOrEmpty(lockDir))
            {
                Directory.CreateDirectory(lockDir);
                Skua.Core.Models.ClientFileSources.RestrictDirectoryPermissions(lockDir);
            }

            DateTime deadline = DateTime.UtcNow.AddMinutes(2);
            while (true)
            {
                try
                {
                    lockStream = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                    Skua.Core.Models.ClientFileSources.RestrictFilePermissions(lockPath);
                    break;
                }
                catch (IOException) when (DateTime.UtcNow < deadline)
                {
                    Thread.Sleep(25);
                }
                catch (IOException)
                {
                    ErrorType = ExecutionErrorTypes.Compilation;
                    ErrorMessage = "Timeout waiting for script compilation to complete.";
                    SetErrors(new ApplicationException(ErrorMessage));
                    return false;
                }
            }

            if (!string.IsNullOrEmpty(scriptName))
                DeleteOldVersions(scriptName, hash);

            if (File.Exists(outputPath))
            {
                if (FastVerifyAssembly(outputPath))
                {
                    if (loadContext != null)
                    {
                        using FileStream stream = File.OpenRead(outputPath);
                        Assembly = loadContext.LoadFromStream(stream);
                    }
                    else
                    {
                        Assembly = Assembly.LoadFrom(outputPath);
                    }
                    return true;
                }
                else
                {
                    try
                    {
                        File.Delete(outputPath);
                    }
                    catch
                    {
                    }
                }
            }

            if (!CompileAssemblyToDisk(source, outputPath))
                return false;

            Exception? lastLoadException = null;
            for (int attempt = 0; attempt < 10; attempt++)
            {
                try
                {
                    if (loadContext != null)
                    {
                        using FileStream stream = File.OpenRead(outputPath);
                        Assembly = loadContext.LoadFromStream(stream);
                    }
                    else
                    {
                        Assembly = Assembly.LoadFrom(outputPath);
                    }
                    return true;
                }
                catch (IOException ex) when (attempt < 9)
                {
                    lastLoadException = ex;
                    Thread.Sleep(50);
                }
                catch (Exception ex)
                {
                    lastLoadException = ex;
                    break;
                }
            }
            if (lastLoadException != null)
                SetErrors(lastLoadException);
            return false;
        }
        finally
        {
            // Keep the .lock inode intact; unlinking while another tab waits breaks flock mutual exclusion.
            lockStream?.Dispose();
        }
    }

    private bool CompileAssemblyToDisk(string source, string outputPath)
    {
        ClearErrors();

        SyntaxTree tree = CSharpSyntaxTree.ParseText(source.Trim(), _parseOptions);

        string fileName = Path.GetFileNameWithoutExtension(outputPath);
        int lastDash = fileName.LastIndexOf('-');
        string assemblyName = lastDash > 0 ? fileName[(lastDash + 1)..] : fileName;

        CSharpCompilation compilation = CSharpCompilation.Create(assemblyName)
            .WithOptions(_compilationOptions)
            .WithReferences(References)
            .AddSyntaxTrees(WithPlatformStubs(tree));

        if (SaveGeneratedCode)
            GeneratedClassCode = source;

        string tempPath = $"{outputPath}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (FileStream codeStream = new(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                if (!EmitCompilationToStream(compilation, codeStream))
                    return false;
            }

            File.Move(tempPath, outputPath, overwrite: true);
            return true;
        }
        catch (Exception ex)
        {
            SetErrors(ex);
            return false;
        }
        finally
        {
            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
        }
    }

    private static void TryRunCleanup()
    {
        lock (_cleanupLock)
        {
            if ((DateTime.Now - _lastCleanupTime) < _cleanupThrottle)
                return;

            Task.Run(() => CleanupOldCachedAssemblies());
            _lastCleanupTime = DateTime.Now;
        }
    }

    private static void CleanupOldCachedAssemblies()
    {
        try
        {
            if (!Directory.Exists(_cacheDirectory))
                return;

            string[] filePaths = Directory.GetFiles(_cacheDirectory, "*.dll");
            FileInfo[] files = new FileInfo[filePaths.Length];

            for (int i = 0; i < filePaths.Length; i++)
            {
                files[i] = new FileInfo(filePaths[i]);
            }

            DateTime now = DateTime.UtcNow;
            HashSet<FileInfo> filesToDelete = [];

            foreach (string lockFile in Directory.GetFiles(_cacheDirectory, "*.dll.lock"))
            {
                try
                {
                    if ((now - File.GetLastWriteTimeUtc(lockFile)) > _cacheExpiration)
                        File.Delete(lockFile);
                }
                catch
                {
                }
            }

            foreach (FileInfo file in files)
            {
                string scriptName = GetScriptNameFromCacheFile(file.Name);
                if (scriptName.Contains("Core", StringComparison.OrdinalIgnoreCase))
                    continue;

                TimeSpan age = now - file.LastWriteTimeUtc;
                if (age > _cacheExpiration)
                {
                    filesToDelete.Add(file);
                }
            }

            Dictionary<string, List<FileInfo>> scriptGroups = new();
            foreach (FileInfo file in files)
            {
                if (filesToDelete.Contains(file))
                    continue;

                string scriptName = GetScriptNameFromCacheFile(file.Name);
                if (string.IsNullOrEmpty(scriptName))
                    continue;

                if (!scriptGroups.ContainsKey(scriptName))
                {
                    scriptGroups[scriptName] = [];
                }
                scriptGroups[scriptName].Add(file);
            }

            foreach (KeyValuePair<string, List<FileInfo>> kvp in scriptGroups)
            {
                if (kvp.Value.Count > 1)
                {
                    FileInfo newest = kvp.Value.MaxBy(f => f.LastWriteTimeUtc)!;
                    foreach (FileInfo file in kvp.Value)
                    {
                        if (file != newest)
                            filesToDelete.Add(file);
                    }
                }
            }

            if (files.Length - filesToDelete.Count >= _maxCachedAssemblies)
            {
                List<FileInfo> remaining = [.. files.Except(filesToDelete)
                    .Where(f => !GetScriptNameFromCacheFile(f.Name).Contains("Core", StringComparison.OrdinalIgnoreCase))
                    .OrderBy(f => f.LastWriteTimeUtc)];
                int toRemove = remaining.Count - _maxCachedAssemblies + 1;

                for (int i = 0; i < toRemove && i < remaining.Count; i++)
                {
                    filesToDelete.Add(remaining[i]);
                }
            }

            foreach (FileInfo file in filesToDelete)
            {
                try
                {
                    file.Delete();
                }
                catch
                {
                    /* ignored */
                }
            }
        }
        catch
        {
        }
    }

    private static string GetScriptNameFromCacheFile(string fileName)
    {
        ReadOnlySpan<char> nameWithoutExt = Path.GetFileNameWithoutExtension(fileName.AsSpan());
        int lastDashIndex = nameWithoutExt.LastIndexOf('-');

        return lastDashIndex <= 0 ? string.Empty : new string(nameWithoutExt[(lastDashIndex + 1)..]);
    }

    private static void DeleteOldVersions(string scriptName, int currentHash)
    {
        try
        {
            if (!Directory.Exists(_cacheDirectory))
                return;

            foreach (string file in Directory.GetFiles(_cacheDirectory, $"*-{scriptName}.dll"))
            {
                string fileName = Path.GetFileName(file);
                string cachedScriptName = GetScriptNameFromCacheFile(fileName);

                if (cachedScriptName != scriptName)
                    continue;

                ReadOnlySpan<char> fileNameWithoutExt = Path.GetFileNameWithoutExtension(fileName.AsSpan());
                int dashIndex = fileNameWithoutExt.LastIndexOf('-');

                if (dashIndex > 0 && int.TryParse(fileNameWithoutExt[..dashIndex], out int fileHash) && fileHash != currentHash)
                {
                    try
                    {
                        File.Delete(file);
                    }
                    catch
                    {
                        // Locked files will be cleaned up by background throttle cleanup
                    }
                }
            }
        }
        catch
        {
        }
    }
}
