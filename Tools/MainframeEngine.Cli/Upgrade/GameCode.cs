using System.Reflection;
using System.Text.Json;
using MainframeEngine.Serialization;
using MainframeEngine.Upgrade;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace MainframeEngine.Cli.Upgrade;

/// <summary>An exported property of a node class, and the field it becomes.</summary>
/// <param name="Name">Its name.</param>
/// <param name="Type">The type of the field.</param>
/// <param name="Initializer">What a new one has; null for nothing.</param>
/// <param name="Kind">What becomes of it.</param>
/// <param name="Member">The declaration.</param>
internal sealed record NodeExport(string Name, string Type, string? Initializer, GameExportKind Kind, MemberDeclarationSyntax Member);

/// <summary>A signal of a node class, and the values it has.</summary>
internal sealed record NodeSignal(string Name, IReadOnlyList<string>? Types, MemberDeclarationSyntax Member);

/// <summary>A class of the game that derives from a node.</summary>
internal sealed class NodeClass
{
    /// <summary>The first is where its component goes.</summary>
    public required List<(SourceFile File, ClassDeclarationSyntax Syntax)> Parts { get; init; }

    public required string EngineType { get; init; }

    public NodeClass? Base { get; init; }

    public string Name => Parts[0].Syntax.Identifier.Text;

    /// <summary>The component, or the drawing.</summary>
    public required string Component { get; init; }

    public required string SceneName { get; init; }

    public required int Version { get; init; }

    public bool Draws { get; set; }

    public List<NodeExport> Exports { get; } = [];

    public List<NodeSignal> Signals { get; } = [];

    public Dictionary<string, JsonElement> Defaults { get; } = new(StringComparer.Ordinal);

    /// <summary>What the tool saw and could not do.</summary>
    public List<string> Notes { get; } = [];

    public IEnumerable<MemberDeclarationSyntax> Members => Parts.SelectMany(static part => part.Syntax.Members);

    public IEnumerable<MethodDeclarationSyntax> Callbacks => Members.OfType<MethodDeclarationSyntax>()
        .Where(static method => method.Modifiers.Any(SyntaxKind.OverrideKeyword) && GameCode.Callbacks.Contains(method.Identifier.Text));

    public IEnumerable<NodeClass> Line => Base is null ? [this] : Base.Line.Append(this);
}

/// <summary>A C# file of the project.</summary>
internal sealed record SourceFile(string Path, string Text, CompilationUnitSyntax Root);

/// <summary>
/// The node classes in a 1.x game's code, for <c>mfe upgrade --to 2.0</c>. It reads syntax only: the code does not compile with the engine of 2.0, and nothing says that the one of 1.x is still
/// there. So a type is known by its simple name, as scenes know it.
/// </summary>
internal sealed class GameCode
{
    /// <summary>The callbacks that a node class overrides.</summary>
    public static readonly IReadOnlySet<string> Callbacks = new HashSet<string>(StringComparer.Ordinal)
    {
        "OnEnterTree", "OnReady", "OnExitTree", "OnProcess", "OnPhysicsProcess", "OnInput", "OnUnhandledInput", "OnDraw", "OnLocaleChanged", "OnTransformChanged",
    };

    /// <summary>The types of the 1.x engine that 2.0 does not have, by their simple names.</summary>
    public static readonly IReadOnlySet<string> GoneTypes = ReadGoneTypes();

    // Also in a CanvasDrawing, or not of the node.
    private static readonly HashSet<string> s_nodeMembers =
    [
        .. typeof(Node2D).GetProperties(BindingFlags.Instance | BindingFlags.Public).Select(static property => property.Name),
        "Tree", "Input", "GetNode", "GetNodeOrNull", "GetParent", "Children", "AddChild", "RemoveChild", "QueueFree", "Free", "CreateTween", "Owner", "Transform", "GlobalPosition", "GlobalRotation",
        "GlobalTransform", "GlobalScale", "Rotation", "ToLocal", "ToGlobal", "GetGlobalMousePosition", "GetLocalMousePosition", "CallDeferred", "Atr", "AddToGroup", "IsInGroup", "IsInsideTree",
    ];

    private static readonly HashSet<string> s_values =
    [
        "bool", "byte", "sbyte", "short", "ushort", "int", "uint", "long", "ulong", "float", "double",
        "Vector2", "Vector3", "Vector4", "Quaternion", "Transform3D", "Transform2D", "Rect2", "Rect2I", "Vector2I", "Color", "Aabb",
    ];

    private readonly Dictionary<string, List<(SourceFile File, ClassDeclarationSyntax Syntax)>> _classes = new(StringComparer.Ordinal);
    private readonly HashSet<string> _enums = new(StringComparer.Ordinal);
    private readonly HashSet<string> _structs = new(StringComparer.Ordinal);
    private readonly HashSet<string> _spaces = new(StringComparer.Ordinal);
    private readonly Dictionary<string, NodeClass?> _nodes = new(StringComparer.Ordinal);

    private GameCode(List<SourceFile> files)
    {
        Files = files;
        foreach (var file in files)
        {
            _spaces.UnionWith(file.Root.DescendantNodes().OfType<BaseNamespaceDeclarationSyntax>().Select(NamespaceOf));
            foreach (var type in file.Root.DescendantNodes().OfType<BaseTypeDeclarationSyntax>())
            {
                if (type is EnumDeclarationSyntax)
                    _enums.Add(type.Identifier.Text);
                else if (type is StructDeclarationSyntax && HasAttribute(type.AttributeLists, "SerializableValue"))
                    _structs.Add(type.Identifier.Text);
                else if (type is ClassDeclarationSyntax { Parent: BaseNamespaceDeclarationSyntax or CompilationUnitSyntax } declaration)
                    (_classes.TryGetValue(type.Identifier.Text, out var parts) ? parts : _classes[type.Identifier.Text] = []).Add((file, declaration));
            }
        }

        foreach (var name in _classes.Keys.Order(StringComparer.Ordinal))
        {
            if (NodeOf(name) is { } node)
                Nodes.Add(node);
        }

        foreach (var node in Nodes)
            Read(node);
        foreach (var node in Nodes)
            node.Draws = OnlyDraws(node);
        foreach (var node in Nodes)
            ReadConstructor(node);
    }

    public IReadOnlyList<SourceFile> Files { get; }

    /// <inheritdoc cref="Names.Uses"/>
    public bool Uses(SyntaxNode syntax, IReadOnlySet<string> types) => Names.Uses(syntax, types, _spaces);

    /// <summary>The namespace that something is in, or that a declaration is of; "" for none.</summary>
    public static string NamespaceOf(SyntaxNode syntax) =>
        string.Join('.', syntax.AncestorsAndSelf().OfType<BaseNamespaceDeclarationSyntax>().Select(static it => it.Name.ToString()).Reverse());

    /// <summary>The node classes, by name.</summary>
    public List<NodeClass> Nodes { get; } = [];

    public static GameCode Read(string root, IEnumerable<string> files)
    {
        var options = new CSharpParseOptions(LanguageVersion.Preview, preprocessorSymbols: ["DEBUG", "TRACE"]);
        return new GameCode([.. files.Select(file =>
        {
            var text = File.ReadAllText(file);
            return new SourceFile(Path.GetRelativePath(root, file).Replace('\\', '/'), text, CSharpSyntaxTree.ParseText(text, options, file).GetCompilationUnitRoot());
        })]);
    }

    /// <summary>The node classes as the reader of scenes needs them.</summary>
    public IReadOnlyList<GameNodeType> SceneTypes()
    {
        var made = new Dictionary<NodeClass, GameNodeType>();
        return [.. Nodes.Select(Make)];

        GameNodeType Make(NodeClass node) => made.TryGetValue(node, out var known) ? known : made[node] = new GameNodeType
        {
            Name = node.SceneName,
            Component = node.Draws ? node.SceneName : node.Component,
            Base = node.Base is null ? null : Make(node.Base),
            EngineType = node.EngineType,
            Exports = [.. node.Exports.Select(static export => new GameExport(export.Name, export.Kind))],
            Defaults = node.Defaults,
            Draws = node.Draws,
            Version = node.Version,
        };
    }

    /// <summary>Whether a class derives from <c>Resource</c>.</summary>
    public bool IsResource(string name, int depth = 0)
    {
        if (_classes.TryGetValue(name, out var parts))
            return depth < 32 && parts.Exists(part => BasesOf(part.Syntax).Any(above => IsResource(above, depth + 1)));
        return name == nameof(Resource) || TypeRegistry.Get(name) is not null || EngineType(name)?.IsAssignableTo(typeof(Resource)) == true;
    }

    public static bool HasAttribute(SyntaxList<AttributeListSyntax> lists, string name) => AttributeOf(lists, name) is not null;

    private static AttributeSyntax? AttributeOf(SyntaxList<AttributeListSyntax> lists, string name) => lists.SelectMany(static list => list.Attributes)
        .FirstOrDefault(attribute => SimpleName(attribute.Name) is var given && (given == name || given == name + "Attribute"));

    /// <summary>A type by its last name; null for one that is no name, such as an array.</summary>
    public static string? SimpleName(TypeSyntax type) => type switch
    {
        QualifiedNameSyntax { Left: var left } when left.ToString().StartsWith("System", StringComparison.Ordinal) && !left.ToString().StartsWith("System.Numerics", StringComparison.Ordinal) => type.ToString(),
        QualifiedNameSyntax qualified => qualified.Right.Identifier.Text,
        AliasQualifiedNameSyntax alias => alias.Name.Identifier.Text,
        SimpleNameSyntax simple => simple.Identifier.Text,
        PredefinedTypeSyntax predefined => predefined.Keyword.Text,
        NullableTypeSyntax nullable => SimpleName(nullable.ElementType),
        _ => null,
    };

    private static HashSet<string> ReadGoneTypes()
    {
        using var stream = typeof(GameCode).Assembly.GetManifestResourceStream("GoneTypes.txt")!;
        using var reader = new StreamReader(stream);
        return new HashSet<string>(reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries), StringComparer.Ordinal);
    }

    private static IEnumerable<string> BasesOf(ClassDeclarationSyntax type) => type.BaseList?.Types.Select(static it => SimpleName(it.Type)).OfType<string>() ?? [];

    private static Type? EngineType(string name) => s_engineTypes.Value.GetValueOrDefault(name);

    private static readonly Lazy<Dictionary<string, Type>> s_engineTypes = new(static () => typeof(Engine).Assembly.GetExportedTypes()
        .Where(static type => !type.IsNested && !type.IsGenericType).GroupBy(static type => type.Name).ToDictionary(static group => group.Key, static group => group.First(), StringComparer.Ordinal));

    private static bool IsEngineNode(string name) => name == nameof(Node) || typeof(Node).Assembly.GetType($"{typeof(Node).Namespace}.{name}")?.IsAssignableTo(typeof(Node)) == true;

    private NodeClass? NodeOf(string name)
    {
        if (_nodes.TryGetValue(name, out var known))
            return known;
        _nodes[name] = null; // for one that derives from itself
        var parts = _classes[name];
        foreach (var above in parts.SelectMany(static part => BasesOf(part.Syntax)))
        {
            var from = _classes.ContainsKey(above) ? NodeOf(above) : null;
            if (from is null && (_classes.ContainsKey(above) || !IsEngineNode(above)))
                continue;
            var attributes = new SyntaxList<AttributeListSyntax>(parts.SelectMany(static part => part.Syntax.AttributeLists));
            var sceneName = AttributeOf(attributes, "TypeName")?.ArgumentList?.Arguments.FirstOrDefault()?.Expression is LiteralExpressionSyntax given ? given.Token.ValueText : name;
            return _nodes[name] = new NodeClass
            {
                Parts = [.. parts.OrderBy(static part => part.File.Path, StringComparer.Ordinal)],
                Base = from,
                EngineType = from?.EngineType ?? above,
                SceneName = sceneName,
                Component = ComponentSchemas.Find(name) is null ? name : $"Game{name}", // two components cannot have one name in scene files
                Version = AttributeOf(attributes, "SerializedVersion")?.ArgumentList?.Arguments.FirstOrDefault()?.Expression is LiteralExpressionSyntax { Token.Value: int version } ? version : 1,
            };
        }

        return null;
    }

    private void Read(NodeClass node)
    {
        foreach (var (file, syntax) in node.Parts)
        {
            foreach (var member in syntax.Members)
            {
                var exported = HasAttribute(member.AttributeLists, "Export");
                switch (member)
                {
                    case PropertyDeclarationSyntax property when exported:
                        node.Exports.Add(Export(node, file, property.Identifier.Text, property.Type, InitializerOf(node, property), property));
                        break;
                    case FieldDeclarationSyntax fields when exported:
                        foreach (var variable in fields.Declaration.Variables)
                            node.Exports.Add(Export(node, file, variable.Identifier.Text, fields.Declaration.Type, variable.Initializer?.Value, fields));
                        break;
                    case EventFieldDeclarationSyntax signal when HasAttribute(member.AttributeLists, "Signal"):
                        foreach (var variable in signal.Declaration.Variables)
                            node.Signals.Add(new NodeSignal(variable.Identifier.Text, ArgumentsOf(signal.Declaration.Type), signal));
                        break;
                }

                foreach (var replicated in (string[])["Replicated", "Rpc"])
                {
                    if (HasAttribute(member.AttributeLists, replicated))
                        node.Notes.Add($"[{replicated}] {NameOf(member)}: entities are replicated by components (MF2013)");
                }
            }

            if (syntax.TypeParameterList is not null)
                node.Notes.Add("is generic, which a component cannot be");
            foreach (var assignment in syntax.DescendantNodes().OfType<AssignmentExpressionSyntax>())
            {
                if (assignment.Left is IdentifierNameSyntax { Identifier.Text: "ProcessPriority" or "ProcessMode" })
                    node.Notes.Add($"sets {assignment}; say it with the order and the schedule of its systems (MF2003)");
            }
        }
    }

    public static string NameOf(MemberDeclarationSyntax member) => member switch
    {
        PropertyDeclarationSyntax property => property.Identifier.Text,
        MethodDeclarationSyntax method => method.Identifier.Text,
        FieldDeclarationSyntax field => string.Join(", ", field.Declaration.Variables.Select(static it => it.Identifier.Text)),
        EventFieldDeclarationSyntax signal => string.Join(", ", signal.Declaration.Variables.Select(static it => it.Identifier.Text)),
        BaseTypeDeclarationSyntax type => type.Identifier.Text,
        DelegateDeclarationSyntax type => type.Identifier.Text,
        _ => member.Kind().ToString(),
    };

    /// <summary>What a class of the game outside of any other has in it.</summary>
    public IEnumerable<MemberDeclarationSyntax> MembersOf(string name) => _classes.GetValueOrDefault(name)?.SelectMany(static part => part.Syntax.Members) ?? [];

    private static IReadOnlyList<string>? ArgumentsOf(TypeSyntax type)
    {
        if (type is NullableTypeSyntax nullable)
            type = nullable.ElementType;
        if (type is QualifiedNameSyntax qualified)
            type = qualified.Right;
        return type switch
        {
            IdentifierNameSyntax { Identifier.Text: "Action" } => [],
            GenericNameSyntax { Identifier.Text: "Action" } action => [.. action.TypeArgumentList.Arguments.Select(static it => it.ToString())],
            _ => null,
        };
    }

    // The value of a new one: the property's own, or that of the field it returns.
    private static ExpressionSyntax? InitializerOf(NodeClass node, PropertyDeclarationSyntax property)
    {
        if (property.Initializer is { } initializer)
            return initializer.Value;
        var getter = property.AccessorList?.Accessors.FirstOrDefault(static accessor => accessor.IsKind(SyntaxKind.GetAccessorDeclaration));
        var returned = getter?.ExpressionBody?.Expression ?? (getter?.Body?.Statements is [ReturnStatementSyntax { Expression: { } value }] ? value : null);
        if (returned is null)
        {
            if (getter?.Body is not null)
                node.Notes.Add($"{property.Identifier.Text} works out what it returns; check what a new one has");
            return null;
        }

        var field = (returned as IdentifierNameSyntax)?.Identifier.Text;
        var variable = node.Members.OfType<FieldDeclarationSyntax>().SelectMany(static it => it.Declaration.Variables).FirstOrDefault(it => it.Identifier.Text == field);
        if (variable is null)
            node.Notes.Add($"{property.Identifier.Text} returns {returned}; check what a new one has");
        return variable?.Initializer?.Value;
    }

    private NodeExport Export(NodeClass node, SourceFile file, string name, TypeSyntax type, ExpressionSyntax? initializer, MemberDeclarationSyntax member)
    {
        var simple = SimpleName(type);
        var isNullable = type is NullableTypeSyntax;
        var nothing = initializer is null or LiteralExpressionSyntax { RawKind: (int)SyntaxKind.NullLiteralExpression or (int)SyntaxKind.DefaultLiteralExpression }
            or PostfixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.SuppressNullableWarningExpression };
        if (simple == "string")
            return new NodeExport(name, "StringName", nothing ? null : initializer!.ToString(), GameExportKind.Value, member);
        if (simple == nameof(NodePath))
        {
            if (!nothing)
                node.Notes.Add($"{name} is {initializer} unless a scene says otherwise; an entity has no such default");
            return new NodeExport(name, "Entity", null, GameExportKind.Entity, member);
        }

        var isDrawingColor = simple == "Color" && file.Root.Usings.Any(static it => it.NamespaceOrType.ToString() is "System.Drawing" or "System.Drawing.Color");
        if (simple is not null && !isDrawingColor && (s_values.Contains(simple) || _enums.Contains(simple) || _structs.Contains(simple) || (EngineType(simple)?.IsEnum == true && !GoneTypes.Contains(simple))))
            return new NodeExport(name, type.ToString(), nothing && !isNullable && initializer is null ? null : initializer?.ToString(), GameExportKind.Value, member);
        if (simple is not null && (simple == "PackedScene" || IsResource(simple)))
        {
            if (!nothing)
                node.Notes.Add($"{name} is {initializer} unless a scene says otherwise; set it where the entity is spawned");
            var resource = simple == "PackedScene" ? "EntityScene" : type is NullableTypeSyntax nullable ? nullable.ElementType.ToString() : type.ToString();
            return new NodeExport(name, $"ResourceHandle<{resource}>", null, GameExportKind.Value, member);
        }

        node.Notes.Add($"{name} is of type {type}, which a component cannot hold: use several fields, entities, or a Resource with a ResourceHandle");
        return new NodeExport(name, type.ToString(), null, GameExportKind.Unsupported, member);
    }

    private bool OnlyDraws(NodeClass node)
    {
        if (node.EngineType != nameof(Node2D) || node.Base is not null || node.Signals.Count > 0 || node.Callbacks.Select(static it => it.Identifier.Text).ToArray() is not ["OnDraw"])
            return false;
        var own = node.Members.SelectMany(static member => NameOf(member).Split(", ")).ToHashSet(StringComparer.Ordinal);
        return !node.Members.Any(member => Uses(member, GoneTypes)
            || member.DescendantNodes().OfType<IdentifierNameSyntax>().Any(it => s_nodeMembers.Contains(it.Identifier.Text) && !own.Contains(it.Identifier.Text) && Names.IsFree(it)));
    }

    private static void ReadConstructor(NodeClass node)
    {
        foreach (var constructor in node.Members.OfType<ConstructorDeclarationSyntax>())
        {
            var statements = constructor.Body?.Statements.ToArray() ?? [];
            var expressions = constructor.ExpressionBody is { } single ? [single.Expression] : statements.OfType<ExpressionStatementSyntax>().Select(static it => it.Expression).ToArray();
            if (node.Draws)
                continue; // it stays
            if (constructor.ParameterList.Parameters.Count > 0 || expressions.Length < statements.Length)
                node.Notes.Add("has a constructor that does more than set properties; spawn the entity with what it needs");
            foreach (var expression in expressions)
            {
                if (expression is AssignmentExpressionSyntax { RawKind: (int)SyntaxKind.SimpleAssignmentExpression, Left: IdentifierNameSyntax { Identifier.Text: var name }, Right: var right }
                    && (node.Line.Any(above => above.Exports.Exists(export => export.Name == name && export.Kind != GameExportKind.Unsupported)) || EngineProperty(node, name))
                    && ValueOf(right) is { } value)
                    node.Defaults[name] = value;
                else
                    node.Notes.Add($"its constructor does '{expression}'; spawn the entity with that");
            }
        }
    }

    private static bool EngineProperty(NodeClass node, string name) =>
        typeof(Node).Assembly.GetType($"{typeof(Node).Namespace}.{node.EngineType}")?.GetProperty(name) is { } property && property.IsDefined(typeof(ExportAttribute));

    // As a scene file has it; null for what is no constant.
    private static JsonElement? ValueOf(ExpressionSyntax expression)
    {
        switch (expression)
        {
            case LiteralExpressionSyntax { Token.Value: string or bool or int or uint or long or float or double } literal:
                return JsonSerializer.SerializeToElement(literal.Token.Value, literal.Token.Value!.GetType());
            case PrefixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.UnaryMinusExpression } minus when ValueOf(minus.Operand) is { ValueKind: JsonValueKind.Number } number:
                return JsonElement.Parse("-" + number.GetRawText());
            case MemberAccessExpressionSyntax { Expression: var type, Name.Identifier.Text: var member }
                when type.ToString().Split('.')[^1] is var name && ((EngineType(name) ?? typeof(Node).Assembly.GetType($"{typeof(Node).Namespace}.{name}")) is { IsEnum: true } known && Enum.IsDefined(known, member)):
                return JsonSerializer.SerializeToElement(member);
            case BaseObjectCreationExpressionSyntax { Initializer: null, ArgumentList.Arguments: { Count: >= 2 and <= 4 } arguments } creation
                when creation is ImplicitObjectCreationExpressionSyntax || (creation as ObjectCreationExpressionSyntax)?.Type.ToString() is "Vector2" or "Vector3" or "Vector4" or "Vector2I":
                var parts = arguments.Select(static argument => ValueOf(argument.Expression)).ToArray();
                return parts.All(static part => part is { ValueKind: JsonValueKind.Number }) ? JsonSerializer.SerializeToElement(parts) : null;
            default:
                return null;
        }
    }
}

/// <summary>What names a piece of syntax has in it.</summary>
internal static class Names
{
    /// <summary>Whether it names one of the types.</summary>
    /// <param name="syntax">The code.</param>
    /// <param name="types">Their simple names.</param>
    /// <param name="spaces">The game's namespaces, which may stand before a type of it.</param>
    public static bool Uses(SyntaxNode syntax, IReadOnlySet<string> types, IReadOnlySet<string> spaces) =>
        syntax.DescendantNodesAndSelf().OfType<SimpleNameSyntax>().Any(name => types.Contains(name.Identifier.Text) && IsType(name, spaces));

    /// <summary>Whether a name stands for itself, and is no member of something that is named before it, or an argument's.</summary>
    public static bool IsFree(SimpleNameSyntax name) => name.Parent switch
    {
        MemberAccessExpressionSyntax access when access.Name == name => access.Expression is ThisExpressionSyntax or BaseExpressionSyntax,
        MemberBindingExpressionSyntax or NameColonSyntax or NameEqualsSyntax => false,
        AssignmentExpressionSyntax { Parent: InitializerExpressionSyntax } assignment when assignment.Left == name => false,
        _ => true,
    };

    private static bool IsType(SimpleNameSyntax name, IReadOnlySet<string> spaces)
    {
        switch (name.Parent)
        {
            case QualifiedNameSyntax qualified when qualified.Right == name:
                return IsSpace(qualified.Left);
            case MemberAccessExpressionSyntax access when access.Name == name:
                return IsSpace(access.Expression); // MainframeEngine.Timer
        }

        if (!IsFree(name))
            return false;

        // A property or a variable may be called as a type.
        var isExpression = name.Parent is MemberAccessExpressionSyntax or ArgumentSyntax or AssignmentExpressionSyntax or InvocationExpressionSyntax or BinaryExpressionSyntax or EqualsValueClauseSyntax
            or ReturnStatementSyntax or ArrowExpressionClauseSyntax or ConditionalAccessExpressionSyntax or PostfixUnaryExpressionSyntax or PrefixUnaryExpressionSyntax or ElementAccessExpressionSyntax;
        return !isExpression || !name.Ancestors().OfType<TypeDeclarationSyntax>().Any(type => type.Members.Any(member => GameCode.NameOf(member).Split(", ").Contains(name.Identifier.Text)));

        bool IsSpace(SyntaxNode left) => left.ToString() is var text && (text.StartsWith("MainframeEngine", StringComparison.Ordinal) || spaces.Contains(text));
    }
}
