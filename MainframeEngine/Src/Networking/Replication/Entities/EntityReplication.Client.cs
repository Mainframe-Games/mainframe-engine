using MainframeEngine.Ecs;

namespace MainframeEngine.Networking;

internal sealed partial class EntityReplication
{
    private SceneEntities? _level; // client: the one whose entities have been looked for
    private uint _clientLevelHash;
    private int _levelSlots;

    private void StopClient() => (_level, _clientLevelHash, _levelSlots) = (null, 0, 0);

    /// <summary>Reads the spawns of a message, which has the values of <paramref name="tick"/>.</summary>
    /// <returns>How many there were.</returns>
    public int ReadSpawns(NetBufferReader reader, uint tick)
    {
        var count = 0;
        var context = new ReplicationReadContext(tick, tick, ApplyDirectly: true);
        for (var kind = (Kind)reader.ReadByte(); kind != Kind.None; kind = (Kind)reader.ReadByte())
        {
            ReadSpawn(reader, kind, in context);
            count++;
        }

        return count;
    }

    private void ReadSpawn(NetBufferReader reader, Kind kind, in ReplicationReadContext context)
    {
        if (kind is not (Kind.Scene or Kind.Level or Kind.Bare))
            throw new InvalidDataException($"Unknown kind of spawn {(byte)kind}.");
        var world = tree.World;
        var number = kind is Kind.Bare ? 0 : reader.ReadVarUInt32();
        if (kind == Kind.Level)
        {
            FindLevel(world);
            var slot = ReadHeader(reader, out var length, new Origin { Kind = kind, Scene = (int)Math.Min(number, int.MaxValue), Level = reader.ReadUInt32() });
            ReadEntryOrFree(reader, slot, length, in context);
            _levelSlots++;
            if (_origins[slot].Level == _clientLevelHash)
                Attach(world, slot);
            return;
        }

        var parent = ReadParent(reader, world);
        if (kind == Kind.Bare)
        {
            var entity = world.Spawn();
            try
            {
                Receive(reader, world, entity, new Origin { Kind = kind }, in context);
            }
            catch
            {
                world.Despawn(entity);
                throw;
            }

            Announce(world, entity, parent);
            return;
        }

        if (number >= (uint)_scenes.Count)
            throw new InvalidDataException($"Spawn of the unknown scene {number}.");
        var scene = _scenes[(int)number];
        var entities = new Entity[scene.Scene.Prefab.Count];
        world.Spawn(scene.Scene.Prefab, entities);
        var root = entities[scene.Networked[0]];
        var parts = new int[scene.Networked.Length - 1];
        try
        {
            Receive(reader, world, root, new Origin { Kind = kind, Scene = (int)number, Parts = parts }, in context);
            for (var i = 0; i < parts.Length; i++)
            {
                var part = entities[scene.Networked[i + 1]];
                if (reader.ReadBoolean())
                    parts[i] = Receive(reader, world, part, new Origin { Kind = Kind.Part, Root = SlotOf(world.Read<Networked>(root).Id) }, in context);
                else
                    world.Hierarchy.Despawn(part); // on the server it is gone already
            }
        }
        catch
        {
            foreach (var part in parts)
            {
                if (part != 0)
                    Free(part);
            }

            if (world.Read<Networked>(root).Slot is > 0 and var slot)
                Free(slot);
            world.Hierarchy.Despawn(root);
            throw;
        }

        Announce(world, root, parent);
    }

    private static void Announce(World world, Entity root, Entity parent)
    {
        if (!parent.IsNull)
            world.Add(root, new Parent(parent));
        world.SendEvent(new NetworkSpawned(root));
    }

    private Entity ReadParent(NetBufferReader reader, World world)
    {
        switch (reader.ReadByte())
        {
            case 0:
                return default;
            case 1:
                var id = ReadId(reader);
                var entity = Find(id);
                if (!world.IsAlive(entity))
                    Log.Warning($"[Net] the parent {id:X8} of a new entity is not here");
                return world.IsAlive(entity) ? entity : default;
            case 2:
                var level = reader.ReadUInt32();
                var number = reader.ReadVarUInt32();
                FindLevel(world);
                if (level == _clientLevelHash && number < (uint)_level!.Numbered.Length && world.IsAlive(_level.Numbered[number]))
                    return _level.Numbered[number];
                Log.Warning("[Net] a new entity is attached to one of a level that is not loaded here");
                return default;
            case var kind:
                throw new InvalidDataException($"Unknown kind of parent {kind}.");
        }
    }

    private int Receive(NetBufferReader reader, World world, Entity entity, in Origin origin, in ReplicationReadContext context)
    {
        var slot = ReadHeader(reader, out var length, origin);
        _entities[slot] = entity;
        ReadEntryOrFree(reader, slot, length, in context);
        Join(world, slot);
        return slot;
    }

    // A slot with half of its values is worse than none.
    private void ReadEntryOrFree(NetBufferReader reader, int slot, int length, in ReplicationReadContext context)
    {
        try
        {
            ReadEntry(reader, slot, length, in context);
            if (!_itself!.IsPresent(slot))
                throw new InvalidDataException($"Spawn of {IdOf(slot):X8}: it has no {nameof(Networked)}.");
        }
        catch
        {
            Free(slot);
            throw;
        }
    }

    // Takes the slot that the server has given.
    private int ReadHeader(NetBufferReader reader, out int length, in Origin origin)
    {
        var id = ReadId(reader);
        length = (int)Math.Min(reader.ReadVarUInt32(), int.MaxValue);
        if (length > reader.Remaining)
            throw new InvalidDataException($"Entity {id:X8}: length {length} exceeds the {reader.Remaining} bytes left.");
        var slot = SlotOf(id);
        EnsureSlots(slot + 1);
        if (_origins[slot].Kind != Kind.None)
            throw new InvalidDataException($"Spawn of {id:X8}: its slot is in use.");
        _slotCount = Math.Max(_slotCount, slot + 1);
        _generations[slot] = GenerationOf(id);
        Take(slot, default, origin);
        return slot;
    }

    private void ReadEntry(NetBufferReader reader, int slot, int length, in ReplicationReadContext context)
    {
        var start = reader.Position;
        var entity = World is { } world && world.IsAlive(_entities[slot]) ? _entities[slot] : default;
        while (reader.Position - start < length)
        {
            var index = reader.ReadVarUInt32();
            if (index >= (uint)_components.Length)
                throw new InvalidDataException($"Entity {IdOf(slot):X8}: unknown component {index}.");
            var component = _components[index];
            var oldCell = ReferenceEquals(component, _cells) && _cells.IsPresent(slot) ? _cells.Value(slot) : default(WorldCell?);
            var mask = reader.ReadVarUInt64();
            if (mask == 0 && ReferenceEquals(component, _itself))
                throw new InvalidDataException($"Entity {IdOf(slot):X8}: it cannot lose its {nameof(Networked)}.");
            component.Read(reader, slot, entity, mask, in context);
            if (oldCell is { } cell && _cells!.IsPresent(slot))
            {
                // Samples before this one are places in the old cell; count them from the new one.
                _transforms!.ChangeSamples(slot, context.Tick, cell.RelativeTo(_cells.Value(slot)), static (transform, offset) =>
                {
                    transform.Translation += offset;
                    return transform;
                });
            }
        }

        if (reader.Position - start != length)
            throw new InvalidDataException($"Entity {IdOf(slot):X8}: {reader.Position - start} bytes read, {length} declared.");
        _newest[slot] = context.Tick;
    }

    // An entity gets what its slot has, and its number.
    private void Join(World world, int slot)
    {
        var entity = _entities[slot];
        foreach (var component in _components)
            component.Apply(slot, entity);
        ref var networked = ref world.Get<Networked>(entity);
        (networked.Slot, networked.Id) = (slot, IdOf(slot));
    }

    private void Attach(World world, int slot)
    {
        var number = _origins[slot].Scene;
        var entity = number < _level!.Numbered.Length ? _level.Numbered[number] : default;
        if (!world.IsAlive(entity))
            return;
        _entities[slot] = entity;
        Join(world, slot);
    }

    // The level may come later than what the server says about its entities, and may be loaded again.
    private void FindLevel(World world)
    {
        var level = world.Resource<SceneEntities>();
        if (ReferenceEquals(level, _level))
            return;
        _level = level;
        _clientLevelHash = HashOf(level);
        if (_levelSlots == 0 || _clientLevelHash == 0)
            return;
        for (var slot = 1; slot < _slotCount; slot++)
        {
            if (_origins[slot].Kind == Kind.Level && _origins[slot].Level == _clientLevelHash && !world.IsAlive(_entities[slot]))
                Attach(world, slot);
        }
    }

    /// <summary>Despawns what the server did.</summary>
    public void ReadDespawns(NetBufferReader reader)
    {
        ReadDespawns(reader, isOutOfSight: false);
        ReadDespawns(reader, isOutOfSight: true);
    }

    private void ReadDespawns(NetBufferReader reader, bool isOutOfSight)
    {
        for (var count = reader.ReadVarUInt32(); count > 0; count--)
        {
            var id = ReadId(reader);
            var slot = SlotOf(id);
            if (slot >= _slotCount || _generations[slot] != GenerationOf(id) || _origins[slot].Kind == Kind.None)
                continue;
            var (origin, entity) = (_origins[slot], _entities[slot]);
            if (origin.Kind == Kind.Level)
                _levelSlots--;
            if (origin.Kind == Kind.Part)
                RemovePart(slot);
            foreach (var part in origin.Parts ?? [])
            {
                if (part != 0 && _origins[part].Kind == Kind.Part)
                    Free(part);
            }

            Free(slot);
            if (World is not { } world)
                continue;
            if (world.IsAlive(entity))
                world.Hierarchy.Despawn(entity);
            world.SendEvent(new NetworkDespawned(id, isOutOfSight));
        }
    }

    /// <summary>Reads the entities of a snapshot.</summary>
    /// <param name="reader">The snapshot.</param>
    /// <param name="tick">Its tick.</param>
    /// <param name="untruncated">The last one that had everything that changed.</param>
    /// <param name="applyDirectly">Whether nothing is blended.</param>
    /// <returns>Whether all of it could be used: false when the spawn of an entity has not come yet.</returns>
    public bool ReadSnapshot(NetBufferReader reader, uint tick, uint untruncated, bool applyDirectly)
    {
        var complete = true;
        while (reader.ReadVarUInt32() is not 0 and var slot)
        {
            var generation = reader.ReadByte();
            var length = reader.ReadVarUInt32();
            if (length > (uint)reader.Remaining)
                throw new InvalidDataException($"Snapshot of entity {slot}: length {length} exceeds the {reader.Remaining} bytes left.");
            if (slot >= (uint)_slotCount || _generations[slot] != generation || _origins[slot].Kind == Kind.None)
            {
                // Either its spawn is still under way or its despawn has overtaken this. Only the first matters, and saying so does no harm in the second.
                complete = false;
                reader.Skip((int)length);
                continue;
            }

            if (tick <= _newest[slot])
            {
                // It went and came again, and this is from before.
                reader.Skip((int)length);
                continue;
            }

            var known = Math.Max(untruncated, _newest[slot]);
            var context = new ReplicationReadContext(tick, known == 0 ? tick : known, applyDirectly);
            ReadEntry(reader, (int)slot, (int)length, in context);
        }

        return complete;
    }

    /// <summary>Every frame: moves the blended values on, and looks for the entities of a level that has been loaded.</summary>
    public void Interpolate(double renderTick, uint untruncated, double maxExtrapolation)
    {
        if (World is not { } world || _inUse == 0)
            return;
        FindLevel(world);
        foreach (var component in _components)
            component.Interpolate(renderTick, untruncated, maxExtrapolation);
    }

    public void ClearInterpolation()
    {
        foreach (var component in _components)
            component.ClearInterpolation();
    }

    /// <summary>The place that was just set counts from the server's cell, whatever cell the entity has been in here meanwhile.</summary>
    public void ApplyCell(int slot, Entity entity)
    {
        if (_cells!.IsPresent(slot) && World!.TryGet<WorldCell>(entity, out var cell) && cell != _cells.Value(slot))
            World.Set(entity, _cells.Value(slot));
    }
}
