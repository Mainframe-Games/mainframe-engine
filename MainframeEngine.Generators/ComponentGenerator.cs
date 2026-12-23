using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace MainframeEngine.Generators;

/// <summary>A struct with <c>[Component]</c>.</summary>
/// <param name="FullName">The struct as code names it.</param>
/// <param name="FileName">What scene files call it.</param>
/// <param name="Fields">The array of its fields, as an expression.</param>
/// <param name="Version">The version of its fields.</param>
/// <param name="Migrations">The steps from older versions.</param>
/// <param name="Location">Where it is.</param>
/// <param name="Diagnostics">What is wrong with it.</param>
internal sealed record ComponentModel(
    string FullName,
    string FileName,
    string Fields,
    int Version,
    EquatableArray<MigrationModel> Migrations,
    LocationInfo? Location,
    EquatableArray<DiagnosticInfo> Diagnostics);

/// <summary>
/// Registers a <c>ComponentSchema</c> for every struct with <c>[Component]</c>: how scene files hold its public fields, without
/// reflection. See docs/assets/entity-scenes.md#components.
/// </summary>
[Generator]
public sealed class ComponentGenerator : IIncrementalGenerator
{
    private const string Ser = "global::MainframeEngine.Serialization";
    private const string Ecs = "MainframeEngine.Ecs";

    /// <inheritdoc />
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var components = context.SyntaxProvider.ForAttributeWithMetadataName(
            Ecs + ".ComponentAttribute",
            static (node, _) => node is TypeDeclarationSyntax,
            static (ctx, _) => Model(ctx));
        var assemblyName = context.CompilationProvider.Select(static (compilation, _) => compilation.AssemblyName ?? "Assembly");
        context.RegisterSourceOutput(components.Collect().Combine(assemblyName), static (spc, input) => Emit(spc, input.Left, input.Right));
    }

    private static ComponentModel Model(GeneratorAttributeSyntaxContext context)
    {
        var type = (INamedTypeSymbol)context.TargetSymbol;
        var location = LocationInfo.From(type.Locations.FirstOrDefault());
        var diagnostics = new List<DiagnosticInfo>();

        if (!type.IsUnmanagedType || type.IsRefLikeType || type.IsReadOnly)
            diagnostics.Add(new DiagnosticInfo("MFG017", location, type.Name, "must be an unmanaged struct that is not readonly: a component holds no strings, arrays or classes"));
        else if (TypeModelBuilder.IsGenericOrInGeneric(type) || !TypeModelBuilder.IsAccessibleFromAssembly(type))
            diagnostics.Add(new DiagnosticInfo("MFG017", location, type.Name, "must be public or internal and not generic, so that the generated code can use it"));

        var computed = context.Attributes[0].NamedArguments.Any(static a => a.Key == "Computed" && a.Value.Value is true);
        var refersToEntities = false;
        var fields = diagnostics.Count > 0 || computed ? "" : Fields(type, location, type.Name, diagnostics, ref refersToEntities);
        if (refersToEntities && !type.AllInterfaces.Any(static i => i.ToDisplayString() == Ecs + ".IEntityReferences"))
            diagnostics.Add(new DiagnosticInfo("MFG017", location, type.Name, "has an Entity field, so it must implement IEntityReferences: copies of a scene refer to their own entities"));

        var migrations = new List<MigrationModel>();
        foreach (var method in type.GetMembers().OfType<IMethodSymbol>())
        {
            if (TypeModelBuilder.GetAttribute(method, TypeModelBuilder.SerializedMigrationAttribute) is { } migration
                && TypeModelBuilder.BuildMigration(method, migration, diagnostics) is { } model)
                migrations.Add(model);
        }

        return new ComponentModel(
            type.ToDisplayString(TypeModelBuilder.TypeFormat),
            TypeModelBuilder.GetAttribute(type, TypeModelBuilder.TypeNameAttribute)?.ConstructorArguments.FirstOrDefault().Value as string ?? type.Name,
            fields,
            TypeModelBuilder.GetAttribute(type, TypeModelBuilder.SerializedVersionAttribute)?.ConstructorArguments.FirstOrDefault().Value as int? ?? 1,
            EquatableArray.From(migrations),
            location,
            EquatableArray.From(diagnostics));
    }

    private static string Fields(INamedTypeSymbol type, LocationInfo? location, string component, List<DiagnosticInfo> diagnostics, ref bool refersToEntities)
    {
        var fields = new List<string>();
        var name = type.ToDisplayString(TypeModelBuilder.TypeFormat);
        foreach (var field in type.GetMembers().OfType<IFieldSymbol>())
        {
            if (field.IsStatic || field.IsReadOnly || field.IsImplicitlyDeclared || field.DeclaredAccessibility != Accessibility.Public)
                continue;
            if (CodecFor(field.Type, location, component, diagnostics, ref refersToEntities) is not { } codec)
            {
                var display = field.Type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
                diagnostics.Add(new DiagnosticInfo("MFG017", LocationInfo.From(field.Locations.FirstOrDefault()) ?? location, component,
                    $"has the field '{field.Name}' of type '{display}', which scene files cannot hold; make it internal, or give the type [SerializableValue] and a codec"));
                continue;
            }

            var member = TypeModelBuilder.Identifier(field.Name);
            var value = field.Type.ToDisplayString(TypeModelBuilder.TypeFormat);
            fields.Add($"new {Ser}.ComponentField<{name}, {value}>({SymbolDisplay.FormatLiteral(field.Name, true)}, " +
                       $"static (in {name} c) => c.{member}, static (ref {name} c, {value} v) => c.{member} = v, {codec})");
        }

        return string.Join(", ", fields);
    }

    private static string? CodecFor(ITypeSymbol type, LocationInfo? location, string component, List<DiagnosticInfo> diagnostics, ref bool refersToEntities)
    {
        const string codecs = Ser + ".Codecs";
        if (TypeModelBuilder.CodecFor(type) is { } known)
            return known;
        if (type is not INamedTypeSymbol { TypeKind: TypeKind.Struct } named)
            return null;

        var display = named.ToDisplayString(TypeModelBuilder.TypeFormat);
        if (named.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
            return CodecFor(named.TypeArguments[0], location, component, diagnostics, ref refersToEntities) is { } inner ? $"{codecs}.NullableOf({inner})" : null;
        if (named.ContainingNamespace?.ToDisplayString() == Ecs)
        {
            switch (named.Name)
            {
                case "Entity":
                    refersToEntities = true;
                    return $"{codecs}.Get<{display}>()";
                case "AudioBusName":
                case "StringName":
                    return $"{codecs}.Get<{display}>()";
                case "ResourceHandle" when named.TypeArguments.Length == 1:
                    return $"{codecs}.HandleOf<{named.TypeArguments[0].ToDisplayString(TypeModelBuilder.TypeFormat)}>()";
            }
        }

        // Another struct: an object with its own public fields.
        if (named.IsGenericType || !TypeModelBuilder.IsAccessibleFromAssembly(named))
            return null;
        var fields = Fields(named, location, component, diagnostics, ref refersToEntities);
        return fields.Length == 0
            ? null
            : $"{codecs}.StructOf<{display}>(static () => new {display}(), new {Ser}.ComponentField<{display}>[] {{ {fields} }})";
    }

    private static void Emit(SourceProductionContext context, ImmutableArray<ComponentModel> models, string assemblyName)
    {
        var valid = new List<ComponentModel>();
        foreach (var model in models.OrderBy(static m => m.FullName, System.StringComparer.Ordinal))
        {
            foreach (var diagnostic in model.Diagnostics)
                context.ReportDiagnostic(diagnostic.ToDiagnostic());
            if (model.Diagnostics.Count > 0)
                continue;
            if (valid.Any(other => other.FileName == model.FileName))
            {
                context.ReportDiagnostic(new DiagnosticInfo("MFG017", model.Location, model.FileName,
                    "shares its name with another [Component]; rename one or add [TypeName(\"...\")]").ToDiagnostic());
                continue;
            }

            valid.Add(model);
        }

        if (valid.Count == 0)
            return;

        var sb = new StringBuilder();
        sb.AppendLine("// <auto-generated/> by MainframeEngine.Generators: how scene files hold components.");
        sb.AppendLine("#nullable disable");
        sb.AppendLine("#pragma warning disable");
        sb.AppendLine();
        sb.AppendLine("namespace MainframeEngine.Generated");
        sb.AppendLine("{");
        sb.AppendLine("    [global::System.CodeDom.Compiler.GeneratedCode(\"MainframeEngine.Generators\", \"1.0\")]");
        sb.AppendLine($"    internal static class ComponentRegistration_{RegistrationEmitter.Sanitize(assemblyName)}");
        sb.AppendLine("    {");
        sb.AppendLine("        [global::System.Runtime.CompilerServices.ModuleInitializer]");
        sb.AppendLine("        internal static void Register()");
        sb.AppendLine("        {");
        foreach (var model in valid)
        {
            var migrations = string.Join(", ", model.Migrations.Select(m =>
                $"new {Ser}.MigrationInfo({m.FromVersion}, static p => {model.FullName}.{TypeModelBuilder.Identifier(m.MethodName)}(p))"));
            sb.AppendLine($"            {Ser}.ComponentSchemas.Register(new {Ser}.ComponentSchema<{model.FullName}>(");
            sb.AppendLine($"                {SymbolDisplay.FormatLiteral(model.FileName, true)}, static () => new {model.FullName}(),");
            sb.AppendLine($"                new {Ser}.ComponentField<{model.FullName}>[] {{ {model.Fields} }},");
            sb.AppendLine($"                {model.Version}, new {Ser}.MigrationInfo[] {{ {migrations} }}));");
        }

        sb.AppendLine("        }");
        sb.AppendLine("    }");
        sb.AppendLine("}");
        context.AddSource("MainframeEngine.ComponentRegistration.g.cs", SourceText.From(sb.ToString(), Encoding.UTF8));
    }
}
