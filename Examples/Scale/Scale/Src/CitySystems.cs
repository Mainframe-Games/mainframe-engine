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

    /// <summary>Blocks from side to side, along X; 0 for as many as <see cref="Blocks"/>.</summary>
    [Export] public int BlocksAcross;

    [Export] public int PiecesPerBlock = 284;

    [Export] public int Pedestrians = 100_000;

    /// <summary>The edge of the cells the city is streamed in, in metres; 0 to have all of it in memory.</summary>
    [Export] public float CellSize;
}

/// <summary>Moves the camera straight ahead, and over the land if there is one.</summary>
[Component]
public struct Flight
{
    [Export] public float Speed;

    /// <summary>It sets off once what is around it is there.</summary>
    internal bool Started;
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
    private static void Fly(ref LocalTransform transform, ref Flight flight, Res<ScheduleTime> time, Res<WorldStreaming> streaming, Res<FlownLand> flown)
    {
        var height = flown.Value.Land is null ? transform.Translation.Y : flown.Value.HeightAt(transform.Translation.X, transform.Translation.Z);
        if (!flight.Started)
            transform.Translation.Y = height;
        flight.Started |= streaming.Value.IsSettled;
        if (!flight.Started)
            return;
        transform.Translation.Z -= flight.Speed * (float)time.Value.Delta;
        transform.Translation.Y = float.Lerp(height, transform.Translation.Y, MathF.Exp(-(float)time.Value.Delta));
        RunReport.Check("the world near the camera is there", streaming.Value.IsSettled);
    }

    [System]
    private static void Walk(ref LocalTransform transform, ref Pedestrian pedestrian, Res<ScheduleTime> time)
    {
        var side = pedestrian.HalfSide * 2f;
        pedestrian.Distance = (pedestrian.Distance + pedestrian.Speed * (float)time.Value.Delta) % (side * 4f);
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
