using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Emit;
using System.Collections.Concurrent;
using System.Text;

namespace Skua.Core;

/// <summary>
/// Turns script source into an assembly file. Everything that needs the C# compiler lives here, so a client that
/// only runs cached scripts never loads it.
/// </summary>
internal static class ScriptEmitter
{
    public static readonly CSharpCompilationOptions CompilationOptions = new(
        OutputKind.DynamicallyLinkedLibrary,
        optimizationLevel: OptimizationLevel.Release,
        concurrentBuild: true,
        deterministic: true,
        reportSuppressedDiagnostics: false);
    public static readonly CSharpParseOptions ParseOptions = new(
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
            """, ParseOptions);

    internal static IEnumerable<SyntaxTree> WithPlatformStubs(SyntaxTree tree)
        => _nonWindowsFormsStubTree is null ? [tree] : [tree, _nonWindowsFormsStubTree];

    /// <summary>Loads the references, reusing those already in <paramref name="loaded"/> and skipping files that can't be read.</summary>
    public static List<PortableExecutableReference> LoadReferences(IEnumerable<string> paths, ConcurrentDictionary<string, Lazy<PortableExecutableReference>>? loaded = null)
    {
        List<PortableExecutableReference> references = [];
        foreach (string path in paths)
        {
            try
            {
                references.Add(loaded is null
                    ? MetadataReference.CreateFromFile(path)
                    : loaded.GetOrAdd(path, file => new(() => MetadataReference.CreateFromFile(file))).Value);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or BadImageFormatException)
            {
                // A Lazy keeps its exception: drop it, so a file that becomes readable again is loaded on a later compile.
                loaded?.TryRemove(path, out _);
            }
        }
        return references;
    }

    /// <summary>Compiles <paramref name="source"/> into <paramref name="outputPath"/>.</summary>
    /// <returns>The compiler errors, or null on success.</returns>
    public static string? Emit(string source, string outputPath, bool debug, IEnumerable<PortableExecutableReference> references)
    {
        SyntaxTree tree = CSharpSyntaxTree.ParseText(source.Trim(), ParseOptions);

        string fileName = Path.GetFileNameWithoutExtension(outputPath);
        int lastDash = fileName.LastIndexOf('-');
        string assemblyName = lastDash > 0 ? fileName[(lastDash + 1)..] : fileName;

        CSharpCompilation compilation = CSharpCompilation.Create(assemblyName)
            .WithOptions(CompilationOptions)
            .WithReferences(references)
            .AddSyntaxTrees(WithPlatformStubs(tree));

        // Written next to its final name and moved at the end, so an interrupted compile never leaves half an assembly.
        string temporaryPath = $"{outputPath}.{Guid.NewGuid():N}.tmp";
        EmitResult result;
        try
        {
            using (FileStream codeStream = new(temporaryPath, FileMode.CreateNew, FileAccess.Write))
            {
                result = debug
                    ? compilation.Emit(codeStream, options: new EmitOptions(debugInformationFormat: DebugInformationFormat.Embedded))
                    : compilation.Emit(codeStream);
            }

            if (result.Success)
            {
                File.Move(temporaryPath, outputPath, true);
                return null;
            }
        }
        finally
        {
            File.Delete(temporaryPath);
        }

        StringBuilder errors = new();
        foreach (Diagnostic diagnostic in result.Diagnostics)
        {
            if (diagnostic.IsWarningAsError || diagnostic.Severity == DiagnosticSeverity.Error)
                errors.AppendLine(diagnostic.ToString());
        }
        return errors.ToString();
    }
}
