using MainframeEngine.Ecs;

namespace MainframeEngine.RenderTests.Host.Scenes;

/// <summary><c>RENDER_ENTITIES=1</c> runs any render test with the camera, environment, meshes, lights, decals and probes of its scene as entities (#371, #374), for a picture to compare with the nodes'.
/// With <c>scene</c> instead of 1, the scene is converted as <c>mfe scene upgrade</c> does, written as a file and loaded again (#376); it then stands still.</summary>
internal sealed class EntityTwins
{
    public const string Variable = "RENDER_ENTITIES";

    public static bool Wanted { get; } = System.Environment.GetEnvironmentVariable(Variable) is "1" or "scene";

    private readonly SceneTree _tree;
    private readonly List<(Node3D Node, Entity Entity, Node3D? Parent, Transform3D At)> _twins = [];

    public EntityTwins(SceneTree tree)
    {
        _tree = tree;
        if (System.Environment.GetEnvironmentVariable(Variable) == "scene")
        {
            Convert(tree);
            return;
        }

        var nodes = new List<Node3D>();
        Collect(tree.Root, nodes);
        foreach (var node in nodes)
        {
            var world = tree.World;
            var place = PlaceOf(node.GlobalTransform);
            Entity entity = default;
            switch (node)
            {
                case Camera3D camera:
                    entity = world.Spawn(place, CameraView.From(camera));
                    break;
                case MeshInstance3D mesh:
                    entity = world.Spawn(place, default(GlobalTransform), MeshInstance.From(mesh));
                    if (mesh.VisibilityRangeBegin > 0f || mesh.VisibilityRangeEnd > 0f)
                        world.Add(entity, VisibilityRange.From(mesh));
                    break;
                case DirectionalLight3D sun:
                    entity = world.Spawn(place, DirectionalLightSource.From(sun));
                    break;
                case OmniLight3D omni:
                    entity = world.Spawn(place, OmniLightSource.From(omni));
                    break;
                case SpotLight3D spot:
                    entity = world.Spawn(place, SpotLightSource.From(spot));
                    break;
                case Decal decal:
                    var tint = decal.Modulate;
                    entity = world.Spawn(place, new DecalProjector(ResourceHandle.Of(DecalSettings.From(decal)))
                    {
                        Size = decal.Size,
                        Modulate = new Color(tint.R / 255f, tint.G / 255f, tint.B / 255f, tint.A / 255f),
                    });
                    break;
                case ReflectionProbe3D probe:
                    entity = world.Spawn(place, ReflectionProbe.From(probe));
                    break;
                case LightProbeVolume { Data: { } data } volume:
                    entity = world.Spawn(new LightProbes(ResourceHandle.Of(data)) { Energy = volume.Energy, SkyOcclusion = volume.SkyOcclusion });
                    break;
            }

            _twins.Add((node, entity, node.Parent as Node3D, node.GlobalTransform));
            node.Parent!.RemoveChild(node); // the scene may still hold it
        }

        if (tree.Root.World3D.Environment is { } environment)
        {
            tree.World.SetResource(environment.Settings);
            environment.Parent!.RemoveChild(environment);
        }

        if (nodes.Count == 0)
            throw new InvalidOperationException($"{Variable}: the scene has nothing to replace.");
    }

    private static void Convert(SceneTree tree)
    {
        foreach (var child in tree.Root.Children.ToArray())
        {
            if (child is not (Node3D or WorldEnvironment))
                continue; // the test game's own
            var scene = NodeSceneConverter.Convert(child, out var problems) ?? throw new InvalidOperationException(string.Join('\n', problems));
            EntityScene.Parse(scene.ToJson(), child.Name).Spawn(tree.World);
            child.Parent!.RemoveChild(child); // the scene may still hold it
        }
    }

    /// <summary>Moves the entities as the scene has moved the nodes.</summary>
    public void Follow()
    {
        foreach (ref var twin in System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_twins))
        {
            var at = twin.Parent is { } parent ? parent.GlobalTransform * twin.Node.Transform : twin.Node.Transform;
            if (at == twin.At)
                continue;
            twin.At = at;
            _tree.World.Set(twin.Entity, PlaceOf(at));
        }
    }

    private static LocalTransform PlaceOf(in Transform3D transform)
    {
        transform.Decompose(out var position, out var rotation, out var scale);
        return new LocalTransform(position, rotation, scale);
    }

    private static void Collect(Node node, List<Node3D> into)
    {
        foreach (var child in node.Children)
            Collect(child, into);
        if (node is Camera3D { IsActive: true, Children.Count: 0 } or Light3D or Decal or ReflectionProbe3D or LightProbeVolume or MeshInstance3D { Mesh: { IsSkinned: false }, Children.Count: 0 } && node is Node3D { } visual && visual.IsVisibleInTree())
            into.Add(visual);
    }
}
