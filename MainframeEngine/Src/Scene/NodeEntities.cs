using MainframeEngine.Ecs;

namespace MainframeEngine;

/// <summary>Says which node an entity of <see cref="SceneTree.World"/> stands for.</summary>
/// <param name="slot">Its place in <see cref="NodeEntities"/>.</param>
internal readonly struct NodeLink(int slot)
{
    public readonly int Slot = slot;
}

/// <summary>
/// Keeps the <see cref="Node3D"/>s of a tree and their entities the same (docs/engine/transforms.md#nodes): every node in the tree
/// has one, attached as the node is. <see cref="Sync"/> carries transforms both ways and touches only what was written.
/// </summary>
internal sealed class NodeEntities
{
    private readonly World _world;
    private readonly Query _linked;
    private readonly List<Node3D?> _nodes = [];
    private readonly Stack<int> _free = new();
    private readonly List<Node3D> _moved = []; // nodes whose transform was set since the last sync
    private uint _synced;

    public NodeEntities(World world)
    {
        _world = world;
        _linked = world.Query<NodeLink, LocalTransform>();
    }

    /// <summary>The node an entity stands for, or null.</summary>
    public Node3D? NodeOf(Entity entity) => _world.TryGet<NodeLink>(entity, out var link) ? _nodes[link.Slot] : null;

    /// <summary>Gives a node its entity. Its parent has one already: nodes enter a tree from the top.</summary>
    public void Add(Node3D node)
    {
        if (!_free.TryPop(out var slot))
        {
            slot = _nodes.Count;
            _nodes.Add(null);
        }

        _nodes[slot] = node;
        var entity = node.ParentNode3D is { } parent
            ? _world.Spawn(node.LocalTransform, default(GlobalTransform), new NodeLink(slot), new Parent(parent.LinkedEntity))
            : _world.Spawn(node.LocalTransform, default(GlobalTransform), new NodeLink(slot));
        node.Link(this, entity, slot);
    }

    public void Remove(Node3D node)
    {
        var entity = node.LinkedEntity;
        if (entity.IsNull)
            return;
        var slot = node.Unlink();
        _nodes[slot] = null;
        _free.Push(slot);
        if (_world.IsAlive(entity)) // game code may have despawned it
            _world.Despawn(entity);
    }

    /// <summary>The node's transform was set: its entity gets it at the next <see cref="Sync"/>. Called once until then.</summary>
    public void OnMoved(Node3D node) => _moved.Add(node);

    /// <summary>
    /// Gives nodes the <see cref="LocalTransform"/>s written on their entities since the last call, then entities the transforms set
    /// on their nodes. When both were written, the node's counts.
    /// </summary>
    public void Sync()
    {
        foreach (var chunk in _linked)
        {
            // Only entities are written between two syncs, so a chunk that changed was written by a system (or got rows).
            if (!chunk.HasChanged<LocalTransform>(_synced))
                continue;
            var links = chunk.ReadColumn<NodeLink>();
            var locals = chunk.ReadColumn<LocalTransform>();
            for (var i = 0; i < links.Length; i++)
                _nodes[links[i].Slot]?.TakeFromEntity(locals[i]);
        }

        foreach (var node in _moved)
        {
            if (node.TakeMoved() && _world.IsAlive(node.LinkedEntity) && _world.Has<LocalTransform>(node.LinkedEntity))
                _world.Set(node.LinkedEntity, node.LocalTransform);
        }

        _moved.Clear();
        _synced = _world.ChangeTick;
        _world.AdvanceChangeTick();
    }
}
