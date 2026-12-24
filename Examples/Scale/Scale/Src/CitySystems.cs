using System.Numerics;
using MainframeEngine;
using MainframeEngine.Ecs;

namespace Scale;

/// <summary>How large the city is. The defaults are the 4 x 4 km of the engine's targets (docs/proposals/engine-scaling.md).</summary>
[Component]
public struct CityPlan()
{
    /// <summary>Blocks along each side, <see cref="City.BlockSize"/> metres apart.</summary>
    [Export] public int Blocks = 40;

    [Export] public int PiecesPerBlock = 284;

    [Export] public int Pedestrians = 100_000;
}

/// <summary>Moves straight ahead in the direction it does not tilt to: the camera's.</summary>
[Component]
public struct Flight
{
    [Export] public float Speed;
}

/// <summary>Walks round a block.</summary>
[Component]
public struct Pedestrian
{
    public Vector2 Center;
    public float HalfSide;

    /// <summary>Metres walked from a corner.</summary>
    public float Distance;

    public float Speed;
}

public static partial class CitySystems
{
    [System]
    private static void Fly(ref LocalTransform transform, in Flight flight, Res<ScheduleTime> time) =>
        transform.Translation.Z -= flight.Speed * time.Value.Delta;

    [System]
    private static void Walk(ref LocalTransform transform, ref Pedestrian pedestrian, Res<ScheduleTime> time)
    {
        var side = pedestrian.HalfSide * 2f;
        pedestrian.Distance = (pedestrian.Distance + pedestrian.Speed * time.Value.Delta) % (side * 4f);
        var along = pedestrian.Distance % side - pedestrian.HalfSide;
        var place = (int)(pedestrian.Distance / side) switch
        {
            0 => new Vector2(along, -pedestrian.HalfSide),
            1 => new Vector2(pedestrian.HalfSide, along),
            2 => new Vector2(-along, pedestrian.HalfSide),
            _ => new Vector2(-pedestrian.HalfSide, -along),
        };
        transform.Translation.X = pedestrian.Center.X + place.X;
        transform.Translation.Z = pedestrian.Center.Y + place.Y;
    }
}
