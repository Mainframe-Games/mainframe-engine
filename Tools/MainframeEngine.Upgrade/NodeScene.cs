using System.Text.Json;
using MainframeEngine.Serialization;
using DrawingColor = System.Drawing.Color;

namespace MainframeEngine.Upgrade;

/// <summary>Reads scenes of nodes (<c>.mfscene</c> in formats 1 and 2, docs/assets/scene-serialization.md) and models as nodes.</summary>
public static class NodeScene
{
    [ThreadStatic]
    private static HashSet<string>? s_reading;

    /// <summary>The nodes of a scene or a model.</summary>
    /// <param name="path">Its path in the project, or its UID.</param>
    /// <exception cref="InvalidDataException">It is not one, or has itself in it.</exception>
    public static Node Load(string path) => Load(path, out _);

    /// <inheritdoc cref="Load(string)" />
    /// <param name="path">Its path in the project, or its UID.</param>
    /// <param name="uid">The UID that a scene has in its file.</param>
    public static Node Load(string path, out string? uid)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        var assets = AssetDatabase.Current;
        var file = assets.ToAbsolutePath(AssetUid.IsUid(path) ? assets.GetPath(path) ?? throw new FileNotFoundException($"There is no asset {path}.") : path);
        path = assets.ToProjectPath(file);
        uid = null;
        if (!FileExtensions.Matches(path, SceneFormat.SceneExtension))
            return ModelNodes.Load(path);
        s_reading ??= new HashSet<string>(StringComparer.Ordinal);
        if (!s_reading.Add(path))
            throw new InvalidDataException($"'{path}' instances itself (directly or through a nested scene).");
        var outer = ResourceLoader.NodeSceneReader;
        try
        {
            ResourceLoader.NodeSceneReader = Entities; // for the resources in it that refer to scenes, as the objects of a terrain do
            var document = SceneDocument.Parse(ContentFiles.ReadAllBytes(file), path);
            uid = document.Uid;
            var root = new Reader(document, path).Read();
            root.SceneFilePath = path;
            return root;
        }
        finally
        {
            s_reading.Remove(path);
            ResourceLoader.NodeSceneReader = outer;
        }
    }

    // As its file will be once it is converted.
    private static EntityScene Entities(string path)
    {
        var scene = NodeSceneConverter.Convert(Load(path, out var uid), out var problems)
            ?? throw new InvalidDataException($"'{path}' does not convert: {string.Join("; ", problems)}");
        (scene.ResourcePath, scene.Uid) = (path, uid);
        return scene;
    }

    /// <summary>The nodes of a scene.</summary>
    /// <param name="json">What its file has.</param>
    public static Node Parse(ReadOnlyMemory<byte> json) => new Reader(SceneDocument.Parse(json, "<memory>"), "<memory>").Read();

    private sealed class Reader(SceneDocument document, string source)
    {
        private readonly ResourceTable _resources = new(document.Resources, source, keepKeys: document.Format >= 2);

        public Node Read()
        {
            var root = Make(document.Root);
            foreach (var connection in document.Connections)
            {
                if (root.GetNodeOrNull(connection.From) is { } from)
                    from.Connections.Add((connection.Signal, connection.Method));
                else
                    Log.Warning($"[Scene] '{source}': the connection of {connection.From}.{connection.Signal} was left out, as there is no such node.");
            }

            return root;
        }

        private Node Make(NodeEntry entry)
        {
            var node = entry.IsInstance ? Instance(entry) : Fresh(entry);
            if (entry.Name.Length > 0)
                node.Name = entry.Name;
            foreach (var group in entry.Groups)
                node.AddToGroup(group);
            foreach (var child in entry.Children)
            {
                var parent = child.ParentPath is { } path
                    ? node.GetNodeOrNull(path) ?? throw new InvalidDataException($"'{source}': parent '{path}' of '{child.Name}' not found in '{entry.Name}'.")
                    : node;
                parent.AddChild(Make(child));
            }

            return node;
        }

        private Node Instance(NodeEntry entry)
        {
            var assets = AssetDatabase.Current;
            var path = (entry.InstanceUid is { } uid ? assets.GetPath(uid) : null) ?? entry.InstancePath
                ?? throw new FileNotFoundException($"'{source}' references unknown asset {entry.InstanceUid}.");
            var node = Load(path);
            Apply(node, entry.Props, entry.Version, $"{source} ({entry.Name})");
            foreach (var (at, props, version) in entry.Overrides)
            {
                if (node.GetNodeOrNull(at) is { } target)
                    Apply(target, props, version, $"{source} ({entry.Name})/{at}");
                else
                    Log.Warning($"[Scene] {source} ({entry.Name}): override target '{at}' not found in the instanced scene; ignored.");
            }

            return node;
        }

        private Node Fresh(NodeEntry entry)
        {
            if (NodeTypes.Get(entry.Type!) is { } info)
            {
                var node = (Node)info.CreateInstance();
                Apply(node, entry.Props, entry.Version, $"{source} ({entry.Name})");
                return node;
            }

            if (GameTypes.Current is { } games && games.Find(entry.Type!) is { } game && NodeTypes.Get(game.EngineType) is { } engine)
            {
                var node = (Node)engine.CreateInstance();
                node.GameType = game;
                foreach (var type in game.Line)
                {
                    foreach (var (name, value) in type.Defaults)
                        Apply(node, JsonSerializer.SerializeToElement(new Dictionary<string, JsonElement> { [name] = value }), engine.Version, $"{source} ({entry.Name})");
                }

                if (entry.Version < game.Version)
                    games.Notes.Add($"{source}: '{entry.Name}' is a {game.Name} of version {entry.Version}, and the class is at {game.Version}. Its [SerializedMigration]s are the game's code, which this tool does not run: check the values.");
                Apply(node, entry.Props, engine.Version, $"{source} ({entry.Name})");
                return node;
            }

            return entry.Type is "Box3d" or "Quad" ? Shape(entry) : new MissingNode { OriginalType = entry.Type!, RawProperties = entry.Props };
        }

        // Two types that were meshes before there was a type for those.
        private MeshInstance3D Shape(NodeEntry entry)
        {
            var bag = new PropertyBag(entry.Props);
            var color = bag.Contains("Color") && bag.GetNumbers("Color") is [var r, var g, var b, var a, ..] ? DrawingColor.FromArgb(ToByte(a), ToByte(r), ToByte(g), ToByte(b)) : DrawingColor.White;
            bag.Remove("Color");
            var isBox = entry.Type == "Box3d";
            var node = new MeshInstance3D
            {
                Mesh = isBox ? new BoxMesh() : new QuadMesh { FlipFaces = true },
                MaterialOverride = new StandardMaterial3D { ShadingMode = ShadingMode.BlinnPhong, AlbedoColor = color, CullMode = isBox ? CullMode.Back : CullMode.Disabled },
            };
            PropertyApplier.Apply(node, NodeTypes.Of(node), bag, _resources, $"{source} ({entry.Name})");
            return node;

            static int ToByte(float value) => (int)Math.Clamp(MathF.Round(value * 255f), 0f, 255f);
        }

        private void Apply(Node node, JsonElement props, int version, string where)
        {
            if (node is MissingNode)
                return;
            if (node.GameType is not null)
                (props, version) = (GameTypes.Take(node, props, document.Resources), NodeTypes.Of(node).Version); // the version is that of the game's class
            PropertyApplier.Apply(node, NodeTypes.Of(node), props, version, _resources, where);
        }
    }
}
