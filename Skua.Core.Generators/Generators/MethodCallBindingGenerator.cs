using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Skua.Core.Generators.Extensions;
using Skua.Core.Generators.Models;
using System.Collections.Immutable;
using System.Linq;
using static Skua.Core.Generators.Attributes;

namespace Skua.Core.Generators;

[Generator]
public partial class MethodCallBindingGenerator : IIncrementalGenerator
{
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        // Register the attribute source
        context.RegisterPostInitializationOutput(i => i.AddSource($"{MethodCallBindingName}Attribute.g.cs", MethodCallBindingSource));

        // Gather info for all annotated methods using ForAttributeWithMetadataName
        IncrementalValuesProvider<(ClassInfo ClassInfo, Result<MethodCallBindingPropertyInfo?> Info)> methodInfoWithErrors =
            context.SyntaxProvider
            .ForAttributeWithMetadataName(
                MethodCallBindingFullName,
                static (node, _) => node is MethodDeclarationSyntax,
                static (ctx, _) =>
                {
                    IMethodSymbol methodSymbol = (IMethodSymbol)ctx.TargetSymbol;
                    MethodDeclarationSyntax methodDeclaration = (MethodDeclarationSyntax)ctx.TargetNode;
                    ClassInfo classInfo = methodSymbol.GetClassInfo();
                    MethodCallBindingPropertyInfo? methodInfo = Execute.TryGetInfo(methodSymbol, methodDeclaration, out ImmutableArray<Diagnostic> diagnostics);

                    return (classInfo, new Result<MethodCallBindingPropertyInfo?>(methodInfo, diagnostics));
                });

        // Output the diagnostics
        context.ReportDiagnostics(methodInfoWithErrors.Select(static (item, _) => item.Info.Errors));

        // Get the filtered sequence to enable caching
        IncrementalValuesProvider<(ClassInfo ClassInfo, MethodCallBindingPropertyInfo Info)> methodInfo =
            methodInfoWithErrors
            .Where(static item => item.Info.Value is not null)
            .Select(static (item, _) => (item.ClassInfo, item.Info.Value!))
            .WithComparers(ClassInfo.Comparer.Default, MethodCallBindingPropertyInfo.Comparer.Default);

        // Split and group by containing type
        IncrementalValuesProvider<(ClassInfo ClassInfo, ImmutableArray<MethodCallBindingPropertyInfo> Methods)> groupedMethodInfo =
            methodInfo
            .GroupBy(ClassInfo.Comparer.Default)
            .WithComparers(ClassInfo.Comparer.Default, MethodCallBindingPropertyInfo.Comparer.Default.ForImmutableArray());

        // Generate the methods
        context.RegisterSourceOutput(groupedMethodInfo, static (context, item) =>
        {
            Execute.GenerateClass(item.ClassInfo, item.Methods, MethodCallBindingName, context);
        });
    }
}