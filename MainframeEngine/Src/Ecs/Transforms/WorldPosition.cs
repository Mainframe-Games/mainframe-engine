using System.Numerics;

namespace MainframeEngine.Ecs;

/// <summary>
/// The 64 m cube of the world an entity's transforms are relative to the middle of (docs/engine/transforms.md#cells): the cell of the
/// entity without a parent it hangs from, or its own. An entity that does not have the component is in cell (0, 0, 0).
/// </summary>
/// <param name="x">Cells along X.</param>
/// <param name="y">Cells along Y.</param>
/// <param name="z">Cells along Z.</param>
[Component]
public struct WorldCell(int x, int y, int z) : IEquatable<WorldCell>
{
    /// <summary>The edge of a cell in metres. A power of two, so that cells turn into metres without rounding.</summary>
    public const float Size = 64f;

    /// <summary>How far a transform may be from the middle of its cell before it goes to the next: 8 m beyond the border, so that standing on one changes nothing.</summary>
    internal const float Reach = 40f;

    /// <summary>Cells along X.</summary>
    public int X = x;

    /// <summary>Cells along Y.</summary>
    public int Y = y;

    /// <summary>Cells along Z.</summary>
    public int Z = z;

    /// <summary>From the middle of <paramref name="origin"/> to the middle of this cell, in metres.</summary>
    public readonly Vector3 RelativeTo(WorldCell origin) => new Vector3(X - origin.X, Y - origin.Y, Z - origin.Z) * Size;

    /// <summary>Moves <paramref name="offset"/> into the cell it is in, on every axis it is more than <paramref name="reach"/> out on.</summary>
    /// <returns>Whether the cell changed.</returns>
    internal bool TakeIn(ref Vector3 offset, float reach)
    {
        var distance = Vector3.Abs(offset);
        if (!(distance.X > reach || distance.Y > reach || distance.Z > reach))
            return false;
        var moved = Step(ref X, ref offset.X, reach);
        moved |= Step(ref Y, ref offset.Y, reach);
        moved |= Step(ref Z, ref offset.Z, reach);
        return moved;

        static bool Step(ref int cell, ref float offset, float reach)
        {
            if (!(MathF.Abs(offset) > reach))
                return false;
            var cells = MathF.Floor((offset / Size) + 0.5f);
            if (!(MathF.Abs(cells) < int.MaxValue)) // not a number, or not in any world: left for who wrote it to see
                return false;
            cell += (int)cells;
            offset -= cells * Size; // exact: a multiple of 64 close to the offset
            return cells != 0f;
        }
    }

    public readonly bool Equals(WorldCell other) => X == other.X && Y == other.Y && Z == other.Z;

    public override readonly bool Equals(object? obj) => obj is WorldCell other && Equals(other);

    public override readonly int GetHashCode() => HashCode.Combine(X, Y, Z);

    public override readonly string ToString() => $"({X}, {Y}, {Z})";

    public static bool operator ==(WorldCell a, WorldCell b) => a.Equals(b);

    public static bool operator !=(WorldCell a, WorldCell b) => !a.Equals(b);
}

/// <summary>
/// A position in a world of any size: a cell and the distance from its middle (docs/engine/transforms.md#cells). The difference of two is
/// exact to a few micrometres when they are close to each other, wherever they are. A value for code to pass around; entities have a
/// <see cref="WorldCell"/> and their transforms.
/// </summary>
/// <param name="cell">The cell.</param>
/// <param name="offset">Metres from its middle. It may be in another cell; see <see cref="Normalized"/>.</param>
public struct WorldPosition(WorldCell cell, Vector3 offset) : IEquatable<WorldPosition>
{
    /// <summary>The cell.</summary>
    public WorldCell Cell = cell;

    /// <summary>Metres from the middle of the cell.</summary>
    public Vector3 Offset = offset;

    /// <summary>The same position with the cell it is in, so that the offset is at most 32 m on every axis.</summary>
    public readonly WorldPosition Normalized()
    {
        var position = this;
        position.Cell.TakeIn(ref position.Offset, WorldCell.Size / 2f);
        return position;
    }

    /// <summary>The position in metres from the middle of <paramref name="origin"/>. Precise when that is near.</summary>
    public readonly Vector3 RelativeTo(WorldCell origin) => Cell.RelativeTo(origin) + Offset;

    /// <summary>Compares cell and offset: normalise both first to ask whether two are at the same place.</summary>
    public readonly bool Equals(WorldPosition other) => Cell == other.Cell && Offset == other.Offset;

    public override readonly bool Equals(object? obj) => obj is WorldPosition other && Equals(other);

    public override readonly int GetHashCode() => HashCode.Combine(Cell, Offset);

    public override readonly string ToString() => $"{Offset} in {Cell}";

    /// <summary>From <paramref name="b"/> to <paramref name="a"/>, in metres.</summary>
    public static Vector3 operator -(WorldPosition a, WorldPosition b) => a.Cell.RelativeTo(b.Cell) + (a.Offset - b.Offset);

    /// <summary>The position <paramref name="offset"/> metres on, normalised.</summary>
    public static WorldPosition operator +(WorldPosition position, Vector3 offset) =>
        new WorldPosition(position.Cell, position.Offset + offset).Normalized();

    public static bool operator ==(WorldPosition a, WorldPosition b) => a.Equals(b);

    public static bool operator !=(WorldPosition a, WorldPosition b) => !a.Equals(b);
}
