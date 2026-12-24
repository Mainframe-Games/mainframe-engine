using System.Runtime.InteropServices;
using MainframeEngine.Ecs;

namespace MainframeEngine.Networking;

// Who gets what (docs/networking/replication-of-entities.md#only-what-is-near): the world is cut into square cells, and a client has what is in the cells of its own entities and in those around them.
internal sealed partial class EntityReplication
{
    private const float Overlap = 0.1f; // of a cell: how far beyond the border something still counts as inside, so that standing on one changes nothing

    private readonly List<int> _moved = []; // slots that are new or in another cell since the last tick
    private readonly List<int> _attached = []; // slots with an Above
    private Placed[] _places = [];

    private struct Placed
    {
        public int X, Y; // the cell
        public bool HasCell;
        public bool Everywhere;
        public PeerId Owner;
        public uint Above; // the id of the root it hung from when it was spawned, as it does on the clients
    }

    /// <summary>The edge of a cell; 0 when every client has everything.</summary>
    public float InterestCellSize { get; set; }

    private static long Key(int x, int y) => ((long)x << 32) | (uint)y;

    /// <summary>The clients that have something to hear of the last <see cref="Capture"/> find it in their <see cref="EntityAcknowledgements"/>.</summary>
    private void UpdateInterest(World world, uint tick)
    {
        FindPlaces(world);
        foreach (var peer in _peers)
        {
            if (!peer.IsReady)
                continue;
            if (!peer.IsOutdated)
            {
                foreach (var slot in _moved)
                    Decide(peer, slot, tick);
                continue;
            }

            peer.IsOutdated = false;
            FindCells(peer);
            for (var slot = 1; slot < _slotCount; slot++)
            {
                if (_origins[slot].Kind is not (Kind.None or Kind.Part))
                    Decide(peer, slot, tick);
            }
        }

        _moved.Clear();
    }

    private void FindPlaces(World world)
    {
        var all = false;
        for (var i = _attached.Count - 1; i >= 0; i--)
        {
            ref var place = ref _places[_attached[i]];
            if (place.Above != 0 && IsUsed(place.Above))
                continue;
            all |= place.Above != 0; // it goes by itself from now on
            place.Above = 0;
            _attached.RemoveAt(i);
        }

        foreach (var chunk in _networked!)
        {
            var isIn3D = chunk.Has<LocalTransform>();
            var isIn2D = !isIn3D && chunk.Has<LocalTransform2D>();
            if (!(all || chunk.HasChanged<Networked>(_since) || chunk.Has<Parent>() || (isIn3D && chunk.HasChanged<LocalTransform>(_since)) || (isIn2D && chunk.HasChanged<LocalTransform2D>(_since))
                || (chunk.Has<WorldCell>() && chunk.HasChanged<WorldCell>(_since))))
                continue;
            var entities = chunk.Entities;
            var networked = chunk.ReadColumn<Networked>();
            for (var row = 0; row < entities.Length; row++)
            {
                var slot = networked[row].Slot;
                if (slot <= 0 || !IsOf(slot, entities[row]) || _origins[slot].Kind == Kind.Part)
                    continue;
                ref var place = ref _places[slot];
                if (place.Owner != networked[row].Authority)
                {
                    Outdate(place.Owner);
                    Outdate(networked[row].Authority);
                    place.Owner = networked[row].Authority;
                }

                if (place.Above != 0)
                    continue;
                var next = place;
                next.Everywhere = networked[row].Everywhere || !(isIn3D || isIn2D);
                if (isIn3D)
                {
                    var at = EntityPlace.In3D(chunk, row, default);
                    MoveTo(ref next, at.X, at.Z);
                }
                else if (isIn2D)
                {
                    var at = EntityPlace.In2D(chunk, row);
                    MoveTo(ref next, at.X, at.Y);
                }
                else
                {
                    next.HasCell = false;
                }

                Put(slot, next);
            }
        }

        foreach (var slot in _attached)
        {
            var top = _places[slot];
            while (top.Above != 0 && IsUsed(top.Above))
                top = _places[SlotOf(top.Above)];
            var place = _places[slot];
            (place.X, place.Y, place.HasCell, place.Everywhere) = (top.X, top.Y, top.HasCell, top.Everywhere);
            Put(slot, place);
        }
    }

    private bool IsUsed(uint id) => _generations[SlotOf(id)] == GenerationOf(id) && _origins[SlotOf(id)].Kind != Kind.None;

    private void MoveTo(ref Placed place, float x, float y)
    {
        (x, y) = (x / InterestCellSize, y / InterestCellSize);
        const float reach = 0.5f + Overlap;
        if (place.HasCell && MathF.Abs(x - place.X - 0.5f) <= reach && MathF.Abs(y - place.Y - 0.5f) <= reach)
            return;
        (place.X, place.Y, place.HasCell) = ((int)MathF.Floor(x), (int)MathF.Floor(y), true);
    }

    private void Put(int slot, in Placed next)
    {
        ref var place = ref _places[slot];
        if ((place.X, place.Y, place.HasCell, place.Everywhere) == (next.X, next.Y, next.HasCell, next.Everywhere))
            return;
        place = next;
        _moved.Add(slot);
        Outdate(place.Owner);
    }

    private void Outdate(PeerId owner)
    {
        if (owner == MultiplayerApi.ServerPeerId)
            return;
        foreach (var peer in _peers)
            peer.IsOutdated |= peer.Id == owner;
    }

    // The cells around everything that is the peer's.
    private void FindCells(EntityAcknowledgements peer)
    {
        peer.Cells.Clear();
        for (var slot = 1; slot < _slotCount; slot++)
        {
            ref readonly var place = ref _places[slot];
            if (place.Owner != peer.Id || !place.HasCell || _origins[slot].Kind is Kind.None or Kind.Part)
                continue;
            for (var x = -1; x <= 1; x++)
            {
                for (var y = -1; y <= 1; y++)
                    peer.Cells.Add(Key(place.X + x, place.Y + y));
            }
        }
    }

    private void Decide(EntityAcknowledgements peer, int slot, uint tick)
    {
        ref readonly var origin = ref _origins[slot];
        ref readonly var place = ref _places[slot];
        var isWanted = place.Everywhere || (place.HasCell && peer.Cells.Contains(Key(place.X, place.Y)));
        ref var sight = ref peer.Sights[slot];
        if (sight == Sight.None)
        {
            if (!isWanted && origin.Kind != Kind.Level)
                return;
            peer.Arrived.Add(slot);
            Show(peer, slot, Sight.Followed, tick);
            foreach (var part in origin.Parts ?? [])
                Show(peer, part, Sight.Followed, tick);
        }

        if (isWanted == (sight == Sight.Followed))
            return;
        if (origin.Kind == Kind.Level)
        {
            // The client loaded it with the level: it stays as it was last seen.
            (sight, peer.Ticks[slot], peer.Kept[slot]) = isWanted ? (Sight.Followed, peer.Kept[slot], 0u) : (Sight.Kept, uint.MaxValue, peer.Ticks[slot]);
            return;
        }

        peer.OutOfSight.Add(IdOf(slot));
        Show(peer, slot, Sight.None, uint.MaxValue);
        foreach (var part in origin.Parts ?? [])
            Show(peer, part, Sight.None, uint.MaxValue);
    }

    private static void Show(EntityAcknowledgements peer, int slot, Sight sight, uint tick)
    {
        if (slot != 0)
            (peer.Sights[slot], peer.Ticks[slot]) = (sight, tick);
    }

    // The slot may be another entity's a moment later, so who had it is noted now.
    private void ForgetInterest(int slot)
    {
        if (InterestCellSize <= 0f)
            return;
        foreach (var peer in _peers)
        {
            if (peer.Sights[slot] != Sight.None)
                peer.Gone.Add(IdOf(slot));
            foreach (var part in _origins[slot].Parts ?? [])
                Show(peer, part, Sight.None, uint.MaxValue);
            Show(peer, slot, Sight.None, uint.MaxValue);
        }

        Outdate(_places[slot].Owner);
        _places[slot] = default;
    }

    // Where new roots hang, once all of them have a slot.
    private void FindAbove(World world)
    {
        foreach (var slot in _newRoots)
        {
            if (_origins[slot].Kind == Kind.Level || !world.TryGet<Networked>(ParentOf(world, _entities[slot]), out var above) || above.Slot <= 0)
                continue;
            ref readonly var origin = ref _origins[above.Slot];
            _places[slot].Above = IdOf(origin.Kind == Kind.Part ? origin.Root : above.Slot);
            _attached.Add(slot);
        }
    }

    /// <summary>Whether a client has an entity and is told what happens to it.</summary>
    public bool IsFollowed(EntityAcknowledgements peer, Entity entity) =>
        World is { } world && world.TryGet<Networked>(entity, out var networked) && networked.Slot > 0 && IsOf(networked.Slot, entity)
        && peer.IsReady && (InterestCellSize <= 0f || peer.Sights[networked.Slot] == Sight.Followed);
}

/// <summary>What a client has of an entity.</summary>
internal enum Sight : byte
{
    None,

    /// <summary>All of it, as it is.</summary>
    Followed,

    /// <summary>As it was when it was last near: an entity of the level.</summary>
    Kept,
}
