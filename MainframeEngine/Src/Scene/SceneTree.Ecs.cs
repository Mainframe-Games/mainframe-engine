using MainframeEngine.Ecs;

namespace MainframeEngine;

/// <summary>
/// The world resource with the time the running <see cref="Schedule"/> advances by, set by the <see cref="SceneTree"/> before it
/// runs one: a system takes it as <c>Res&lt;ScheduleTime&gt;</c>.
/// </summary>
public struct ScheduleTime
{
    /// <summary>Seconds of game time: the fixed step in <see cref="Schedule.FixedUpdate"/>, the frame's in the others.</summary>
    public float Delta;
}

/// <content>The tree's ECS world and schedules (docs/engine/ecs.md#in-a-scene-tree).</content>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification = "Shutdown disposes the world; one that is collected instead frees its memory itself.")]
public sealed partial class SceneTree
{
    private World? _world;
    private Schedules? _schedules;
    private NodeEntities? _nodeEntities;

    /// <summary>
    /// The ECS world beside the tree. The first use creates it; from then on every <see cref="Node3D"/> in the tree has an
    /// <see cref="Node3D.Entity"/> in it whose transform is the node's (docs/engine/transforms.md#nodes). A game that never asks for
    /// it pays nothing.
    /// </summary>
    public World World => _world ?? CreateWorld();

    /// <summary>
    /// The systems of <see cref="World"/>, run by <see cref="Tick"/>: <see cref="Schedule.FixedUpdate"/> in every physics step
    /// after the nodes and before the physics servers, <see cref="Schedule.Update"/> after the nodes' process callbacks,
    /// <see cref="Schedule.PostUpdate"/> and <see cref="Schedule.Extract"/> around the transform notifications. The first two stand
    /// still while the tree is paused or in <see cref="EditMode"/>.
    /// </summary>
    public Schedules Schedules => _schedules ??= new Schedules(World);

    /// <summary>The node an entity of <see cref="World"/> stands for, or null for an entity of its own.</summary>
    public Node3D? NodeOf(Entity entity) => _nodeEntities?.NodeOf(entity);

    private World CreateWorld()
    {
        ObjectDisposedException.ThrowIf(_shutDown, this);
        _world = new World();
        _nodeEntities = new NodeEntities(_world);
        LinkSubtree(Root);
        return _world;

        void LinkSubtree(Node node)
        {
            if (node is Node3D node3D)
                _nodeEntities.Add(node3D);
            var children = node.Children;
            for (var i = 0; i < children.Count; i++)
            {
                if (_nodesById.ContainsKey(children[i].Id)) // not one that is still to enter, or has just left
                    LinkSubtree(children[i]);
            }
        }
    }

    private void RunSchedule(Schedule schedule, float delta)
    {
        if (_schedules is null || _schedules.Count(schedule) == 0)
            return;
        _nodeEntities!.Sync();
        _world!.SetResource(new ScheduleTime { Delta = delta });
        _schedules.Run(schedule);
        _nodeEntities.Sync();
    }

    /// <summary>The systems that finish the frame's transforms, then the transforms themselves.</summary>
    private void PostUpdateWorld(float delta)
    {
        if (_world is null)
            return;
        RunSchedule(Schedule.PostUpdate, delta);
        if (_schedules is not null && _schedules.Count(Schedule.PostUpdate) > 0)
            return; // ends by working them out
        _nodeEntities!.Sync();
        _world.PropagateTransforms();
    }

    private void DisposeWorld()
    {
        _world?.Dispose();
        _world = null;
        _schedules = null;
        _nodeEntities = null;
    }
}
