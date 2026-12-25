using System.Numerics;
using System.Runtime.InteropServices;
using MainframeEngine.Ecs;

namespace MainframeEngine;

/// <summary>
/// The <see cref="MultiMeshInstance"/>s of a tree's entities. There are few, each with a buffer of its own, so they have no rows in the <see cref="RenderWorld"/>: they are
/// all looked at once a frame, and by each view.
/// </summary>
internal sealed class EntityMultiMeshes(World world)
{
    private readonly Query _query = world.Query<MultiMeshInstance, LocalTransform>();
    private readonly EntitySlots<Item> _slots = new();
    private Action<Item>? _release;
    private IEntityLooks? _renderer;

    /// <summary>One of them.</summary>
    public sealed class Item
    {
        public MultiMeshInstance Given;
        public VisibilityRange Range;
        public Matrix4x4 Model;
        public uint ObjectId;
        public EntityLook? Look;
    }

    /// <summary>Those that are to be drawn in this frame.</summary>
    public List<Item> Shown { get; } = [];

    /// <summary>Whether there is one, or was one.</summary>
    public bool Any => _slots.InUse > 0 || !_query.IsEmpty;

    /// <summary>Reads them, before the first view of a frame.</summary>
    public void Extract(IEntityLooks renderer, WorldCell origin)
    {
        _renderer = renderer;
        Shown.Clear();
        if (!Any)
            return;
        _slots.Begin();
        foreach (var chunk in _query)
        {
            var instances = chunk.ReadColumn<MultiMeshInstance>();
            var ranges = chunk.Has<VisibilityRange>() ? chunk.ReadColumn<VisibilityRange>() : default;
            for (var i = 0; i < instances.Length; i++)
            {
                var slot = instances[i].Slot;
                if (!_slots.Meet(slot, chunk.Entities[i]))
                {
                    slot = _slots.Give(chunk.Entities[i], static () => new Item());
                    chunk.Column<MultiMeshInstance>()[i].Slot = slot;
                }

                var item = _slots[slot];
                item.Given = instances[i];
                item.Range = ranges.IsEmpty ? default : ranges[i];
                item.ObjectId = EntityMeshes.ObjectIdBit | (uint)chunk.Entities[i].Index;
                if (item.Look is null || item.Look.Material != item.Given.Material || item.Look.Overlay != item.Given.Overlay)
                {
                    if (item.Look is not null)
                        renderer.Release(item.Look);
                    item.Look = new EntityLook(default, item.Given.Material, item.Given.Overlay);
                }

                item.Look.Multi = item.Given.Instances.Value;
                if (!item.Given.Visible || item.Look.Multi is null)
                    continue;
                renderer.Update(item.Look);
                if (!item.Look.Ready)
                    continue;
                item.Model = EntityPlace.Transform3D(chunk, i, origin).ToMatrix4x4();
                Shown.Add(item);
            }
        }

        _slots.TakeBack(_release ??= Release);
    }

    /// <summary>Lets go of everything.</summary>
    public void Clear(IEntityLooks? renderer)
    {
        _renderer = renderer;
        Shown.Clear();
        _slots.Clear(_release ??= Release);
    }

    private void Release(Item item)
    {
        if (item.Look is { } look)
            _renderer?.Release(look);
        item.Look = null;
    }
}
