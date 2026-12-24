using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace MainframeEngine.Generators;

/// <summary>
/// Turns every static <c>[System]</c> method into a <c>MainframeEngine.Ecs.EcsSystem</c> nested in its class
/// (<c>IntegrateSystem</c> for <c>Integrate</c>): the access the scheduler plans with, read from the parameters, and the
/// chunk loop that calls the method. The class also gets <c>AddSystems(Schedules)</c>. See docs/engine/ecs.md#systems.
/// </summary>
[Generator]
public sealed class SystemGenerator : IIncrementalGenerator
{
    private const string Ecs = "MainframeEngine.Ecs";
    private const string G = "global::MainframeEngine.Ecs.";

    /// <inheritdoc />
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var systems = context.SyntaxProvider.ForAttributeWithMetadataName(
            Ecs + ".SystemAttribute",
            static (node, _) => node is MethodDeclarationSyntax,
            static (ctx, _) => Model(ctx));
        context.RegisterSourceOutput(systems.Collect(), static (spc, models) => Emit(spc, models));
    }

    private static SystemModel Model(GeneratorAttributeSyntaxContext context)
    {
        var method = (IMethodSymbol)context.TargetSymbol;
        var type = method.ContainingType;
        var location = LocationInfo.From(method.Locations.FirstOrDefault());
        var diagnostics = new List<DiagnosticInfo>();

        void Invalid(string reason) => diagnostics.Add(new DiagnosticInfo("MFG013", location, method.Name, reason));

        if (!method.IsStatic || !method.ReturnsVoid || method.IsGenericMethod)
            Invalid("must be a static, non-generic method that returns void");
        if (type.ContainingType is not null || type.IsGenericType || type.IsRecord || type.TypeKind is not (TypeKind.Class or TypeKind.Struct)
            || !type.DeclaringSyntaxReferences.All(static r => r.GetSyntax() is TypeDeclarationSyntax t && t.Modifiers.Any(SyntaxKind.PartialKeyword)))
        {
            Invalid($"must be declared in a top-level, non-generic partial class or struct; make '{type.Name}' partial so the generator can add the system to it");
        }

        var parameters = new List<SystemParameterModel>();
        foreach (var parameter in method.Parameters)
        {
            var kind = Classify(parameter, out var subject, out var reason);
            if (kind is null)
            {
                diagnostics.Add(new DiagnosticInfo("MFG014", LocationInfo.From(parameter.Locations.FirstOrDefault()), parameter.Name, reason));
                continue;
            }

            parameters.Add(new SystemParameterModel(parameter.Name, kind.Value, subject is null ? "" : subject.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)));
        }

        var perEntity = parameters.Any(static p => p.Kind is SystemParameterKind.Ref or SystemParameterKind.In or SystemParameterKind.Entity);
        var perChunk = parameters.Any(static p => p.Kind is SystemParameterKind.Span or SystemParameterKind.ReadOnlySpan or SystemParameterKind.Entities);
        if (perEntity && perChunk)
            Invalid("mixes per-entity parameters (ref, in, Entity) with per-chunk ones (Span, ReadOnlySpan); use one kind");

        var components = parameters.Where(static p => IsComponent(p.Kind)).Select(static p => p.Type).ToList();
        if (components.Distinct().Count() != components.Count)
            Invalid("takes the same component twice; one ref parameter reads and writes it");
        foreach (var group in parameters.Where(static p => p.Kind is SystemParameterKind.Res or SystemParameterKind.ResMut).GroupBy(static p => p.Type))
        {
            if (group.Count() > 1)
                Invalid("takes the same resource twice; one ResMut parameter reads and writes it");
        }

        foreach (var other in parameters.Where(static p => p.Kind is SystemParameterKind.Lookup or SystemParameterKind.LookupMut))
        {
            if (parameters.Any(p => !ReferenceEquals(p, other) && p.Type == other.Type && UsesComponent(p.Kind) && !(IsReadOnly(p.Kind) && IsReadOnly(other.Kind))))
                Invalid("writes a component that it also looks up; take it only as LookupMut, with Entity for the one the system runs on");
        }

        foreach (var group in parameters.Where(static p => p.Kind is SystemParameterKind.EventReader or SystemParameterKind.EventWriter).GroupBy(static p => p.Type))
        {
            if (group.Count() > 1)
                Invalid("takes the same events twice; a system reads or sends one type of event, and sends to other systems, not to itself");
        }

        if (parameters.Count(static p => p.Kind == SystemParameterKind.Commands) > 1)
            Invalid("takes Commands twice");

        var takesWorld = parameters.Any(static p => p.Kind == SystemParameterKind.World);
        var with = new List<string>();
        var without = new List<string>();
        var changed = new List<string>();
        var after = new List<string>();
        var before = new List<string>();
        foreach (var attribute in method.GetAttributes())
        {
            if (attribute.AttributeClass?.ContainingNamespace?.ToDisplayString() != Ecs)
                continue;
            switch (attribute.AttributeClass.Name)
            {
                case "WithAttribute": Types(attribute, with); break;
                case "WithoutAttribute": Types(attribute, without); break;
                case "ChangedAttribute": Types(attribute, changed); break;
                case "AfterAttribute": Other(attribute, after); break;
                case "BeforeAttribute": Other(attribute, before); break;
            }
        }

        if (takesWorld && (perEntity || perChunk || with.Count > 0 || without.Count > 0 || changed.Count > 0 || parameters.Any(static p => p.Kind is SystemParameterKind.Lookup or SystemParameterKind.LookupMut)))
            Invalid("takes the World, which has every entity already: it runs once, without component, Entity or Lookup parameters and without [With], [Without] or [Changed]");
        else if (components.Count == 0 && with.Count == 0 && changed.Count == 0)
        {
            if (parameters.Any(static p => p.Kind is SystemParameterKind.Entity or SystemParameterKind.Entities))
                Invalid("takes entities without saying which: add a component parameter or [With(typeof(...))]");
            if (without.Count > 0)
                Invalid("has [Without] but no component parameter or [With] to pick entities by");
        }

        var scheduleArguments = context.Attributes[0].ConstructorArguments;
        var schedule = scheduleArguments.Length == 1 && scheduleArguments[0].Value is int value ? value : 1;
        return new SystemModel(
            type.ContainingNamespace.IsGlobalNamespace ? null : type.ContainingNamespace.ToDisplayString(),
            type.Name,
            type.TypeKind == TypeKind.Struct ? "struct" : "class",
            method.Name,
            type.ToDisplayString() + "." + method.Name,
            schedule.ToString(System.Globalization.CultureInfo.InvariantCulture),
            EquatableArray.From(parameters),
            EquatableArray.From(with.Distinct()),
            EquatableArray.From(without.Distinct()),
            EquatableArray.From(changed.Distinct()),
            EquatableArray.From(after),
            EquatableArray.From(before),
            location,
            EquatableArray.From(diagnostics));
    }

    // By name, kind and type, not by place: .NET Hot Reload can add a field to the running code, but not give one another type.
    private static string FieldOf(SystemParameterModel parameter)
    {
        var type = parameter.Type.Substring(parameter.Type.LastIndexOf('.') + 1);
        return $"_{parameter.Name}{parameter.Kind}Of{new string([.. type.Where(char.IsLetterOrDigit)])}";
    }

    private static bool IsComponent(SystemParameterKind kind) =>
        kind is SystemParameterKind.Ref or SystemParameterKind.In or SystemParameterKind.Span or SystemParameterKind.ReadOnlySpan;

    private static bool UsesComponent(SystemParameterKind kind) => IsComponent(kind) || kind is SystemParameterKind.Lookup or SystemParameterKind.LookupMut;

    private static bool IsReadOnly(SystemParameterKind kind) => kind is SystemParameterKind.In or SystemParameterKind.ReadOnlySpan or SystemParameterKind.Lookup;

    // World.Res<T>(), World.Lookup<T>(), … give what the parameter gets.
    private static bool IsBound(SystemParameterKind kind) =>
        kind is SystemParameterKind.Res or SystemParameterKind.ResMut or SystemParameterKind.EventWriter or SystemParameterKind.Lookup or SystemParameterKind.LookupMut;

    private static void Types(AttributeData attribute, List<string> into)
    {
        if (attribute.ConstructorArguments.Length != 1 || attribute.ConstructorArguments[0].Kind != TypedConstantKind.Array)
            return;
        foreach (var value in attribute.ConstructorArguments[0].Values)
        {
            if (value.Value is ITypeSymbol type)
                into.Add(type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat));
        }
    }

    private static void Other(AttributeData attribute, List<string> into)
    {
        var arguments = attribute.ConstructorArguments;
        if (arguments.Length == 2 && arguments[0].Value is ITypeSymbol type && arguments[1].Value is string method)
            into.Add(type.ToDisplayString() + "." + method);
    }

    private static SystemParameterKind? Classify(IParameterSymbol parameter, out ITypeSymbol? subject, out string reason)
    {
        subject = null;
        reason = "";
        var type = parameter.Type;
        if (parameter.RefKind is RefKind.Ref or RefKind.In or RefKind.RefReadOnlyParameter)
        {
            subject = type;
            if (!IsComponentType(type, out reason))
                return null;
            return parameter.RefKind == RefKind.Ref ? SystemParameterKind.Ref : SystemParameterKind.In;
        }

        if (parameter.RefKind != RefKind.None)
        {
            reason = "cannot be an out parameter";
            return null;
        }

        if (InEcs(type, "Entity"))
            return SystemParameterKind.Entity;
        if (InEcs(type, "Commands"))
            return SystemParameterKind.Commands;
        if (InEcs(type, "World"))
            return SystemParameterKind.World;
        if (type is INamedTypeSymbol { IsGenericType: true, TypeArguments.Length: 1 } generic)
        {
            subject = generic.TypeArguments[0];
            if (InEcs(generic.OriginalDefinition, "Res"))
                return SystemParameterKind.Res;
            if (InEcs(generic.OriginalDefinition, "ResMut"))
                return SystemParameterKind.ResMut;
            if (InEcs(generic.OriginalDefinition, "EventReader"))
                return SystemParameterKind.EventReader;
            if (InEcs(generic.OriginalDefinition, "EventWriter"))
                return SystemParameterKind.EventWriter;
            if (InEcs(generic.OriginalDefinition, "Lookup") || InEcs(generic.OriginalDefinition, "LookupMut"))
            {
                if (!IsComponentType(subject, out reason))
                    return null;
                return generic.Name == "Lookup" ? SystemParameterKind.Lookup : SystemParameterKind.LookupMut;
            }

            var name = generic.OriginalDefinition.ToDisplayString();
            if (name == "System.ReadOnlySpan<T>" && InEcs(subject, "Entity"))
                return SystemParameterKind.Entities;
            if (name is "System.Span<T>" or "System.ReadOnlySpan<T>")
            {
                if (!IsComponentType(subject, out reason))
                    return null;
                return name == "System.Span<T>" ? SystemParameterKind.Span : SystemParameterKind.ReadOnlySpan;
            }
        }

        reason = $"has type '{type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)}', which a system cannot take: use 'ref T' or 'in T' for "
            + "a component, Entity, Res<T> or ResMut<T> for a world resource, EventReader<T> or EventWriter<T> for events, Lookup<T> or LookupMut<T> for a component of other entities, Commands, World for a system that runs alone, or Span<T>/ReadOnlySpan<T> for whole columns";
        return null;
    }

    private static bool IsComponentType(ITypeSymbol type, out string reason)
    {
        reason = "";
        var name = type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
        if (!type.IsUnmanagedType)
            reason = $"has type '{name}', which is not an unmanaged struct: components hold no references (strings, arrays, classes)" + ManagedField(type);
        else if (InEcs(type, "Entity"))
            reason = "takes Entity by reference; take it by value";
        else if (type.AllInterfaces.Any(static i => InEcs(i, "ITag")))
            reason = $"takes the tag '{name}', which has no data: filter with [With(typeof({name}))] instead";
        return reason.Length == 0;
    }

    // Names the field that makes a struct managed, through nested structs: "; its field 'Label.Text' is a string".
    private static string ManagedField(ITypeSymbol type)
    {
        var path = "";
        while (type.IsValueType)
        {
            var field = type.GetMembers().OfType<IFieldSymbol>().FirstOrDefault(static f => !f.IsStatic && !f.Type.IsUnmanagedType);
            if (field is null)
                return "";
            path += (path.Length == 0 ? "" : ".") + (field.AssociatedSymbol?.Name ?? field.Name);
            type = field.Type;
        }

        return path.Length == 0 ? "" : $"; its field '{path}' is a {type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)}";
    }

    private static bool InEcs(ITypeSymbol type, string name) =>
        type.Name == name && type.ContainingNamespace?.ToDisplayString() == Ecs;

    private static void Emit(SourceProductionContext context, ImmutableArray<SystemModel> models)
    {
        foreach (var model in models)
        {
            foreach (var diagnostic in model.Diagnostics)
                context.ReportDiagnostic(diagnostic.ToDiagnostic());
        }

        foreach (var group in models.Where(static m => m.Diagnostics.Count == 0).GroupBy(static m => (m.Namespace, m.ClassName)))
        {
            var systems = new List<SystemModel>();
            foreach (var model in group.OrderBy(static m => m.MethodName, System.StringComparer.Ordinal))
            {
                if (systems.Any(s => s.MethodName == model.MethodName))
                {
                    context.ReportDiagnostic(new DiagnosticInfo("MFG013", model.Location, model.MethodName,
                        "shares its name with another [System] method of the class; systems are named after their method, so rename one").ToDiagnostic());
                    continue;
                }

                systems.Add(model);
            }

            var first = systems[0];
            var hint = (first.Namespace is null ? "" : first.Namespace + ".") + first.ClassName;
            context.AddSource($"Systems_{hint}.g.cs", SourceText.From(Source(systems), Encoding.UTF8));
        }
    }

    private static string Source(List<SystemModel> systems)
    {
        var first = systems[0];
        var sb = new StringBuilder();
        sb.AppendLine("// <auto-generated/>");
        sb.AppendLine("#nullable enable");
        if (first.Namespace is not null)
            sb.Append("namespace ").Append(first.Namespace).AppendLine(";").AppendLine();
        sb.Append("partial ").Append(first.ClassKeyword).Append(' ').AppendLine(first.ClassName);
        sb.AppendLine("{");
        foreach (var system in systems)
            EmitSystem(sb, system);

        sb.AppendLine("    /// <summary>Adds this class's systems to <paramref name=\"schedules\"/>, each in its own schedule.</summary>");
        sb.Append("    public static void AddSystems(").Append(G).AppendLine("Schedules schedules)");
        sb.AppendLine("    {");
        foreach (var system in systems)
            sb.Append("        schedules.Add(new ").Append(system.MethodName).AppendLine("System());");
        sb.AppendLine("    }");
        sb.AppendLine("}");
        return sb.ToString();
    }

    private static void EmitSystem(StringBuilder sb, SystemModel system)
    {
        var parameters = system.Parameters.Items;
        var hasQuery = system.With.Count > 0 || system.Changed.Count > 0 || parameters.Any(static p => IsComponent(p.Kind));
        var perChunk = parameters.Any(static p => p.Kind is SystemParameterKind.Span or SystemParameterKind.ReadOnlySpan or SystemParameterKind.Entities);

        sb.Append("    /// <summary>The system that runs <see cref=\"").Append(system.MethodName).AppendLine("\"/>.</summary>");
        sb.Append("    public sealed class ").Append(system.MethodName).Append("System : ").Append(G).AppendLine("EcsSystem");
        sb.AppendLine("    {");
        for (var i = 0; i < parameters.Length; i++)
        {
            if (IsBound(parameters[i].Kind))
                sb.Append("        private ").Append(G).Append(parameters[i].Kind).Append('<').Append(parameters[i].Type).Append("> ").Append(FieldOf(parameters[i])).AppendLine(";");
            else if (parameters[i].Kind == SystemParameterKind.EventReader)
                sb.Append("        private ").Append(G).Append("EventCursor<").Append(parameters[i].Type).Append("> ").Append(FieldOf(parameters[i])).AppendLine(" = null!;");
        }

        sb.AppendLine("        /// <inheritdoc />");
        sb.Append("        public override string Name => \"").Append(system.FullName).AppendLine("\";").AppendLine();
        sb.AppendLine("        /// <inheritdoc />");
        sb.Append("        public override ").Append(G).Append("Schedule Schedule => (").Append(G).Append("Schedule)").Append(system.Schedule).AppendLine(";").AppendLine();

        sb.AppendLine("        /// <inheritdoc />");
        sb.Append("        protected override void Describe(").Append(G).AppendLine("SystemAccess access)");
        sb.AppendLine("        {");
        foreach (var parameter in parameters)
        {
            var access = parameter.Kind switch
            {
                SystemParameterKind.Ref or SystemParameterKind.Span => "Write<" + parameter.Type + ">",
                SystemParameterKind.In or SystemParameterKind.ReadOnlySpan => "Read<" + parameter.Type + ">",
                SystemParameterKind.Res => "ReadResource<" + parameter.Type + ">",
                SystemParameterKind.ResMut => "WriteResource<" + parameter.Type + ">",
                SystemParameterKind.EventReader => "ReadsEvents<" + parameter.Type + ">",
                SystemParameterKind.EventWriter => "SendsEvents<" + parameter.Type + ">",
                SystemParameterKind.Lookup => "LooksUp<" + parameter.Type + ">",
                SystemParameterKind.LookupMut => "LooksUpToWrite<" + parameter.Type + ">",
                SystemParameterKind.Commands => "Commands",
                SystemParameterKind.World => "WholeWorld",
                _ => null,
            };
            if (access is not null)
                sb.Append("            access.").Append(access).AppendLine("();");
        }

        // Looking at a component's change tick is a read: the system must not run beside one that writes it.
        foreach (var type in system.Changed)
        {
            if (!parameters.Any(p => IsComponent(p.Kind) && p.Type == type))
                sb.Append("            access.Read<").Append(type).AppendLine(">();");
        }

        foreach (var type in system.With)
            sb.Append("            access.Has<").Append(type).AppendLine(">();");
        foreach (var type in system.Without)
            sb.Append("            access.HasNot<").Append(type).AppendLine(">();");
        foreach (var name in system.After)
            sb.Append("            access.RunsAfter(\"").Append(name).AppendLine("\");");
        foreach (var name in system.Before)
            sb.Append("            access.RunsBefore(\"").Append(name).AppendLine("\");");
        sb.AppendLine("        }").AppendLine();

        if (parameters.Any(static p => p.Kind == SystemParameterKind.EventReader))
        {
            sb.AppendLine("        /// <inheritdoc />");
            sb.Append("        protected override void Attach(").Append(G).AppendLine("World world)");
            sb.AppendLine("        {");
            for (var i = 0; i < parameters.Length; i++)
            {
                if (parameters[i].Kind == SystemParameterKind.EventReader)
                    sb.Append("            ").Append(FieldOf(parameters[i])).Append(" = ReadEvents<").Append(parameters[i].Type).AppendLine(">(world);");
            }

            sb.AppendLine("        }").AppendLine();
        }

        if (parameters.Any(static p => IsBound(p.Kind)))
        {
            sb.AppendLine("        /// <inheritdoc />");
            sb.Append("        protected override void Bind(").Append(G).AppendLine("World world)");
            sb.AppendLine("        {");
            for (var i = 0; i < parameters.Length; i++)
            {
                if (IsBound(parameters[i].Kind))
                    sb.Append("            ").Append(FieldOf(parameters[i])).Append(" = world.").Append(parameters[i].Kind).Append('<').Append(parameters[i].Type).AppendLine(">();");
            }

            sb.AppendLine("        }").AppendLine();
        }

        sb.AppendLine("        /// <inheritdoc />");
        sb.Append("        protected override void Execute(").Append(G).AppendLine("ChunkView chunk)");
        sb.AppendLine("        {");
        if (hasQuery && system.Changed.Count > 0)
        {
            // Before any column is fetched for writing, which would mark it changed.
            sb.Append("            if (!(");
            sb.Append(string.Join(" || ", system.Changed.Select(static t => "chunk.HasChanged<" + t + ">(LastRunTick)")));
            sb.AppendLine("))");
            sb.AppendLine("                return;");
        }

        var arguments = new List<string>();
        for (var i = 0; i < parameters.Length; i++)
        {
            var p = parameters[i];
            switch (p.Kind)
            {
                case SystemParameterKind.Ref:
                    sb.Append("            var p").Append(i).Append(" = chunk.Column<").Append(p.Type).AppendLine(">();");
                    arguments.Add("ref p" + i + "[i]");
                    break;
                case SystemParameterKind.In:
                    sb.Append("            var p").Append(i).Append(" = chunk.ReadColumn<").Append(p.Type).AppendLine(">();");
                    arguments.Add("in p" + i + "[i]");
                    break;
                case SystemParameterKind.Span:
                    arguments.Add("chunk.Column<" + p.Type + ">()");
                    break;
                case SystemParameterKind.ReadOnlySpan:
                    arguments.Add("chunk.ReadColumn<" + p.Type + ">()");
                    break;
                case SystemParameterKind.Entity:
                    sb.Append("            var p").Append(i).AppendLine(" = chunk.Entities;");
                    arguments.Add("p" + i + "[i]");
                    break;
                case SystemParameterKind.Entities:
                    arguments.Add("chunk.Entities");
                    break;
                case SystemParameterKind.EventReader:
                    sb.Append("            var p").Append(i).Append(" = new ").Append(G).Append("EventReader<").Append(p.Type).Append(">(").Append(FieldOf(p)).AppendLine(");");
                    arguments.Add("p" + i);
                    break;
                case SystemParameterKind.Commands:
                    arguments.Add("Commands");
                    break;
                case SystemParameterKind.World:
                    arguments.Add("World");
                    break;
                default:
                    arguments.Add(FieldOf(p));
                    break;
            }
        }

        var call = system.MethodName + "(" + string.Join(", ", arguments) + ");";
        if (!hasQuery || perChunk)
        {
            sb.Append("            ").AppendLine(call);
        }
        else
        {
            sb.AppendLine("            var count = chunk.Count;");
            sb.AppendLine("            for (var i = 0; i < count; i++)");
            sb.Append("                ").AppendLine(call);
        }

        sb.AppendLine("        }");
        sb.AppendLine("    }").AppendLine();
    }
}
