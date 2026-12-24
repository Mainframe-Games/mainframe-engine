using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using MainframeEngine.Ecs;
using MainframeEngine.Serialization;

namespace MainframeEngine.RenderTests.Host.Scenes;

using MainframeEngine.Upgrade;

/// <summary>A scene that a render test has described with the node types of 1.x, shown as the entities that <c>mfe scene upgrade</c> makes of it (ADR 0403).</summary>
/// <remarks>What a test moves afterwards, by its <see cref="Node3D.Transform"/>, moves its entity. Everything else that changes is set on the components of <see cref="this"/>.</remarks>
internal sealed class ShownScene
{
    private readonly World _world;
    private readonly Dictionary<Node, Entity> _entities = [];
    private readonly List<(Node3D Node, Entity Entity, Transform3D At)> _places = [];
    private readonly List<(Node Node, NodeTypeInfo Type, object?[] Values, int Children)> _shown = [];
    private readonly Entity[] _all;

    public ShownScene(World world, Node root)
    {
        _world = world;
        var scene = NodeSceneConverter.Convert(root, out var problems, out var numbers) ?? throw new InvalidOperationException(string.Join('\n', problems));
        _all = scene.Spawn(world).Numbered;
        Remember(root);
        foreach (var (node, number) in numbers)
        {
            _entities.Add(node, _all[number]);
            if (node is Node3D place && world.Has<LocalTransform>(_all[number]) && world.Has<Parent>(_all[number]) == node.Parent is Node3D)
                _places.Add((place, _all[number], place.Transform));
        }
    }

    /// <summary>The entity that a node became.</summary>
    public Entity this[Node node] => _entities[node];

    /// <summary>A component of the entity that a node became, to change.</summary>
    public ref T Get<T>(Node node)
        where T : unmanaged => ref _world.Get<T>(_entities[node]);

    /// <summary>Where the entity is, which the physics or a system may have moved.</summary>
    public Transform3D PlaceOf(Node node) => _world.Read<GlobalTransform>(_entities[node]).ToTransform3D();

    /// <summary>The ground of a terrain, also in the frame that it is shown in.</summary>
    public TerrainGround Ground(Terrain3D node)
    {
        if (_world.Terrains.Of(_entities[node]) is { } ground)
            return ground;
        _world.PropagateTransforms();
        _world.Terrains.Sync(_world.Rivers.Tree!.Root.World3D);
        return _world.Terrains.Of(_entities[node])!;
    }

    /// <summary>The water of a river, from the frame after it was shown in.</summary>
    public RiverWater Water(River3D node) => _world.Rivers.Of(_entities[node])!;

    /// <summary>Moves the entities as the test has moved their nodes since the last time.</summary>
    public void Follow()
    {
        foreach (ref var place in CollectionsMarshal.AsSpan(_places))
        {
            var at = place.Node.Transform;
            if (at == place.At || !_world.IsAlive(place.Entity))
                continue;
            place.At = at;
            at.Decompose(out var position, out var rotation, out var scale);
            _world.Set(place.Entity, new LocalTransform(position, rotation, scale));
        }
    }

    /// <summary>What a test has changed on the nodes that no entity follows: it has to be set on a component.</summary>
    public IEnumerable<string> LeftBehind()
    {
        foreach (var (node, type, values, children) in _shown)
        {
            if (node.Children.Count != children)
                yield return $"{node.Name}: its children changed after it was shown";
            for (var i = 0; i < values.Length; i++)
            {
                var property = type.Properties[i];
                if (!(node is Node3D && property.Name is "Position" or "RotationDegrees" or "Scale") && !Equals(values[i], property.GetValue(node)))
                    yield return $"{node.Name}.{property.Name} changed after it was shown";
            }
        }
    }

    private void Remember(Node node)
    {
        var type = NodeTypes.Of(node);
        _shown.Add((node, type, [.. type.Properties.Select(property => property.GetValue(node))], node.Children.Count));
        foreach (var child in node.Children)
            Remember(child);
    }

    /// <summary>Takes it out of the world.</summary>
    public void Remove()
    {
        foreach (var entity in _all)
        {
            if (_world.IsAlive(entity))
                _world.Despawn(entity);
        }
    }
}

/// <summary>What the scenes ask of nodes that the data has no member for.</summary>
internal static class SceneNodes
{
    private static readonly ConditionalWeakTable<Camera3D, PerspectiveCamera> s_drawn = [];

    extension(Node node)
    {
        /// <summary>The node at a path from here, which has to be there.</summary>
        public T GetNode<T>(NodePath path)
            where T : Node => node.GetNodeOrNull<T>(path) ?? throw new InvalidOperationException($"'{node.Name}' has no {typeof(T).Name} at '{path}'.");
    }

    extension(Node3D node)
    {
        /// <summary>Where it is in the scene.</summary>
        public Vector3 GlobalPosition => node.GlobalTransform.Origin;

        /// <summary>Where its <c>-Z</c> points in the scene.</summary>
        public Vector3 GlobalForward => Vector3.Normalize(-node.GlobalTransform.Basis.Z);

        /// <summary>Turns it, with nothing turned above it, to look at a point.</summary>
        public void LookAt(Vector3 target, Vector3? up = null) =>
            node.Rotation = Transform3D.BasisLookingAlong(target - node.GlobalPosition, up ?? Vector3.UnitY).GetRotation();

        /// <summary>Moves it, and turns it to look at a point.</summary>
        public void LookAtFromPosition(Vector3 position, Vector3 target, Vector3? up = null)
        {
            node.Position = position;
            node.LookAt(target, up);
        }
    }

    extension(Camera3D camera)
    {
        /// <summary>Where a point is in a picture of <paramref name="size"/> pixels.</summary>
        public Vector2 UnprojectPosition(Vector3 point, Vector2 size)
        {
            var drawn = camera.SyncRenderCamera(size.X / size.Y);
            var clip = Vector4.Transform(new Vector4(point, 1f), drawn.ViewMatrix * drawn.ProjectionMatrix);
            return new Vector2(clip.X / clip.W + 1f, 1f - clip.Y / clip.W) * 0.5f * size;
        }

        /// <summary>The camera as it is drawn with, where the node is now.</summary>
        public PerspectiveCamera SyncRenderCamera(float aspectRatio)
        {
            var drawn = s_drawn.GetValue(camera, static _ => new PerspectiveCamera());
            (drawn.FieldOfView, drawn.Near, drawn.Far) = (camera.Fov, camera.Near, camera.Far);
            MainframeEngine.Camera3D.Place(drawn, camera.GlobalTransform, aspectRatio);
            return drawn;
        }
    }
}
