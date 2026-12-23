using MainframeEngine.Ecs;

namespace MainframeEngine;

/// <summary>Says which node an entity of <see cref="SceneTree.World"/> stands for.</summary>
/// <param name="slot">Its place in <see cref="NodeEntities{TLocal,TGlobal}"/>.</param>
internal readonly struct NodeLink(int slot)
{
    public readonly int Slot = slot;
}

/// <summary>A node with a transform that an entity shares: <see cref="Node3D"/> and <see cref="Node2D"/>.</summary>
/// <typeparam name="TLocal">The component with the same transform.</typeparam>
internal interface ILinkedNode<TLocal>
    where TLocal : unmanaged
{
    /// <summary>The entity; null outside a tree, and while the tree has no world.</summary>
    Entity LinkedEntity { get; }

    /// <summary>The entity of the node this one's transform is relative to; null for none.</summary>
    Entity ParentEntity { get; }

    /// <summary>The node's transform as the ECS has it.</summary>
    TLocal Local { get; }

    void Link(Entity entity, int slot);

    /// <summary>Forgets the entity; returns its slot.</summary>
    int Unlink();

    /// <summary>Whether the transform was set since the entity last got it; false from now on.</summary>
    bool TakeMoved();

    /// <summary>A system may have written the entity's transform: takes it, unless the node's was set since.</summary>
    void TakeFromEntity(in TLocal local);
}

/// <summary>
/// Keeps the nodes of one kind in a tree and their entities the same (docs/engine/transforms.md#nodes): every node in the tree has
/// one, attached as the node is. <see cref="Sync"/> carries transforms both ways and touches only what was written.
/// </summary>
/// <typeparam name="TLocal">The local transform of the kind.</typeparam>
/// <typeparam name="TGlobal">The global one.</typeparam>
internal sealed class NodeEntities<TLocal, TGlobal>
    where TLocal : unmanaged
    where TGlobal : unmanaged
{
    private readonly World _world;
    private readonly Query _linked;
    private readonly List<ILinkedNode<TLocal>?> _nodes = [];
    private readonly Stack<int> _free = new();
    private readonly List<ILinkedNode<TLocal>> _moved = []; // nodes whose transform was set since the last sync
    private uint _synced;

    public NodeEntities(World world)
    {
        _world = world;
        _linked = world.Query<NodeLink, TLocal>();
    }

    /// <summary>The node an entity stands for, or null.</summary>
    public Node? NodeOf(Entity entity) =>
        _world.TryGet<NodeLink>(entity, out var link) && _world.Has<TLocal>(entity) ? _nodes[link.Slot] as Node : null;

    /// <summary>Gives a node its entity. Its parent has one already: nodes enter a tree from the top.</summary>
    public void Add(ILinkedNode<TLocal> node)
    {
        if (!_free.TryPop(out var slot))
        {
            slot = _nodes.Count;
            _nodes.Add(null);
        }

        _nodes[slot] = node;
        var parent = node.ParentEntity;
        node.Link(
            parent.IsNull
                ? _world.Spawn(node.Local, default(TGlobal), new NodeLink(slot))
                : _world.Spawn(node.Local, default(TGlobal), new NodeLink(slot), new Parent(parent)),
            slot);
    }

    public void Remove(ILinkedNode<TLocal> node)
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
    public void OnMoved(ILinkedNode<TLocal> node) => _moved.Add(node);

    /// <summary>
    /// Gives nodes the transforms written on their entities since the last call, then entities the transforms set on their nodes.
    /// When both were written, the node's counts.
    /// </summary>
    public void Sync()
    {
        foreach (var chunk in _linked)
        {
            // Only entities are written between two syncs, so a chunk that changed was written by a system (or got rows).
            if (!chunk.HasChanged<TLocal>(_synced))
                continue;
            var links = chunk.ReadColumn<NodeLink>();
            var locals = chunk.ReadColumn<TLocal>();
            for (var i = 0; i < links.Length; i++)
                _nodes[links[i].Slot]?.TakeFromEntity(locals[i]);
        }

        foreach (var node in _moved)
        {
            var entity = node.LinkedEntity;
            if (!node.TakeMoved() || !_world.IsAlive(entity))
                continue;
            if (_world.Has<TLocal>(entity))
                _world.Set(entity, node.Local);

            // A node keeps its parent while it is in the tree, but a 2D one can become top level.
            var parent = node.ParentEntity;
            if (parent.IsNull)
                _world.Remove<Parent>(entity);
            else if (!_world.TryGet<Parent>(entity, out var known) || known.Value != parent)
                _world.Add(entity, new Parent(parent));
        }

        _moved.Clear();
        _synced = _world.ChangeTick;
        _world.AdvanceChangeTick();
    }
}
