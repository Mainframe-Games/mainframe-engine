using MainframeEngine.Ecs;

namespace MainframeEngine.RenderTests.Host.Scenes;

/// <summary><c>RENDER_ENTITIES=1</c> runs any render test with the lights, decals and probes of its scene as entities (#371), for a picture to compare with the nodes'.</summary>
internal sealed class EntityTwins
{
    public const string Variable = "RENDER_ENTITIES";

    public static bool Wanted { get; } = System.Environment.GetEnvironmentVariable(Variable) == "1";

    private readonly SceneTree _tree;
    private readonly List<(Node3D Node, Entity Entity, System.Numerics.Vector3 At)> _twins = [];

    public EntityTwins(SceneTree tree)
    {
        _tree = tree;
        var nodes = new List<Node3D>();
        Collect(tree.Root, nodes);
        foreach (var node in nodes)
        {
            var world = tree.World;
            var place = new LocalTransform(node.GlobalPosition, System.Numerics.Quaternion.CreateFromRotationMatrix(node.ModelMatrix));
            Entity entity = default;
            switch (node)
            {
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

            _twins.Add((node, entity, node.Position));
            node.Parent!.RemoveChild(node); // the scene may still hold it
        }

        if (nodes.Count == 0)
            throw new InvalidOperationException($"{Variable}: the scene has nothing to replace.");
    }

    /// <summary>Moves the entities by as much as the scene has moved the nodes.</summary>
    public void Follow()
    {
        foreach (ref var twin in System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_twins))
        {
            if (twin.Node.Position == twin.At)
                continue;
            _tree.World.Get<LocalTransform>(twin.Entity).Translation += twin.Node.Position - twin.At;
            twin.At = twin.Node.Position;
        }
    }

    private static void Collect(Node node, List<Node3D> into)
    {
        foreach (var child in node.Children)
            Collect(child, into);
        if (node is Light3D or Decal or ReflectionProbe3D or LightProbeVolume && node is Node3D { } visual && visual.IsVisibleInTree())
            into.Add(visual);
    }
}
