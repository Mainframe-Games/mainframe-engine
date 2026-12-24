namespace MainframeEngine.Ecs;

/// <summary>The <see cref="SprayCards"/> of a world, each drawn as an attached entity with a mesh of its own.</summary>
internal sealed class Sprays
{
    private readonly World _world;
    private readonly Query _query;
    private readonly EntitySlots<Shown> _slots = new();
    private readonly Action<Shown> _release;

    public Sprays(World world)
    {
        _world = world;
        _query = world.Query<SprayCards, LocalTransform>();
        _release = Drop;
    }

    /// <summary>What draws one, for tests.</summary>
    public Entity Of(Entity entity) => _slots[_world.Read<SprayCards>(entity).Slot].Part;

    /// <inheritdoc cref="Rivers.Sync"/>
    public bool Sync()
    {
        if (_slots.InUse == 0 && _query.IsEmpty)
            return false;
        _slots.Begin();
        foreach (var chunk in _query)
        {
            var rows = chunk.ReadColumn<SprayCards>();
            for (var i = 0; i < rows.Length; i++)
            {
                var entity = chunk.Entities[i];
                var slot = rows[i].Slot;
                if (!_slots.Meet(slot, entity))
                {
                    slot = _slots.Give(entity, static () => new Shown());
                    chunk.Column<SprayCards>()[i].Slot = slot;
                }

                var it = _slots[slot];
                (it.Owner, it.Given) = (entity, rows[i]);
            }
        }

        _slots.TakeBack(_release);
        var spawned = false;
        for (var i = 1; i <= _slots.Last; i++)
        {
            if (_slots.Find(i) is not { } it)
                continue;
            var material = it.Given.Material.Value ?? SprayMesh.DefaultMaterial;
            var made = (it.Given.Shape, material, material.Rise, material.Growth, it.Given.Visible);
            if (!it.Part.IsNull && made == it.Made)
                continue;
            it.Made = made;
            it.Cards.Build(it.Given.Shape, material);
            var look = new MeshInstance(ResourceHandle.Of<Mesh>(it.Cards.Mesh), ResourceHandle.Of<Material>(material)) { Visible = it.Given.Visible };
            if (it.Part.IsNull)
                it.Part = Generated.Spawn(_world, it.Owner, LocalTransform.Identity, look);
            else
                _world.Get<MeshInstance>(it.Part) = look;
            spawned = true;
        }

        return spawned;
    }

    public void Clear() => _slots.Clear(_release);

    private void Drop(Shown it)
    {
        Generated.Despawn(_world, ref it.Part);
        ResourceHandle.Release<Mesh>(it.Cards.Mesh);
    }

    private sealed class Shown
    {
        public readonly SprayMesh Cards = new();
        public Entity Owner;
        public Entity Part;
        public SprayCards Given;
        public (SprayShape, SprayMaterial3D?, float, float, bool) Made;
    }
}
