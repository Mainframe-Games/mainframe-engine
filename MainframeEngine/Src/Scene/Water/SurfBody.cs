using System.Numerics;

namespace MainframeEngine;

/// <summary>Answers <see cref="WaterQueries"/> for the simulated water of an <see cref="Ecs.Surf"/>. Inside an <see cref="Ecs.Ocean"/> that one asks it.</summary>
internal sealed class SurfBody : IWaterBody3D
{
    // Frames without a question until the GPU no longer tells the CPU about its water.
    private const int Patience = 120;

    private Vector3 _place;
    private Vector2 _axis = Vector2.UnitX;
    private float _reach;
    private int _asked;

    /// <summary>Null while there is no water.</summary>
    public SurfReport? Report { get; set; }

    /// <summary>Whether anything asked lately. Once a frame.</summary>
    public bool IsAsked
    {
        get
        {
            var left = Volatile.Read(ref _asked);
            if (left > 0)
                Volatile.Write(ref _asked, left - 1);
            return left > 0;
        }
    }

    /// <inheritdoc />
    public Aabb WaterBounds { get; private set; }

    /// <param name="place">The entity, at the level of the still sea.</param>
    /// <param name="axis">The x axis of the square in the world.</param>
    /// <param name="middle">Of the square, x and z.</param>
    /// <param name="size">Metres along its sides.</param>
    public void Put(Vector3 place, Vector2 axis, Vector2 middle, float size)
    {
        const float Highest = 4f;
        const float Deepest = 10f;
        (_place, _axis, _reach) = (place, axis, size * 0.75f); // its corners, whichever way it is turned
        WaterBounds = new Aabb(new Vector3(middle.X - _reach, place.Y - Deepest, middle.Y - _reach), new Vector3(middle.X + _reach, place.Y + Highest, middle.Y + _reach));
    }

    /// <inheritdoc />
    public bool TrySample(Vector3 position, out WaterSample sample) => Sample(position, out sample) >= 0f && sample.ColumnDepth > 0f;

    /// <summary>The water at a place, with a depth of 0 where the ground is dry.</summary>
    /// <returns>Metres from the nearest side of the square; below 0 when it has no answer.</returns>
    public float Sample(Vector3 position, out WaterSample sample)
    {
        sample = default;
        if (Volatile.Read(ref _asked) < Patience)
            Volatile.Write(ref _asked, Patience);
        if (Report is not { } report)
            return -1f;
        var from = new Vector2(position.X - _place.X, position.Z - _place.Z);
        var across = new Vector2(-_axis.Y, _axis.X);
        var inside = report.Sample(new Vector2(Vector2.Dot(from, _axis), Vector2.Dot(from, across)), out var water);
        var flow = water.Z * _axis + water.W * across;
        sample = new WaterSample(_place.Y + water.X, water.Y, new Vector3(flow.X, 0f, flow.Y));
        return inside;
    }
}
