using System.Text;
using MainframeEngine.Ecs;
using MainframeEngine.Upgrade;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace MainframeEngine.Cli.Upgrade;

/// <summary>One class that is to be ported by hand: a line of the worklist of <c>mfe upgrade --to 2.0</c>.</summary>
internal sealed record WorkItem(string Type, string File, string Became)
{
    /// <summary>The class it derived from.</summary>
    public string? Base { get; init; }

    public IReadOnlyList<string> Callbacks { get; init; } = [];

    public IReadOnlyList<string> Signals { get; init; } = [];

    /// <summary>The groups it asks for or joins, as the code has them.</summary>
    public IReadOnlyList<string> Groups { get; init; } = [];

    /// <summary>The node paths it asks for, as the code has them.</summary>
    public IReadOnlyList<string> Paths { get; init; } = [];

    public IReadOnlyList<string> Notes { get; init; } = [];

    /// <summary>The entries of docs/upgrade/2.0/patterns.md that apply.</summary>
    public IReadOnlyList<string> Guide { get; init; } = [];
}

/// <summary>An autoload of <c>project.mfproj</c>.</summary>
internal sealed record Autoload(string Name, string? Type, string? Scene, bool Enabled);

/// <summary>
/// The code step of <c>mfe upgrade --to 2.0</c> (docs/upgrade/2.0/converting.md): node classes become components, with a system for each callback that has the old body in a comment, and code that
/// needs what is gone is switched off with <c>#if MAINFRAME_1X</c>. The result compiles and does nothing yet.
/// </summary>
internal sealed class CodeScaffold
{
    public const string Symbol = "MAINFRAME_1X";

    /// <summary>The class with the setup of the game.</summary>
    public const string SetupClass = "UpgradedGame";

    private const string Guide = "docs/upgrade/2.0/patterns.md";

    private readonly GameCode _code;
    private readonly HashSet<string> _gone;
    private readonly HashSet<string> _extensions = new(StringComparer.Ordinal);
    private readonly Dictionary<SourceFile, List<(int Start, int End, string Text)>> _edits = [];
    private readonly HashSet<SourceFile> _needEcs = [];
    private readonly List<string> _systems = [];

    private CodeScaffold(GameCode code)
    {
        _code = code;
        _gone = [.. GameCode.GoneTypes, .. code.Nodes.Where(static node => !node.Draws).Select(static node => node.Name)];
    }

    /// <summary>The files to write, by their path in the project.</summary>
    public SortedDictionary<string, string> Files { get; } = new(StringComparer.Ordinal);

    public List<WorkItem> Work { get; } = [];

    /// <param name="code">The code of the game.</param>
    /// <param name="root">The project's folder.</param>
    /// <param name="groups">The groups that the scenes have.</param>
    /// <param name="autoloads">What <c>project.mfproj</c> loaded.</param>
    /// <param name="engineSystems">The engine's systems that the scenes need and a game adds itself.</param>
    public static CodeScaffold Make(GameCode code, string root, IReadOnlyCollection<string> groups, IReadOnlyList<Autoload> autoloads, IReadOnlyCollection<string> engineSystems)
    {
        var made = new CodeScaffold(code);
        var units = made.SwitchOff();
        foreach (var node in code.Nodes)
        {
            if (node.Draws)
                made.Draw(node);
            else
                made.Port(node);
        }

        made.Mend(units);
        if (code.Nodes.Count > 0 || groups.Count > 0 || autoloads.Count > 0)
            made.Setup(root, groups, autoloads, engineSystems);
        made.Usings(units);
        foreach (var (file, edits) in made._edits)
        {
            var text = new StringBuilder(file.Text);
            foreach (var (start, end, replacement) in edits.OrderByDescending(static edit => edit.Start).ThenByDescending(static edit => edit.End))
                text.Remove(start, end - start).Insert(start, replacement);
            made.Files[file.Path] = text.ToString();
        }

        made.Work.Sort(static (a, b) => string.CompareOrdinal(a.File, b.File) is not 0 and var order ? order : string.CompareOrdinal(a.Type, b.Type));
        return made;
    }

    private void Edit(SourceFile file, int start, int end, string text) =>
        (_edits.TryGetValue(file, out var edits) ? edits : _edits[file] = []).Add((start, end, text));

    private static string LineEnd(SourceFile file) => file.Text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";

    // Types and statements that use what is gone, and those that use them.
    private HashSet<SyntaxNode> SwitchOff()
    {
        var nodes = _code.Nodes.SelectMany(static node => node.Parts).Select(static part => (SyntaxNode)part.Syntax).ToHashSet();
        var units = new List<(SourceFile File, MemberDeclarationSyntax Syntax, string Name)>();
        foreach (var file in _code.Files)
        {
            foreach (var member in file.Root.DescendantNodes(static node => node is CompilationUnitSyntax or BaseNamespaceDeclarationSyntax).OfType<MemberDeclarationSyntax>())
            {
                if (member is not BaseNamespaceDeclarationSyntax && !nodes.Contains(member))
                    units.Add((file, member, (member as BaseTypeDeclarationSyntax)?.Identifier.Text ?? (member as DelegateDeclarationSyntax)?.Identifier.Text ?? ""));
            }
        }

        var off = new HashSet<SyntaxNode>();
        for (var more = true; more;)
        {
            more = false;
            foreach (var (file, syntax, name) in units)
            {
                if (off.Contains(syntax) || !(name.Length > 0 && _gone.Contains(name)) && !NeedsWhatIsGone(file, syntax, name))
                    continue;
                if (syntax is GlobalStatementSyntax && syntax.DescendantNodes().OfType<InvocationExpressionSyntax>().Any(IsRun))
                    continue; // the start of the game, which is mended
                off.Add(syntax);
                if (name.Length > 0)
                    Lose(name);
                more = true;
            }
        }

        foreach (var group in units.Where(unit => off.Contains(unit.Syntax)).GroupBy(static unit => (unit.File, unit.Name)))
        {
            foreach (var (file, syntax, _) in group)
            {
                var end = LineEnd(file);
                var start = StartOfLine(file.Text, syntax.SpanStart, syntax.FullSpan.Start);
                var stop = file.Text.IndexOf('\n', syntax.Span.End) is >= 0 and var at ? at + 1 : file.Text.Length;
                Edit(file, start, start, $"#if {Symbol}{end}");
                Edit(file, stop, stop, $"{(stop > 0 && file.Text[stop - 1] != '\n' ? end : "")}#endif{end}");
            }

            var first = group.First();
            var uses = _gone.Where(name => name != first.Name && group.Any(unit => _code.Uses(unit.Syntax, new HashSet<string> { name }))).Order(StringComparer.Ordinal).ToArray();
            Work.Add(new WorkItem(first.Name.Length > 0 ? first.Name : "(top-level code)", first.File.Path, $"#if {Symbol}")
            {
                Notes = [$"uses {string.Join(", ", uses)}; port it, or delete it if 2.0 does without"],
                Guide = GuideFor(group.Select(static unit => (SyntaxNode)unit.Syntax), []),
            });
        }

        return off;

        // The comments above it go with it.
        static int StartOfLine(string text, int at, int least)
        {
            var start = text.LastIndexOf('\n', Math.Max(at - 1, 0)) + 1;
            while (start > least)
            {
                var above = start < 2 ? 0 : text.LastIndexOf('\n', start - 2) + 1;
                if (above < least || !text[above..start].TrimStart().StartsWith("//", StringComparison.Ordinal))
                    break;
                start = above;
            }

            return Math.Max(start, least);
        }
    }

    private bool NeedsWhatIsGone(SourceFile file, SyntaxNode syntax, string name)
    {
        // Members that a `using static` brings, and extension methods, are called without the name of their class.
        var imported = StaticUsings(file).Select(static it => it.Name).Where(_gone.Contains).SelectMany(_code.MembersOf).Select(GameCode.NameOf).ToHashSet(StringComparer.Ordinal);
        if (imported.Count > 0 && syntax.DescendantNodes().OfType<SimpleNameSyntax>().Any(it => imported.Contains(it.Identifier.Text) && Names.IsFree(it)))
            return true;
        if (syntax.DescendantNodes().OfType<InvocationExpressionSyntax>().Any(call => call.Expression is MemberAccessExpressionSyntax or MemberBindingExpressionSyntax && _extensions.Contains(MethodOf(call))))
            return true;
        if (name.Length == 0 || !_code.IsResource(name))
            return _code.Uses(syntax, _gone);
        // An exported PackedScene of a resource is an EntityScene now.
        var scenes = ExportedScenes(syntax).ToHashSet();
        return syntax.DescendantNodes().OfType<MemberDeclarationSyntax>().Where(static member => member is not BaseTypeDeclarationSyntax)
            .Any(member => _code.Uses(member, _gone) && !scenes.Contains(member));
    }

    private static IEnumerable<(UsingDirectiveSyntax Directive, string Name)> StaticUsings(SourceFile file) => file.Root.DescendantNodes().OfType<UsingDirectiveSyntax>()
        .Where(static it => it.StaticKeyword.IsKind(SyntaxKind.StaticKeyword)).Select(static it => (it, GameCode.SimpleName(it.NamespaceOrType) ?? ""));

    // A type is switched off, with the extension methods in it.
    private void Lose(string name)
    {
        _gone.Add(name);
        _extensions.UnionWith(_code.MembersOf(name).OfType<MethodDeclarationSyntax>()
            .Where(static method => method.ParameterList.Parameters.FirstOrDefault()?.Modifiers.Any(SyntaxKind.ThisKeyword) == true).Select(static method => method.Identifier.Text));
    }

    private static IEnumerable<PropertyDeclarationSyntax> ExportedScenes(SyntaxNode syntax) => syntax.DescendantNodes().OfType<PropertyDeclarationSyntax>()
        .Where(static property => GameCode.HasAttribute(property.AttributeLists, "Export") && GameCode.SimpleName(property.Type) == "PackedScene" && property.Initializer is null);

    /// <summary>The changes to code that stays.</summary>
    private void Mend(HashSet<SyntaxNode> off)
    {
        var gone = _code.Nodes.Where(static node => !node.Draws).SelectMany(static node => node.Parts).Select(static part => (SyntaxNode)part.Syntax).Concat(off).ToHashSet();
        foreach (var file in _code.Files)
        {
            foreach (var node in file.Root.DescendantNodes(node => !gone.Contains(node)))
            {
                if (gone.Contains(node))
                    continue;
                if (node is ClassDeclarationSyntax type && _code.IsResource(type.Identifier.Text))
                {
                    foreach (var property in ExportedScenes(type))
                        Edit(file, property.Type.SpanStart, property.Type.Span.End, "EntityScene?");
                }
                else if (node is MemberAccessExpressionSyntax { Name.Identifier.Text: "Next" or "NextSingle" or "NextDouble", Expression: var random } && random.ToString() is "Random.Shared" or "System.Random.Shared")
                {
                    Edit(file, ((MemberAccessExpressionSyntax)node).Expression.SpanStart, ((MemberAccessExpressionSyntax)node).Expression.Span.End, "GameRandom"); // MF2001
                }
            }
        }
    }

    private static bool IsRun(InvocationExpressionSyntax call) => call.Expression.ToString() is "GameHost.Run" or "MainframeEngine.GameHost.Run";

    private void Draw(NodeClass node)
    {
        var (file, syntax) = node.Parts.First(static part => part.Syntax.BaseList is not null);
        var above = syntax.BaseList!.Types.First(static it => GameCode.SimpleName(it.Type) == nameof(Node2D));
        Edit(file, above.SpanStart, above.Span.End, nameof(CanvasDrawing));
        Work.Add(new WorkItem(node.Name, file.Path, "CanvasDrawing")
        {
            Base = nameof(Node2D),
            Callbacks = ["OnDraw"],
            Notes = ["is done: scenes show it with a Drawing. Entities with the same picture share it", .. node.Notes],
        });
    }

    private void Port(NodeClass node)
    {
        var (file, first) = node.Parts[0];
        _needEcs.Add(file);
        var end = LineEnd(file);
        var indent = new string(' ', 4 * first.Ancestors().OfType<NamespaceDeclarationSyntax>().Count());
        var visible = first.Modifiers.Any(SyntaxKind.PublicKeyword) || node.Parts.Exists(static part => part.Syntax.Modifiers.Any(SyntaxKind.PublicKeyword)) ? "public" : "internal";
        var name = node.Component;
        var notes = new List<string>(node.Notes);
        var text = new Writer(indent, end);
        var left = new List<MemberDeclarationSyntax>();
        var kept = new List<MemberDeclarationSyntax>();
        foreach (var member in node.Members)
        {
            var stays = member switch
            {
                EnumDeclarationSyntax or StructDeclarationSyntax or RecordDeclarationSyntax or DelegateDeclarationSyntax => true,
                FieldDeclarationSyntax field => field.Modifiers.Any(SyntaxKind.ConstKeyword) || (field.Modifiers.Any(SyntaxKind.StaticKeyword) && field.Modifiers.Any(SyntaxKind.ReadOnlyKeyword)),
                _ => false,
            };
            if (stays && !_code.Uses(member, _gone))
                kept.Add(member);
        }

        // Nor what needs another member that goes.
        while (kept.RemoveAll(member => NeedsOther(member, member)) > 0)
        {
        }

        // A field that only the callbacks read would be a warning (CS0414) in a component.
        while (kept.RemoveAll(IsUnread) > 0)
        {
        }

        foreach (var member in node.Members)
        {
            if (!kept.Contains(member) && !node.Exports.Exists(export => export.Member == member && export.Kind != GameExportKind.Unsupported) && !node.Callbacks.Contains(member) && !node.Signals.Exists(signal => signal.Member == member))
                left.Add(member);
        }

        var fields = new List<(NodeExport Export, string? Initializer)>();
        foreach (var export in node.Exports.Where(static export => export.Kind != GameExportKind.Unsupported))
        {
            if (_code.Uses(SyntaxFactory.ParseTypeName(export.Type), _gone))
            {
                notes.Add($"{export.Name} is of type {export.Type}, which is switched off for now");
                left.Add(export.Member);
                continue;
            }

            var initializer = export.Initializer;
            if (initializer is not null && SyntaxFactory.ParseExpression(initializer) is var value
                && (_code.Uses(value, _gone) || NeedsOther(value, export.Member)))
            {
                notes.Add($"a new one has {export.Name} = {initializer}, which the component cannot say yet; scenes leave such values out");
                initializer = null;
            }

            fields.Add((export, initializer));
            if (DoesMore(export.Member))
            {
                notes.Add($"{export.Name} does more than keep a value, which a field of a component does not");
                left.Add(export.Member);
            }
        }

        if (node.SceneName != node.Name)
            text.Line($"[TypeName(\"{node.SceneName}\")]");
        text.Line("[Component]");
        var isTag = fields.Count == 0;
        var references = fields.Where(static field => field.Export.Kind == GameExportKind.Entity).ToArray();
        text.Line($"{visible} struct {name}{(fields.Exists(static field => field.Initializer is not null) ? "()" : "")}{(isTag ? " : ITag" : references.Length > 0 ? " : IEntityReferences" : "")}{(isTag && kept.Count == 0 ? ";" : "")}");
        if (!isTag || kept.Count > 0)
        {
            text.Line("{");
            var blank = false;
            foreach (var member in kept)
            {
                text.Block(1, WithDocs(Unprotected(member)), blank);
                blank = true;
            }

            foreach (var (export, initializer) in fields)
            {
                var docs = DocsOf(export.Member);
                text.Block(1, $"{docs}public {export.Type} {export.Name}{(initializer is null ? "" : $" = {initializer}")};{CommentAfter(export.Member)}", blank);
                blank = true;
            }

            if (references.Length > 0)
            {
                text.Block(1, "/// <inheritdoc/>\npublic void VisitEntities(EntityVisitor visitor)\n{\n" + string.Concat(references.Select(static it => $"    visitor.Visit(ref {it.Export.Name});\n")) + "}", blank);
            }

            text.Line("}");
        }

        foreach (var signal in node.Signals)
        {
            var types = signal.Types?.Select(EventType).ToArray();
            if (types is null || types.Contains(null))
            {
                notes.Add($"the signal {signal.Name} has values that an event cannot have as they are; write a struct for it");
                left.Add(signal.Member);
                continue;
            }

            text.Line("");
            text.Line($"/// <summary>What was the signal {signal.Name}: send it with an <see cref=\"EventWriter{{T}}\"/>, read it with an <see cref=\"EventReader{{T}}\"/>.</summary>");
            var values = types.Select((type, at) => $", {type} {(types.Length == 1 ? "Value" : $"Value{at + 1}")}");
            text.Line($"{visible} readonly record struct {name}{signal.Name}(Entity Source{string.Concat(values)});");
        }

        var callbacks = node.Callbacks.ToArray();
        Systems(node, name, visible, isTag, callbacks, text);
        foreach (var callback in callbacks.Where(static it => it.Identifier.Text is not ("OnEnterTree" or "OnReady" or "OnProcess" or "OnPhysicsProcess" or "OnInput" or "OnUnhandledInput")))
            left.Add(callback);
        foreach (var callback in callbacks)
        {
            if (node.Base?.Line.Any(above => above.Callbacks.Any(it => it.Identifier.Text == callback.Identifier.Text)) == true)
                notes.Add($"overrides {callback.Identifier.Text} of {node.Base.Name}, whose system runs on it too: give that one [Without(typeof({name}))] unless this called the base");
        }

        // What a member is written with is not lost. The rest of a class is, when its text is replaced.
        var written = kept.Concat(left).Concat(callbacks).Concat(fields.Select(static field => field.Export.Member)).ToHashSet();
        var comments = new List<string>();
        var isConditional = false;
        foreach (var (_, syntax) in node.Parts)
        {
            foreach (var trivia in syntax.DescendantTrivia().Where(trivia => syntax.Span.Contains(trivia.SpanStart)))
            {
                var member = trivia.Token.Parent?.AncestorsAndSelf().OfType<MemberDeclarationSyntax>().FirstOrDefault(written.Contains);
                if (IsCondition(trivia))
                    isConditional |= member?.Span.Contains(trivia.SpanStart) != true;
                else if (IsComment(trivia) && member is null)
                    comments.Add(CommentText(trivia).TrimEnd('\n'));
            }
        }

        comments.AddRange(node.Parts.Skip(1).SelectMany(static part => part.Syntax.GetLeadingTrivia()).Where(IsDocs).Select(static it => CommentText(it).TrimEnd('\n')));
        if (isConditional)
        {
            notes.Add("has members in #if. The component and its systems have those of a debug build, for every build; the comment below them has the class as it was, with the others");
            text.Line("");
            text.Line($"// 1.x: {node.Name} as it was, for its #if. Port it, then delete this comment.");
            foreach (var (_, syntax) in node.Parts)
            {
                text.Line("//");
                text.Comment(Dedent(syntax.ToString(), syntax));
            }
        }
        else if (left.Count > 0)
        {
            text.Line("");
            text.Line($"// 1.x: what else {node.Name} had. Port it, then delete this comment.");
            foreach (var member in left.Distinct().OrderBy(static member => member.SyntaxTree.FilePath, StringComparer.Ordinal).ThenBy(static member => member.SpanStart))
            {
                text.Line("//");
                text.Comment(WithDocs(member));
            }
        }

        if (!isConditional && comments.Count > 0)
        {
            text.Line("");
            text.Line($"// 1.x: other comments that {node.Name} had.");
            foreach (var comment in comments)
            {
                text.Line("//");
                text.Comment(comment);
            }
        }

        // A struct has no protected members (CS0666).
        static MemberDeclarationSyntax Unprotected(MemberDeclarationSyntax member)
        {
            var at = member.Modifiers.IndexOf(SyntaxKind.ProtectedKeyword);
            if (at < 0)
                return member;
            var token = member.Modifiers[at];
            return member.WithModifiers(member.Modifiers.Any(SyntaxKind.InternalKeyword) || member.Modifiers.Any(SyntaxKind.PrivateKeyword)
                ? member.Modifiers.RemoveAt(at)
                : member.Modifiers.Replace(token, SyntaxFactory.Token(token.LeadingTrivia, SyntaxKind.InternalKeyword, token.TrailingTrivia)));
        }

        bool IsUnread(MemberDeclarationSyntax member) => member is FieldDeclarationSyntax field && !field.Modifiers.Any(SyntaxKind.ConstKeyword)
            && !field.Modifiers.Any(static it => it.IsKind(SyntaxKind.PublicKeyword) || it.IsKind(SyntaxKind.InternalKeyword))
            && !kept.Where(other => other != member).Concat(node.Exports.Select(static export => export.Member)).SelectMany(static other => other.DescendantNodes()).OfType<IdentifierNameSyntax>()
                .Any(it => field.Declaration.Variables.Any(variable => variable.Identifier.Text == it.Identifier.Text));

        bool NeedsOther(SyntaxNode syntax, MemberDeclarationSyntax own) => syntax.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>()
            .Any(it => Names.IsFree(it) && node.Members.Any(member => member != own && !kept.Contains(member) && GameCode.NameOf(member).Split(", ").Contains(it.Identifier.Text)));

        Edit(file, first.SpanStart, first.Span.End, text.ToString().TrimStart(' ').TrimEnd('\r', '\n'));
        foreach (var (other, syntax) in node.Parts.Skip(1))
        {
            // A condition around the class, or the head of its file, stays.
            var above = syntax.GetLeadingTrivia();
            if (above.Any(static it => it.IsDirective || it.IsKind(SyntaxKind.DisabledTextTrivia) || (IsComment(it) && !IsDocs(it))))
            {
                foreach (var docs in above.Where(IsDocs))
                    Edit(other, docs.FullSpan.Start, docs.FullSpan.End, "");
                Edit(other, syntax.SpanStart, syntax.Span.End, "");
            }
            else
            {
                Edit(other, syntax.FullSpan.Start, syntax.FullSpan.End, "");
            }
        }

        var syntaxes = node.Parts.Select(static part => (SyntaxNode)part.Syntax).ToArray();
        var paths = Arguments(syntaxes, "GetNode", "GetNodeOrNull", "HasNode", "FindChild");
        var groups = Arguments(syntaxes, "AddToGroup", "IsInGroup", "GetNodesInGroup", "GetFirstNodeInGroup", "CallGroup", "HasGroup", "RemoveFromGroup");
        Work.Add(new WorkItem(node.Name, file.Path, name)
        {
            Base = node.Base?.Name ?? node.EngineType,
            Callbacks = [.. callbacks.Select(static it => it.Identifier.Text)],
            Signals = [.. node.Signals.Select(static it => it.Name)],
            Groups = groups,
            Paths = paths,
            Notes = notes,
            Guide = GuideFor(syntaxes, callbacks),
        });
    }

    private string? EventType(string type)
    {
        var simple = GameCode.SimpleName(SyntaxFactory.ParseTypeName(type));
        if (simple is not null && (_code.Nodes.Exists(node => node.Name == simple && !node.Draws) || typeof(Node).Assembly.GetType($"{typeof(Node).Namespace}.{simple}")?.IsAssignableTo(typeof(Node)) == true))
            return "Entity";
        return _code.Uses(SyntaxFactory.ParseTypeName(type), _gone) ? null : type;
    }

    private void Systems(NodeClass node, string name, string visible, bool isTag, MethodDeclarationSyntax[] callbacks, Writer text)
    {
        var ready = callbacks.Where(static it => it.Identifier.Text is "OnEnterTree" or "OnReady").OrderBy(static it => it.Identifier.Text, StringComparer.Ordinal).ToArray();
        var others = callbacks.Where(static it => it.Identifier.Text is "OnProcess" or "OnPhysicsProcess" or "OnInput" or "OnUnhandledInput").ToArray();
        if (ready.Length + others.Length == 0)
            return;

        if (ready.Length > 0)
        {
            text.Line("");
            text.Line($"/// <summary>On each <see cref=\"{name}\"/> that <see cref=\"{name}Systems\"/> has seen.</summary>");
            text.Line($"{visible} struct {name}Ready : ITag;");
        }

        _systems.Add(Qualified(node, $"{name}Systems"));
        text.Line("");
        text.Line($"/// <summary>What {node.Name} did.</summary>");
        text.Line($"{visible} static partial class {name}Systems");
        text.Line("{");
        var row = isTag ? "" : $"ref {name} self, ";
        var with = $"[With(typeof({name}))]\n";
        var blank = false;
        if (ready.Length > 0)
        {
            var fixedStep = others.Any(static it => it.Identifier.Text == "OnPhysicsProcess");
            var before = fixedStep ? $"[Before(typeof({name}Systems), nameof(OnPhysicsProcess))]\n" : others.Any(static it => it.Identifier.Text == "OnProcess") ? $"[Before(typeof({name}Systems), nameof(OnProcess))]\n" : "";
            text.Block(1, $$"""
                /// <summary>Runs once for each, in the first step after it is there.</summary>
                [System{{(fixedStep ? "(Schedule.FixedUpdate)" : "")}}]
                {{with}}[Without(typeof({{name}}Ready))]
                {{before}}private static void OnReady(Entity entity, Commands commands)
                {
                    commands.Add(entity, default({{name}}Ready));

                {{Commented(ready, "MF2002")}}
                }
                """, blank);
            blank = true;
        }

        foreach (var callback in others)
        {
            var (schedule, parameters, id) = callback.Identifier.Text switch
            {
                "OnPhysicsProcess" => ("(Schedule.FixedUpdate)", "Res<ScheduleTime> time", "MF2003"),
                "OnProcess" => ("", "Res<ScheduleTime> time", "MF2003"),
                _ => ("", "EventReader<ActionInput> input", ""),
            };
            var isInput = id.Length == 0;
            text.Block(1, $$"""
                [System{{schedule}}]
                {{(isInput ? "" : isTag ? with : "")}}private static void {{callback.Identifier.Text}}({{(isInput ? "" : isTag ? "Entity entity, " : row)}}{{parameters}})
                {
                {{Commented([callback], id)}}
                }
                """, blank);
            blank = true;
        }

        text.Line("}");

        static string Commented(MethodDeclarationSyntax[] methods, string id)
        {
            var comment = new Writer("    ", "\n");
            comment.Line($"// 1.x, to be ported here ({Guide}{(id.Length > 0 ? "#" + id : "")}):");
            foreach (var method in methods)
                comment.Comment(WithDocs(method));
            return comment.ToString().TrimEnd('\n');
        }
    }

    private void Setup(string root, IReadOnlyCollection<string> groups, IReadOnlyList<Autoload> autoloads, IReadOnlyCollection<string> engineSystems)
    {
        // Beside the project that has most of the node classes.
        var folder = _code.Nodes.SelectMany(static node => node.Parts).GroupBy(part => ProjectFolder(root, part.File.Path)).OrderByDescending(static it => it.Count()).ThenBy(static it => it.Key, StringComparer.Ordinal).FirstOrDefault()?.Key
            ?? Directory.EnumerateFiles(root, "*.csproj", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 2 }).Where(static file => !file.EndsWith(".Desktop.csproj", StringComparison.Ordinal))
                .Order(StringComparer.Ordinal).Select(file => Path.GetRelativePath(root, Path.GetDirectoryName(file)!).Replace('\\', '/')).FirstOrDefault() ?? ".";
        var path = folder == "." ? $"{SetupClass}.cs" : $"{folder}/{SetupClass}.cs";
        if (_code.Files.Any(file => file.Path == path))
        {
            Work.Add(new WorkItem(SetupClass, path, SetupClass) { Notes = [$"was there already and is left as it is; add {string.Join(", ", _systems.Select(static it => it + ".AddSystems"))}"], Guide = ["MF2014"] });
            return;
        }

        var ns = _code.Nodes.Where(node => ProjectFolder(root, node.Parts[0].File.Path) == folder)
            .Select(static node => GameCode.NamespaceOf(node.Parts[0].Syntax))
            .GroupBy(static it => it).OrderByDescending(static it => it.Count()).ThenBy(static it => it.Key, StringComparer.Ordinal).FirstOrDefault()?.Key ?? "";
        var text = new Writer("", "\n");
        text.Line("using MainframeEngine;");
        text.Line("using MainframeEngine.Ecs;");
        text.Line("");
        if (ns.Length > 0)
        {
            text.Line($"namespace {ns};");
            text.Line("");
        }

        text.Line("/// <summary>Where the game starts: GameHost calls <see cref=\"Setup\"/> once, when the first scene is there. <c>mfe upgrade --to 2.0</c> made it.</summary>");
        text.Line($"public static class {SetupClass}");
        text.Line("{");
        text.Line("    public static void Setup(GameSetup game)");
        text.Line("    {");
        foreach (var system in engineSystems.Order(StringComparer.Ordinal).Concat(_systems.Order(StringComparer.Ordinal)))
            text.Line($"        {(ns.Length > 0 && system.StartsWith(ns + ".", StringComparison.Ordinal) ? system[(ns.Length + 1)..] : system)}.AddSystems(game.Schedules);");
        var notes = new List<string>();
        foreach (var autoload in autoloads)
        {
            var spawn = autoload.Scene is { } scene ? $"ResourceLoader.Load<EntityScene>(\"{scene}\").Spawn(game.World);" : SpawnOf(autoload, ns, notes);
            text.Line($"        {(autoload.Enabled ? "" : "// ")}{spawn} // the autoload {autoload.Name}");
        }

        text.Line("    }");
        text.Line("}");
        foreach (var group in groups.Order(StringComparer.Ordinal))
        {
            text.Line("");
            text.Line($"/// <summary>What was the group \"{group}\".</summary>");
            text.Line("[Component]");
            text.Line($"public struct {GameSceneParts.TagOf(group)} : ITag;");
        }

        Files[path] = text.ToString();
        if (autoloads.Count > 0)
            Work.Add(new WorkItem(SetupClass, path, SetupClass) { Notes = [$"has the autoloads {string.Join(", ", autoloads.Select(static it => it.Name))} now; one that is only data is better a world resource", .. notes], Guide = ["MF2014"] });

        var setup = ns.Length > 0 ? $"{ns}.{SetupClass}" : SetupClass;
        foreach (var file in _code.Files)
        {
            foreach (var call in file.Root.DescendantNodes().OfType<InvocationExpressionSyntax>().Where(IsRun))
            {
                var arguments = call.ArgumentList.Arguments;
                if (arguments.Count == 0 || arguments.Skip(1).Any(static it => !it.ToString().StartsWith("typeof(", StringComparison.Ordinal)))
                    Work.Add(new WorkItem("GameHost.Run", file.Path, "GameHost.Run") { Notes = [$"give it {setup}.Setup after the arguments"], Guide = ["MF2014"] });
                else
                    Edit(file, arguments[0].Span.End, call.ArgumentList.CloseParenToken.SpanStart, $", {setup}.Setup, typeof({setup}).Assembly");
            }
        }
    }

    private string SpawnOf(Autoload autoload, string ns, List<string> notes)
    {
        if (_code.Nodes.Find(node => node.SceneName == autoload.Type && !node.Draws) is not { } node)
        {
            notes.Add($"the autoload {autoload.Name} is a {autoload.Type}, which is no class of the game; spawn what it was");
            return $"// {autoload.Type}";
        }

        if (node.EngineType != nameof(Node))
            notes.Add($"the autoload {autoload.Name} was a {node.EngineType}; its entity needs the components of one");
        var components = node.Line.Select(it =>
        {
            var full = Qualified(it, it.Component);
            return $"new {(ns.Length > 0 && full.StartsWith(ns + ".", StringComparison.Ordinal) ? full[(ns.Length + 1)..] : full)}()";
        });
        return $"game.World.Spawn({string.Join(", ", components)});";
    }

    private static string Qualified(NodeClass node, string name) => GameCode.NamespaceOf(node.Parts[0].Syntax) is { Length: > 0 } space ? $"{space}.{name}" : name;

    private static string ProjectFolder(string root, string file)
    {
        for (var at = Path.GetDirectoryName(file) ?? ""; ; at = Path.GetDirectoryName(at) ?? "")
        {
            if (Directory.EnumerateFiles(Path.Combine(root, at), "*.csproj").Any())
                return at.Length == 0 ? "." : at.Replace('\\', '/');
            if (at.Length == 0)
                return ".";
        }
    }

    /// <summary>The components' namespace where it is needed, and none that nothing is left of.</summary>
    private void Usings(HashSet<SyntaxNode> off)
    {
        var known = typeof(Engine).Assembly.GetExportedTypes().Select(static type => type.Namespace ?? "").ToHashSet(StringComparer.Ordinal);
        var removed = _code.Nodes.SelectMany(static node => node.Parts.Skip(1)).Select(static part => (SyntaxNode)part.Syntax).Concat(off).ToHashSet();
        var own = new Dictionary<string, bool>(StringComparer.Ordinal); // whether something is left of it
        foreach (var space in _code.Files.SelectMany(static file => file.Root.DescendantNodes().OfType<BaseNamespaceDeclarationSyntax>()))
        {
            var name = GameCode.NamespaceOf(space);
            own[name] = own.GetValueOrDefault(name) || space.Members.Any(member => member is not BaseNamespaceDeclarationSyntax && !removed.Contains(member));
        }

        foreach (var file in _code.Files)
        {
            var usings = file.Root.DescendantNodes().OfType<UsingDirectiveSyntax>().Where(static it => it.Alias is null && it.StaticKeyword.IsKind(SyntaxKind.None)).ToArray();
            foreach (var directive in usings)
            {
                var name = directive.NamespaceOrType.ToString();
                var isGone = name.StartsWith("MainframeEngine", StringComparison.Ordinal) ? !known.Contains(name) && !own.ContainsKey(name)
                    : own.TryGetValue(name, out var isLeft) && !isLeft && !own.Any(it => it.Value && it.Key.StartsWith(name + ".", StringComparison.Ordinal));
                if (!isGone)
                    continue;
                var stop = file.Text.IndexOf('\n', directive.Span.End) is >= 0 and var at ? at + 1 : file.Text.Length;
                Edit(file, directive.SpanStart, stop, "");
            }

            foreach (var (directive, name) in StaticUsings(file))
            {
                if (_gone.Contains(name))
                    Edit(file, directive.SpanStart, file.Text.IndexOf('\n', directive.Span.End) is >= 0 and var at ? at + 1 : file.Text.Length, "");
            }

            const string ecs = "MainframeEngine.Ecs";
            if (!_needEcs.Contains(file) || usings.Any(static it => it.NamespaceOrType.ToString() == ecs))
                continue;
            var before = usings.LastOrDefault(static it => it.Parent is CompilationUnitSyntax && string.CompareOrdinal(it.NamespaceOrType.ToString(), ecs) < 0) ?? usings.LastOrDefault(static it => it.Parent is CompilationUnitSyntax);
            var place = before is null ? 0 : file.Text.IndexOf('\n', before.Span.End) + 1;
            Edit(file, place, place, $"using {ecs};{LineEnd(file)}{(before is null ? LineEnd(file) : "")}");
        }
    }

    private static string[] Arguments(IEnumerable<SyntaxNode> syntaxes, params string[] methods) =>
    [
        .. syntaxes.SelectMany(static syntax => syntax.DescendantNodes().OfType<InvocationExpressionSyntax>())
            .Where(call => call.ArgumentList.Arguments.Count > 0 && methods.Contains(MethodOf(call)))
            .Select(static call => call.ArgumentList.Arguments[0].ToString()).Distinct().Order(StringComparer.Ordinal),
    ];

    private static string MethodOf(InvocationExpressionSyntax call) => call.Expression switch
    {
        MemberAccessExpressionSyntax access => access.Name.Identifier.Text,
        MemberBindingExpressionSyntax binding => binding.Name.Identifier.Text,
        SimpleNameSyntax name => name.Identifier.Text,
        _ => "",
    };

    private static string[] GuideFor(IEnumerable<SyntaxNode> syntaxes, MethodDeclarationSyntax[] callbacks)
    {
        var all = syntaxes.ToArray();
        var calls = all.SelectMany(static syntax => syntax.DescendantNodes().OfType<InvocationExpressionSyntax>()).Select(MethodOf).ToHashSet(StringComparer.Ordinal);
        var guide = new List<string>();
        if (all.OfType<ClassDeclarationSyntax>().Any(static it => it.BaseList is not null))
            guide.Add("MF2002");
        if (callbacks.Any(static it => it.Identifier.Text is "OnProcess" or "OnPhysicsProcess"))
            guide.Add("MF2003");
        if (calls.Overlaps(["GetNode", "GetNodeOrNull", "HasNode", "FindChild"]))
            guide.Add("MF2004");
        if (all.SelectMany(static syntax => syntax.DescendantNodes()).Any(static it => it is EventFieldDeclarationSyntax or AssignmentExpressionSyntax { RawKind: (int)SyntaxKind.AddAssignmentExpression, Left: MemberAccessExpressionSyntax or IdentifierNameSyntax, Right: IdentifierNameSyntax or LambdaExpressionSyntax }))
            guide.Add("MF2005");
        if (calls.Overlaps(["AddToGroup", "IsInGroup", "GetNodesInGroup", "GetFirstNodeInGroup", "CallGroup", "HasGroup"]))
            guide.Add("MF2006");
        if (calls.Contains("Instantiate"))
            guide.Add("MF2007");
        return [.. guide];
    }

    // With the ordinary comments above it.
    private static string DocsOf(MemberDeclarationSyntax member) => string.Concat(member.GetLeadingTrivia().Where(IsComment).Select(CommentText));

    private static string WithDocs(MemberDeclarationSyntax member) => DocsOf(member) + Dedent(member.ToString(), member) + CommentAfter(member);

    private static string CommentAfter(MemberDeclarationSyntax member) => string.Concat(member.GetTrailingTrivia().Where(IsComment).Select(static it => " " + it.ToString().TrimEnd()));

    private static bool IsDocs(SyntaxTrivia trivia) => trivia.HasStructure && trivia.GetStructure() is DocumentationCommentTriviaSyntax;

    private static bool IsComment(SyntaxTrivia trivia) => IsDocs(trivia) || trivia.IsKind(SyntaxKind.SingleLineCommentTrivia) || trivia.IsKind(SyntaxKind.MultiLineCommentTrivia);

    private static bool IsCondition(SyntaxTrivia trivia) => trivia.Kind() is SyntaxKind.IfDirectiveTrivia or SyntaxKind.ElifDirectiveTrivia or SyntaxKind.ElseDirectiveTrivia
        or SyntaxKind.EndIfDirectiveTrivia or SyntaxKind.DisabledTextTrivia;

    // Its lines, each with its end.
    private static string CommentText(SyntaxTrivia trivia)
    {
        var isDocs = IsDocs(trivia);
        return string.Concat(trivia.ToFullString().Split('\n').Select(static line => line.Trim()).Where(static line => line.Length > 0)
            .Select(line => (!isDocs || line.StartsWith("///", StringComparison.Ordinal) ? line : "/// " + line) + "\n"));
    }

    // An exported property with code in its accessors, or with comments or conditions inside, which a field does not have.
    private static bool DoesMore(MemberDeclarationSyntax member) =>
        member.DescendantTrivia().Any(trivia => member.Span.Contains(trivia.SpanStart) && (IsComment(trivia) || IsCondition(trivia)))
        || (member as PropertyDeclarationSyntax)?.AccessorList?.Accessors.Any(static accessor => !OnlyKeeps(accessor)) == true;

    private static bool OnlyKeeps(AccessorDeclarationSyntax accessor)
    {
        if (accessor.Body is null && accessor.ExpressionBody is null)
            return true;
        var does = accessor.ExpressionBody?.Expression ?? accessor.Body?.Statements switch
        {
            [ReturnStatementSyntax { Expression: { } returned }] => returned,
            [ExpressionStatementSyntax { Expression: var only }] => only,
            _ => null,
        };
        return does is IdentifierNameSyntax or FieldExpressionSyntax
            or AssignmentExpressionSyntax { RawKind: (int)SyntaxKind.SimpleAssignmentExpression, Left: IdentifierNameSyntax or FieldExpressionSyntax, Right: IdentifierNameSyntax { Identifier.Text: "value" } };
    }

    // As it is at the start of a line.
    private static string Dedent(string text, SyntaxNode syntax)
    {
        var column = syntax.GetLocation().GetLineSpan().StartLinePosition.Character;
        var lines = text.ReplaceLineEndings("\n").Split('\n');
        for (var i = 1; i < lines.Length; i++)
            lines[i] = lines[i][Math.Min(lines[i].Length - lines[i].TrimStart().Length, column)..];
        return string.Join('\n', lines);
    }

    private sealed class Writer(string indent, string end)
    {
        private readonly StringBuilder _text = new();

        public void Line(string line) => _text.Append(line.Length > 0 ? indent + line : "").Append(end);

        public void Block(int depth, string block, bool blankBefore)
        {
            if (blankBefore)
                Line("");
            foreach (var line in block.ReplaceLineEndings("\n").Split('\n'))
                Line(line.Length > 0 ? new string(' ', depth * 4) + line : "");
        }

        public void Comment(string block)
        {
            foreach (var line in block.ReplaceLineEndings("\n").Split('\n'))
                Line(line.Length > 0 ? "// " + line : "//");
        }

        public override string ToString() => _text.ToString();
    }
}
