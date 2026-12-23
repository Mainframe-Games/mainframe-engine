using System.Numerics;
using System.Runtime.CompilerServices;
using MainframeEngine.Ecs;

namespace MainframeEngine;

/// <content>
/// Instances near each other share chunks (#441, docs/rendering/render-world.md#areas), so that culling can skip a chunk by the bounds
/// of all its rows. An area is a block of 512 m, or, once a block holds many instances, a cell of 64 m of it: chunks of a thinly
/// filled world would be nearly empty otherwise.
/// </content>
internal sealed partial class RenderWorld
{
    /// <summary>Side of a cell, in metres, along X and Z; areas have no height.</summary>
    public const float Cell = WorldCell.Size;

    private const int CellsPerBlock = 8;

    /// <summary>Instances in a block at which it splits into its cells: 16 a cell when they are spread evenly.</summary>
    public const int SplitRows = 1024;

    /// <summary>How far past the border an instance goes before it changes its area, so that one on a border stays put.</summary>
    private const float Margin = 8f;

    private const int BlockLevel = 0, CellLevel = 1;

    /// <summary>The area of instances wider than a cell: their chunks have bounds that say little.</summary>
    private const long Wide = 2L << 60;

    private struct Block
    {
        public int Count;
        public bool Split;
    }

    private readonly Dictionary<long, Block> _blocks = [];
    private readonly List<Entity> _strays = [];

    private static long Key(int level, int x, int z) => (long)level << 60 | (long)(x & 0x3FFFFFFF) << 30 | (uint)(z & 0x3FFFFFFF);

    private static (int Level, int X, int Z) Area(long key) =>
        ((int)(key >> 60), (int)(key >> 30) << 2 >> 2, (int)key << 2 >> 2);

    private static long BlockOf(long key)
    {
        var (level, x, z) = Area(key);
        return level == BlockLevel ? key : Key(BlockLevel, x >> 3, z >> 3);
    }

    private static bool IsWide(in Aabb bounds)
    {
        var size = bounds.Max - bounds.Min;
        return !(MathF.Max(size.X, size.Z) <= Cell); // also bounds that are not numbers
    }

    // Lists an instance that is outside its area. Rows must not move while a view of this frame refers to them.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void CheckArea(Entity entity, in Aabb bounds)
    {
        if (!IsInArea(_entities.GroupOf(entity), bounds))
            _strays.Add(entity);
    }

    private static bool IsInArea(long? group, in Aabb bounds)
    {
        if (group is not { } key)
            return bounds.IsEmpty;
        if (key == Wide || IsWide(bounds))
            return key == Wide && IsWide(bounds);
        var (level, x, z) = Area(key);
        var side = level == BlockLevel ? Cell * CellsPerBlock : Cell;
        var center = bounds.Center;
        return MathF.Abs(center.X - (x + 0.5f) * side) <= side * 0.5f + Margin && MathF.Abs(center.Z - (z + 0.5f) * side) <= side * 0.5f + Margin;
    }

    /// <summary>
    /// Moves the instances that left their area to the chunks of the one they are in. Call it before any view of a frame refers to the rows.
    /// </summary>
    public void MoveToAreas()
    {
        if (_strays.Count == 0)
            return;
        for (var i = 0; i < _strays.Count; i++) // a block that splits adds to the list
        {
            var entity = _strays[i];
            if (!_entities.IsAlive(entity))
                continue;
            var bounds = _entities.Read<RenderBounds>(entity).World;
            var from = _entities.GroupOf(entity);
            var split = from is { } old && old != Wide && Area(old).Level == BlockLevel && _blocks[old].Split;
            if (!split && IsInArea(from, bounds))
                continue;
            var to = AreaFor(bounds);
            if (from is { } left)
                Leave(left);
            _entities.SetGroup(entity, to);
            if (to is { } joined)
                Join(joined, entity);
        }

        _strays.Clear();
        Version++;
        RowVersion++;
    }

    private long? AreaFor(in Aabb bounds)
    {
        if (bounds.IsEmpty)
            return null;
        if (IsWide(bounds))
            return Wide;
        var center = bounds.Center / Cell;
        var x = (int)MathF.Floor(center.X); // saturates far beyond any world, where the bounds still say enough
        var z = (int)MathF.Floor(center.Z);
        var block = Key(BlockLevel, x >> 3, z >> 3);
        return _blocks.TryGetValue(block, out var state) && state.Split ? Key(CellLevel, x, z) : block;
    }

    private void Join(long area, Entity entity)
    {
        if (area == Wide)
            return;
        ref var block = ref System.Runtime.InteropServices.CollectionsMarshal.GetValueRefOrAddDefault(_blocks, BlockOf(area), out _);
        if (++block.Count <= SplitRows || block.Split)
            return;
        block.Split = true;
        _entities.CopyGroup(entity, _strays);
    }

    private void Leave(long area)
    {
        if (area == Wide)
            return;
        var key = BlockOf(area);
        ref var block = ref System.Runtime.InteropServices.CollectionsMarshal.GetValueRefOrNullRef(_blocks, key);
        if (--block.Count == 0)
            _blocks.Remove(key);
    }
}
