using MainframeEngine.Ecs;

namespace MainframeEngine.RenderTests.Host.Scenes;

/// <summary><c>RENDER_ENTITIES=1</c> runs any render test with the camera, environment, meshes, skeletons, lights, decals, labels and probes of its scene as entities (#371, #374), for a picture to compare with the nodes'.
/// With <c>scene</c> instead of 1, the scene is converted as <c>mfe scene upgrade</c> does, written as a file and loaded again (#376); it then stands still. <c>converted</c> leaves the file out, for scenes with textures made in code.</summary>
internal sealed class EntityTwins
{
    public const string Variable = "RENDER_ENTITIES";

    public static bool Wanted { get; } = System.Environment.GetEnvironmentVariable(Variable) is "1" or "scene" or "converted";

    private readonly SceneTree _tree;
    private readonly List<(Node3D Node, Entity Entity, Node3D? Parent, Transform3D At)> _twins = [];

    public EntityTwins(SceneTree tree)
    {
        _tree = tree;
        if (System.Environment.GetEnvironmentVariable(Variable) is "scene" or "converted")
        {
            Convert(tree, asFile: System.Environment.GetEnvironmentVariable(Variable) == "scene");
            return;
        }

        var nodes = new List<Node3D>();
        Collect(tree.Root, nodes);
        var skeletons = new Dictionary<Skeleton3D, Entity>();
        foreach (var skeleton in nodes.OfType<MeshInstance3D>().Select(mesh => mesh.GetSkeleton()).OfType<Skeleton3D>().Distinct())
            skeletons.Add(skeleton, tree.World.Spawn(PlaceOf(skeleton.GlobalTransform), default(GlobalTransform), new Skeleton(ResourceHandle.Of(Rig.From(skeleton)))));
        if (skeletons.Count > 0)
            tree.Root.AddChild(new Poses(skeletons));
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
                    if (mesh.GetSkeleton() is { } skeleton)
                        world.Add(entity, new Skinned(skeletons[skeleton], mesh.Skin is { } skin ? ResourceHandle.Of(skin) : default));
                    break;
                case Sprite3D sprite:
                    entity = world.Spawn(place, MeshInstance.From(sprite), new FacesCamera(sprite.Billboard));
                    break;
                case Grid3D grid:
                    entity = world.Spawn(place, ReferenceGrid.From(grid));
                    break;
                case MultiMeshInstance3D multi:
                    entity = world.Spawn(place, MultiMeshInstance.From(multi));
                    if (multi.VisibilityRangeBegin > 0f || multi.VisibilityRangeEnd > 0f)
                        world.Add(entity, VisibilityRange.From(multi));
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
                case Label3D label:
                    var color = label.Modulate;
                    entity = world.Spawn(place, new TextLabel(label.Text, ResourceHandle.Of(LabelStyle.From(label))) { Color = new Color(color.R / 255f, color.G / 255f, color.B / 255f, color.A / 255f) });
                    break;
                case SpineNode spine:
                    entity = world.Spawn(place, new SpineFigure(ResourceHandle.Of(SpineModel.From(spine)), spine.Animation) { Flipped = spine.Skeleton.ScaleX < 0f });
                    break;
                case ReflectionProbe3D probe:
                    entity = world.Spawn(place, ReflectionProbe.From(probe));
                    break;
                case Terrain3D { Data: not null } terrain:
                    entity = world.Spawn(place, Terrain.From(terrain) with { Material = ResourceHandle.Of(terrain.RenderMaterial) }); // a scene may have changed the default one
                    break;
                case River3D { Curve: not null } river:
                    entity = world.Spawn(place, River.From(river));
                    break;
                case Ocean3D ocean:
                    entity = world.Spawn(place, Ocean.From(ocean));
                    break;
                case SprayCards3D spray:
                    entity = world.Spawn(place, SprayCards.From(spray));
                    break;
                case Tree3D grown:
                    entity = world.Spawn(place, TreeInstance.From(grown));
                    break;
                case TreeScatter scatter:
                    entity = world.Spawn(place, Forest.From(scatter));
                    break;
                case LightProbeVolume volume:
                    entity = world.Spawn(place, LightProbes.From(volume), LightProbeBake.From(volume));
                    break;
            }

            _twins.Add((node, entity, node.Parent as Node3D, node.GlobalTransform));
            node.Parent!.RemoveChild(node); // the scene may still hold it
        }

        foreach (var cycle in Cycles(tree.Root).ToArray())
        {
            tree.World.Spawn(DayCycle.From(cycle) with { Sun = TwinOf(cycle.Sun), Moon = TwinOf(cycle.Moon) });
            cycle.Parent!.RemoveChild(cycle);
        }

        if (tree.Root.World3D.Environment is { } environment)
        {
            tree.World.SetResource(environment.Settings);
            environment.Parent!.RemoveChild(environment);
        }

        if (nodes.Count == 0)
            throw new InvalidOperationException($"{Variable}: the scene has nothing to replace.");
    }

    private static void Convert(SceneTree tree, bool asFile)
    {
        foreach (var child in tree.Root.Children.ToArray())
        {
            if (child is not (Node3D or Node2D or WorldEnvironment))
                continue; // the test game's own
            var scene = NodeSceneConverter.Convert(child, out var problems) ?? throw new InvalidOperationException(string.Join('\n', problems));
            (asFile ? EntityScene.Parse(scene.ToJson(), child.Name) : scene).Spawn(tree.World);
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

    private Entity TwinOf(Node3D node) => _twins.Find(twin => twin.Node == node).Entity;

    private static IEnumerable<DayNightCycle> Cycles(Node node) => node is DayNightCycle cycle ? [cycle] : node.Children.SelectMany(Cycles);

    private static LocalTransform PlaceOf(in Transform3D transform)
    {
        transform.Decompose(out var position, out var rotation, out var scale);
        return new LocalTransform(position, rotation, scale);
    }

    private static void Collect(Node node, List<Node3D> into)
    {
        if (node is not (Terrain3D or River3D or Ocean3D or Tree3D or TreeScatter)) // what shows them is not the scene's
        {
            foreach (var child in node.Children)
                Collect(child, into);
        }

        if (node is Camera3D { IsActive: true, Children.Count: 0 } or Light3D or Decal or Label3D { IsBatchedText: true } or ReflectionProbe3D or LightProbeVolume or SpineNode or Terrain3D or River3D or Ocean3D or SprayCards3D or Tree3D or TreeScatter or MeshInstance3D { Mesh: not null, Children.Count: 0 } or Sprite3D { Texture: not null, Children.Count: 0 } or MultiMeshInstance3D { Multimesh: not null, Children.Count: 0 } && node is Node3D { } visual && visual.IsVisibleInTree())
            into.Add(visual);
    }

    // The skeletons stay in the tree, where their players move them; the entities take their poses over every frame.
    private sealed class Poses(Dictionary<Skeleton3D, Entity> skeletons) : Node
    {
        protected override void OnProcess(in GameTime gameTime)
        {
            foreach (var (node, entity) in skeletons)
            {
                var pose = Tree!.World.Resource<Skeletons>().PoseOf(entity)!;
                for (var bone = 0; bone < pose.BoneCount; bone++)
                {
                    pose.SetPosition(bone, node.GetBonePosePosition(bone));
                    pose.SetRotation(bone, node.GetBonePoseRotation(bone));
                    pose.SetScale(bone, node.GetBonePoseScale(bone));
                }
            }
        }
    }
}
