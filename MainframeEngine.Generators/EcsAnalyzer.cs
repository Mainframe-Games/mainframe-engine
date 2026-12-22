using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace MainframeEngine.Generators;

/// <summary>
/// ECS mistakes that compile (docs/engine/ecs.md#analyzer-rules). MFG015: a lambda in a system that captures a variable
/// or <c>this</c> allocates on every call, on whichever worker runs it. MFG016: a tag has no column, so a field in one
/// is dropped without a word.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class EcsAnalyzer : DiagnosticAnalyzer
{
    private const string Ecs = "MainframeEngine.Ecs.";

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
        ImmutableArray.Create(Diagnostics.CapturingLambdaInSystem, Diagnostics.TagWithFields);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(static start =>
        {
            if (start.Compilation.GetTypeByMetadataName(Ecs + "SystemAttribute") is not { } attribute
                || start.Compilation.GetTypeByMetadataName(Ecs + "EcsSystem") is not { } system
                || start.Compilation.GetTypeByMetadataName(Ecs + "ITag") is not { } tag)
            {
                return;
            }

            start.RegisterOperationAction(c => CheckLambda(c, attribute, system), OperationKind.AnonymousFunction);
            start.RegisterSymbolAction(c => CheckTag(c, tag), SymbolKind.NamedType);
        });
    }

    private static void CheckLambda(OperationAnalysisContext context, INamedTypeSymbol attribute, INamedTypeSymbol system)
    {
        if (context.ContainingSymbol is not IMethodSymbol method || !IsSystem(method, attribute, system))
            return;

        var lambda = (IAnonymousFunctionOperation)context.Operation;
        foreach (var operation in lambda.Body.Descendants())
        {
            var captured = operation switch
            {
                ILocalReferenceOperation { Local: { IsConst: false } local } when !IsInside(local, lambda.Symbol) => local.Name,
                IParameterReferenceOperation { Parameter: var parameter } when !IsInside(parameter, lambda.Symbol) => parameter.Name,
                IInstanceReferenceOperation { ReferenceKind: InstanceReferenceKind.ContainingTypeInstance } => "this",
                _ => null,
            };
            if (captured is null)
                continue;
            context.ReportDiagnostic(Diagnostic.Create(Diagnostics.CapturingLambdaInSystem, lambda.Syntax.GetLocation(), method.Name, captured));
            return;
        }
    }

    private static bool IsSystem(IMethodSymbol method, INamedTypeSymbol attribute, INamedTypeSymbol system)
    {
        if (method.GetAttributes().Any(a => SymbolEqualityComparer.Default.Equals(a.AttributeClass, attribute)))
            return true;
        if (method.Name != "Execute" || !method.IsOverride)
            return false;
        for (var type = method.ContainingType.BaseType; type is not null; type = type.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(type, system))
                return true;
        }

        return false;
    }

    // A variable belongs to the lambda when the lambda, or a function nested in it, declares it.
    private static bool IsInside(ISymbol variable, IMethodSymbol lambda)
    {
        for (var owner = variable.ContainingSymbol; owner is IMethodSymbol; owner = owner.ContainingSymbol)
        {
            if (SymbolEqualityComparer.Default.Equals(owner, lambda))
                return true;
        }

        return false;
    }

    private static void CheckTag(SymbolAnalysisContext context, INamedTypeSymbol tag)
    {
        var type = (INamedTypeSymbol)context.Symbol;
        if (type.TypeKind != TypeKind.Struct || !type.AllInterfaces.Contains(tag, SymbolEqualityComparer.Default))
            return;
        if (type.GetMembers().OfType<IFieldSymbol>().FirstOrDefault(static f => !f.IsStatic && !f.IsConst) is not { } field)
            return;
        var name = field.AssociatedSymbol?.Name ?? field.Name; // an auto-property's backing field
        context.ReportDiagnostic(Diagnostic.Create(Diagnostics.TagWithFields, type.Locations[0], type.Name, name));
    }
}
