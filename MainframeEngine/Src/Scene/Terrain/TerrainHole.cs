using System.Numerics;

namespace MainframeEngine;

/// <summary>
/// A hole in the ground of a terrain, for the mouth of a cave, a mine or a cellar: there the ground is neither drawn nor solid, and no plant grows. What is seen through it, and stood
/// on, is a mesh of the game's. The hole is made of whole squares of the height grid, those whose middle it covers, so let rocks or a frame hide its edge.
/// </summary>
/// <remarks>The heights stay as they are: <see cref="TerrainGround.HeightAt"/> answers as if there were ground, and <see cref="TerrainGround.IsHole"/> tells that there is none.</remarks>
[EditorIcon("circle-dashed")]
public sealed class TerrainHole : Resource
{
    /// <summary>The middle, in metres along X and Z: from the corner of a <see cref="TerrainData"/>, or in the world for a <see cref="TerrainWorld"/>.</summary>
    [Export]
    public Vector2 Position { get; set; }

    /// <summary>Metres across, along its own X and Z.</summary>
    [Export]
    public Vector2 Size { get; set; } = new(4f, 4f);

    /// <summary>How far it is turned about the vertical, as the rotation of an entity.</summary>
    [Export(Range = "-180,180,1")]
    public float YawDegrees { get; set; }

    /// <summary>An ellipse instead of a rectangle.</summary>
    [Export]
    public bool Round { get; set; }

    /// <summary>Marks the squares of a grid that it takes away.</summary>
    internal void Cut(Span<bool> quads, int side, float spacing, ref bool any)
    {
        var half = Vector2.Abs(Size) * 0.5f;
        if (!(half.X > 0f && half.Y > 0f))
            return;
        var (sin, cos) = MathF.SinCos(float.DegreesToRadians(YawDegrees));
        var reach = half.Length();
        var (x0, x1) = (First(Position.X - reach), Last(Position.X + reach));
        var (z0, z1) = (First(Position.Y - reach), Last(Position.Y + reach));
        for (var z = z0; z <= z1; z++)
        {
            for (var x = x0; x <= x1; x++)
            {
                if (!Covers(new Vector2((x + 0.5f) * spacing, (z + 0.5f) * spacing) - Position, half, sin, cos))
                    continue;
                quads[z * side + x] = true;
                any = true;
            }
        }

        int First(float at) => (int)Math.Clamp(MathF.Floor(at / spacing), 0f, side);

        int Last(float at) => (int)Math.Clamp(MathF.Floor(at / spacing), -1f, side - 1);
    }

    private bool Covers(Vector2 from, Vector2 half, float sin, float cos)
    {
        var own = new Vector2(from.X * cos - from.Y * sin, from.X * sin + from.Y * cos) / half;
        return Round ? own.LengthSquared() <= 1f : MathF.Max(MathF.Abs(own.X), MathF.Abs(own.Y)) <= 1f;
    }

    /// <summary>Whether a place is in it.</summary>
    /// <param name="place">Along X and Z, measured as <see cref="Position"/> is.</param>
    public bool Covers(Vector2 place)
    {
        var half = Vector2.Abs(Size) * 0.5f;
        var (sin, cos) = MathF.SinCos(float.DegreesToRadians(YawDegrees));
        return half.X > 0f && half.Y > 0f && Covers(place - Position, half, sin, cos);
    }

    /// <summary>The same hole, measured from another corner.</summary>
    internal TerrainHole From(Vector2 corner) => new() { Position = Position - corner, Size = Size, YawDegrees = YawDegrees, Round = Round };

    /// <summary>Whether it can reach into a square.</summary>
    internal bool Touches(Vector2 corner, float size)
    {
        var nearest = Vector2.Clamp(Position, corner, corner + new Vector2(size));
        return Vector2.Distance(nearest, Position) <= Size.Length() * 0.5f;
    }
}
