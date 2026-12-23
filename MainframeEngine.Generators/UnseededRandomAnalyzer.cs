using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace MainframeEngine.Generators;

/// <summary>
/// MF2001: <c>Random.Shared</c> and <c>new Random()</c> give other numbers every run, so a seeded run or an input
/// replay cannot repeat. <c>GameRandom</c> (seeded by <c>--seed</c>) replaces both; <c>new Random(seed)</c> is fine.
/// A warning: the replacement exists, and a project that wants the old behaviour somewhere says so with a pragma.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class UnseededRandomAnalyzer : DiagnosticAnalyzer
{
    public static readonly DiagnosticDescriptor Rule = new(
        "MF2001", "Random numbers without the run's seed",
        "'{0}' gives different numbers every run; use GameRandom, which --seed and input replays repeat",
        "MainframeEngine.Determinism", DiagnosticSeverity.Warning, isEnabledByDefault: true,
        helpLinkUri: "https://github.com/Mainframe-Games/mainframe-engine/blob/main/docs/input/input-replay.md#seeded-runs");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = ImmutableArray.Create(Rule);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(static start =>
        {
            if (start.Compilation.GetTypeByMetadataName("System.Random") is not { } random)
                return;
            start.RegisterOperationAction(c =>
            {
                var property = ((IPropertyReferenceOperation)c.Operation).Property;
                if (property.Name == "Shared" && SymbolEqualityComparer.Default.Equals(property.ContainingType, random))
                    c.ReportDiagnostic(Diagnostic.Create(Rule, c.Operation.Syntax.GetLocation(), "Random.Shared"));
            }, OperationKind.PropertyReference);
            start.RegisterOperationAction(c =>
            {
                var creation = (IObjectCreationOperation)c.Operation;
                if (creation.Arguments.Length == 0 && SymbolEqualityComparer.Default.Equals(creation.Type, random))
                    c.ReportDiagnostic(Diagnostic.Create(Rule, c.Operation.Syntax.GetLocation(), "new Random()"));
            }, OperationKind.ObjectCreation);
        });
    }
}
