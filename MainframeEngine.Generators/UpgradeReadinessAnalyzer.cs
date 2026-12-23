using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace MainframeEngine.Generators;

/// <summary>
/// The 2.0 readiness rules (issue #426): node patterns whose replacement arrives with the ECS in 2.0. They are
/// info-level, so they never fail a build, warnings as errors included, and a command-line build does not print them;
/// <c>mfe upgrade --check</c> lists them. Each links to its entry in the upgrade guide (docs/upgrade/2.0/patterns.md).
/// The engine's own assembly is not analysed.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class UpgradeReadinessAnalyzer : DiagnosticAnalyzer
{
    private const string Category = "MainframeEngine.Upgrade";
    private const string Guide = "https://github.com/Mainframe-Games/mainframe-engine/blob/main/docs/upgrade/2.0/patterns.md#";

    public static readonly DiagnosticDescriptor NodeSubclass = new(
        "MF2002", "Node subclass",
        "'{0}' derives from {1}: in 2.0 a node type becomes components with systems",
        Category, DiagnosticSeverity.Info, isEnabledByDefault: true, helpLinkUri: Guide + "MF2002");

    public static readonly DiagnosticDescriptor ProcessOverride = new(
        "MF2003", "Per-node frame logic",
        "'{0}.{1}' is per-node frame logic: in 2.0 it becomes a system",
        Category, DiagnosticSeverity.Info, isEnabledByDefault: true, helpLinkUri: Guide + "MF2003");

    public static readonly DiagnosticDescriptor NodePathLookup = new(
        "MF2004", "Node looked up by path",
        "'{0}' finds a node by path: in 2.0 an entity is found by a query or held as a reference",
        Category, DiagnosticSeverity.Info, isEnabledByDefault: true, helpLinkUri: Guide + "MF2004");

    public static readonly DiagnosticDescriptor Signal = new(
        "MF2005", "[Signal] event",
        "[Signal] event '{0}': in 2.0 a signal becomes an event that systems read",
        Category, DiagnosticSeverity.Info, isEnabledByDefault: true, helpLinkUri: Guide + "MF2005");

    public static readonly DiagnosticDescriptor Group = new(
        "MF2006", "Node group",
        "'{0}' uses a node group: in 2.0 a group becomes a tag component and a query",
        Category, DiagnosticSeverity.Info, isEnabledByDefault: true, helpLinkUri: Guide + "MF2006");

    public static readonly DiagnosticDescriptor Instantiate = new(
        "MF2007", "PackedScene.Instantiate",
        "'PackedScene.{0}' builds a node tree: in 2.0 a prefab is spawned through commands",
        Category, DiagnosticSeverity.Info, isEnabledByDefault: true, helpLinkUri: Guide + "MF2007");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
        ImmutableArray.Create(NodeSubclass, ProcessOverride, NodePathLookup, Signal, Group, Instantiate);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(static start =>
        {
            var compilation = start.Compilation;
            if (compilation.AssemblyName == "MainframeEngine"
                || compilation.GetTypeByMetadataName("MainframeEngine.Node") is not { } node)
                return;
            var tree = compilation.GetTypeByMetadataName("MainframeEngine.SceneTree");
            var packedScene = compilation.GetTypeByMetadataName("MainframeEngine.PackedScene");
            var signal = compilation.GetTypeByMetadataName("MainframeEngine.SignalAttribute");

            start.RegisterSymbolAction(c =>
            {
                var type = (INamedTypeSymbol)c.Symbol;
                if (type.TypeKind == TypeKind.Class && type.BaseType is { } parent && DerivesFrom(parent, node) && type.Locations.Length > 0)
                    c.ReportDiagnostic(Diagnostic.Create(NodeSubclass, type.Locations[0], type.Name, parent.Name));
            }, SymbolKind.NamedType);

            start.RegisterSymbolAction(c =>
            {
                var method = (IMethodSymbol)c.Symbol;
                if (!method.IsOverride || method.Name is not ("OnProcess" or "OnPhysicsProcess") || method.Locations.Length == 0)
                    return;
                var declared = method;
                while (declared.OverriddenMethod is { } overridden)
                    declared = overridden;
                if (SymbolEqualityComparer.Default.Equals(declared.ContainingType, node))
                    c.ReportDiagnostic(Diagnostic.Create(ProcessOverride, method.Locations[0], method.ContainingType.Name, method.Name));
            }, SymbolKind.Method);

            start.RegisterSymbolAction(c =>
            {
                foreach (var attribute in c.Symbol.GetAttributes())
                {
                    if (SymbolEqualityComparer.Default.Equals(attribute.AttributeClass, signal) && c.Symbol.Locations.Length > 0)
                        c.ReportDiagnostic(Diagnostic.Create(Signal, c.Symbol.Locations[0], c.Symbol.Name));
                }
            }, SymbolKind.Event);

            start.RegisterOperationAction(c =>
            {
                var method = ((IInvocationOperation)c.Operation).TargetMethod.OriginalDefinition;
                var owner = method.ContainingType;
                DiagnosticDescriptor? rule = null;
                if (SymbolEqualityComparer.Default.Equals(owner, node))
                {
                    rule = method.Name switch
                    {
                        "GetNode" or "GetNodeOrNull" or "HasNode" => NodePathLookup,
                        "AddToGroup" or "RemoveFromGroup" or "IsInGroup" => Group,
                        _ => null,
                    };
                }
                else if (SymbolEqualityComparer.Default.Equals(owner, tree))
                {
                    rule = method.Name is "GetNodesInGroup" or "GetFirstNodeInGroup" or "HasGroup" or "CallGroup" ? Group : null;
                }
                else if (SymbolEqualityComparer.Default.Equals(owner, packedScene) && method.Name == "Instantiate")
                {
                    rule = Instantiate;
                }

                if (rule is not null)
                    c.ReportDiagnostic(Diagnostic.Create(rule, c.Operation.Syntax.GetLocation(), method.Name));
            }, OperationKind.Invocation);
        });
    }

    private static bool DerivesFrom(INamedTypeSymbol? type, INamedTypeSymbol target)
    {
        for (; type is not null; type = type.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(type, target))
                return true;
        }

        return false;
    }
}
