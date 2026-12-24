using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace MainframeEngine.Generators;

/// <summary>A component with <c>[Replicated]</c> on it or on its fields.</summary>
/// <param name="FullName">The struct as code names it.</param>
/// <param name="IsTag">Whether it has no values: only whether an entity has it is replicated.</param>
/// <param name="Fields">Its replicated fields, a bit of the mask each.</param>
/// <param name="Diagnostics">What is wrong with it.</param>
internal sealed record ReplicatedComponentModel(
    string FullName,
    bool IsTag,
    EquatableArray<ReplicatedModel> Fields,
    EquatableArray<DiagnosticInfo> Diagnostics);

/// <summary>
/// Writes an <c>IReplicationCodec</c> for every component with <c>[Replicated]</c>: how networked entities have its fields on other peers.
/// See docs/networking/replication-of-entities.md.
/// </summary>
[Generator]
public sealed class ReplicatedComponentGenerator : IIncrementalGenerator
{
    private const string Net = "global::MainframeEngine.Networking";
    private const string TagInterface = "MainframeEngine.Ecs.ITag";

    /// <inheritdoc />
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var components = context.SyntaxProvider.ForAttributeWithMetadataName(
                TypeModelBuilder.ReplicatedAttribute,
                static (node, _) => node is TypeDeclarationSyntax || node.FirstAncestorOrSelf<TypeDeclarationSyntax>() is StructDeclarationSyntax or RecordDeclarationSyntax,
                static (ctx, _) => (ctx.TargetSymbol as INamedTypeSymbol ?? ctx.TargetSymbol.ContainingType) is { TypeKind: TypeKind.Struct } type ? Model(type) : null)
            .Where(static model => model is not null);
        var assemblyName = context.CompilationProvider.Select(static (compilation, _) => compilation.AssemblyName ?? "Assembly");
        context.RegisterSourceOutput(components.Collect().Combine(assemblyName), static (spc, input) => Emit(spc, input.Left!, input.Right));
    }

    private static ReplicatedComponentModel Model(INamedTypeSymbol type)
    {
        var location = LocationInfo.From(type.Locations.FirstOrDefault());
        var diagnostics = new List<DiagnosticInfo>();
        var fields = new List<ReplicatedModel>();
        var isTag = type.AllInterfaces.Any(static i => i.ToDisplayString() == TagInterface);
        var name = type.ToDisplayString(TypeModelBuilder.TypeFormat);

        void Refuse(string why) => diagnostics.Add(new DiagnosticInfo(Diagnostics.InvalidReplicated.Id, location, type.Name, why));

        if (!type.IsUnmanagedType || type.IsRefLikeType || type.IsReadOnly)
            Refuse("must be an unmanaged struct that is not readonly to be a replicated component");
        else if (TypeModelBuilder.IsGenericOrInGeneric(type) || !TypeModelBuilder.IsAccessibleFromAssembly(type))
            Refuse("must be public or internal and not generic, so that the generated code can use it");
        if (diagnostics.Count > 0)
            return new ReplicatedComponentModel(name, isTag, EquatableArray.From(fields), EquatableArray.From(diagnostics));

        var whole = TypeModelBuilder.GetAttribute(type, TypeModelBuilder.ReplicatedAttribute);
        var interpolateAll = whole?.NamedArguments.Any(static a => a.Key == "Interpolate" && a.Value.Value is true) == true;
        foreach (var member in type.GetMembers())
        {
            if (TypeModelBuilder.GetAttribute(member, TypeModelBuilder.ReplicatedAttribute) is { } own)
            {
                if (TypeModelBuilder.BuildReplicated(member, own, diagnostics) is { } model)
                    fields.Add(model);
            }
            else if (whole is not null && member is IFieldSymbol { IsStatic: false, IsReadOnly: false, IsImplicitlyDeclared: false, DeclaredAccessibility: Accessibility.Public } field)
            {
                if (TypeModelBuilder.NetValue(field.Name, field.Type, requireEquatable: true, out var error) is { } value)
                    fields.Add(new ReplicatedModel(value, interpolateAll && TypeModelBuilder.IsInterpolatable(field.Type)));
                else
                    diagnostics.Add(new DiagnosticInfo(Diagnostics.InvalidReplicated.Id, LocationInfo.From(field.Locations.FirstOrDefault()) ?? location, field.Name, error ?? ""));
            }
        }

        if (fields.Count == 0 && !isTag && diagnostics.Count == 0)
            Refuse("has no public fields to replicate; a component that only says something by being there is a tag (ITag)");
        if (fields.Count > TypeModelBuilder.MaxReplicatedPerType)
            diagnostics.Add(new DiagnosticInfo(Diagnostics.TooManyReplicated.Id, location, type.Name, fields.Count.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        return new ReplicatedComponentModel(name, isTag, EquatableArray.From(fields), EquatableArray.From(diagnostics));
    }

    private static void Emit(SourceProductionContext context, ImmutableArray<ReplicatedComponentModel> models, string assemblyName)
    {
        var valid = new List<ReplicatedComponentModel>();
        foreach (var model in models.GroupBy(static m => m.FullName).Select(static g => g.First()).OrderBy(static m => m.FullName, System.StringComparer.Ordinal))
        {
            foreach (var diagnostic in model.Diagnostics)
                context.ReportDiagnostic(diagnostic.ToDiagnostic());
            if (model.Diagnostics.Count == 0)
                valid.Add(model);
        }

        if (valid.Count == 0)
            return;

        var sb = new StringBuilder();
        sb.AppendLine("// <auto-generated/> by MainframeEngine.Generators: components with [Replicated] on the wire.");
        sb.AppendLine("#nullable disable");
        sb.AppendLine("#pragma warning disable");
        sb.AppendLine();
        sb.AppendLine("namespace MainframeEngine.Generated");
        sb.AppendLine("{");
        sb.AppendLine("    [global::System.CodeDom.Compiler.GeneratedCode(\"MainframeEngine.Generators\", \"1.0\")]");
        sb.AppendLine($"    internal static class ReplicatedComponents_{RegistrationEmitter.Sanitize(assemblyName)}");
        sb.AppendLine("    {");
        sb.AppendLine("        [global::System.Runtime.CompilerServices.ModuleInitializer]");
        sb.AppendLine("        internal static void Register()");
        sb.AppendLine("        {");
        for (var i = 0; i < valid.Count; i++)
        {
            var plain = valid[i].FullName.Replace("global::", "");
            sb.AppendLine($"            {Net}.ReplicationRegistry.Register(new {Net}.ReplicatedComponent<{valid[i].FullName}, Codec{i}>({SymbolDisplay.FormatLiteral(plain, true)}, 0x{SchemaHash(valid[i]):X8}u));");
        }

        sb.AppendLine("        }");
        for (var i = 0; i < valid.Count; i++)
            EmitCodec(sb, valid[i], i);
        sb.AppendLine("    }");
        sb.AppendLine("}");
        context.AddSource("MainframeEngine.ReplicatedComponents.g.cs", SourceText.From(sb.ToString(), Encoding.UTF8));
    }

    private static void EmitCodec(StringBuilder sb, ReplicatedComponentModel model, int index)
    {
        const string i2 = "        ";
        const string i3 = "            ";
        const string i4 = "                ";
        var type = model.FullName;
        var fields = model.Fields.Items;
        var interpolated = 0UL;
        for (var i = 0; i < fields.Length; i++)
            interpolated |= fields[i].Interpolate ? 1UL << i : 0;

        sb.AppendLine();
        sb.AppendLine($"{i2}private readonly struct Codec{index} : {Net}.IReplicationCodec<{type}>");
        sb.AppendLine($"{i2}{{");
        sb.AppendLine($"{i3}public static int FieldCount => {fields.Length};");
        sb.AppendLine($"{i3}public static ulong Interpolated => {interpolated}UL;");
        sb.AppendLine($"{i3}public static {type} Create() => new {type}();");
        Method($"ulong Differences(in {type} a, in {type} b)", first: "var mask = 0UL;", last: "return mask;",
            each: static (field, member, bit) => $"if (!global::System.Collections.Generic.EqualityComparer<{field.Value.Type}>.Default.Equals(a.{member}, b.{member})) mask |= {bit};");
        Method($"void Write({Net}.NetBufferWriter writer, in {type} value, ulong mask)",
            each: static (field, member, bit) => $"if ((mask & {bit}) != 0) {{ var v = value.{member}; {ReplicationEmitter.WriteStatement(field.Value, "v", "writer")} }}");
        Method($"void Read({Net}.NetBufferReader reader, ref {type} value, ulong mask)",
            each: static (field, member, bit) => $"if ((mask & {bit}) != 0) {{ {ReplicationEmitter.ReadStatement(field.Value, "v", "reader")} value.{member} = v; }}");
        Method($"void Copy(in {type} source, ref {type} target, ulong mask)",
            each: static (_, member, bit) => $"if ((mask & {bit}) != 0) target.{member} = source.{member};");
        Method($"void Blend(in {type} first, in {type} second, float t, ref {type} target)",
            each: static (field, member, _) => field.Interpolate ? $"target.{member} = {Net}.NetLerp.Lerp(first.{member}, second.{member}, t);" : null);
        sb.AppendLine($"{i2}}}");

        void Method(string signature, System.Func<ReplicatedModel, string, string, string?> each, string? first = null, string? last = null)
        {
            sb.AppendLine($"{i3}public static {signature}");
            sb.AppendLine($"{i3}{{");
            if (first is not null)
                sb.AppendLine(i4 + first);
            for (var i = 0; i < fields.Length; i++)
            {
                if (each(fields[i], TypeModelBuilder.Identifier(fields[i].Value.Name), $"(1UL << {i})") is { } line)
                    sb.AppendLine(i4 + line);
            }

            if (last is not null)
                sb.AppendLine(i4 + last);
            sb.AppendLine($"{i3}}}");
        }
    }

    private static uint SchemaHash(ReplicatedComponentModel model)
    {
        var hash = 2166136261u;
        foreach (var c in string.Join("|", model.Fields.Select(static f => $"{f.Value.Name}:{f.Value.Type}:{f.Interpolate}")))
            hash = unchecked((hash ^ c) * 16777619u);
        return hash;
    }
}
