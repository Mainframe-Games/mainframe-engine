using System.Numerics;
using MainframeEngine;
using MainframeEngine.Ecs;

namespace Beach;

/// <summary>Walks the camera along the waterline of an island, looking out over the surf.</summary>
[Component]
public struct CoastWalk()
{
    /// <summary>The middle of the island, x and z.</summary>
    [Export] public Vector2 Middle = new(256f, 256f);

    /// <summary>The waterline lies between these distances from the middle, in metres.</summary>
    [Export] public Vector2 Reach = new(80f, 150f);

    /// <summary>How fast it walks.</summary>
    [Export] public float MetersPerSecond = 5f;

    /// <summary>Where it begins, in degrees around the middle.</summary>
    [Export] public float StartDegrees = -138f;

    /// <summary>How far it looks along the shore for each metre that it looks out to sea; back when below 0.</summary>
    [Export] public float Along = -0.7f;

    /// <summary>How far it looks down for each metre that it looks out to sea.</summary>
    [Export] public float Down = 0.12f;

    /// <summary>Reads the water back and checks that it stays where it is (<see cref="CoastTrial"/>). For the scenarios.</summary>
    [Export] public bool Trial;

    /// <summary>Metres walked.</summary>
    public float Walked;
}

public static partial class CoastSystems
{
    private const float EyeHeight = 1.9f;
    private const float Beside = 6f; // metres from the waterline, up the beach

    /// <summary>Where the sand meets the still sea.</summary>
    /// <param name="walk">The walk.</param>
    /// <param name="terrains">The ground.</param>
    /// <param name="ahead">This far on from where it is now, in radians around the island.</param>
    /// <param name="outwards">Out to sea from there.</param>
    public static Vector3 Waterline(in CoastWalk walk, Terrains terrains, float ahead, out Vector3 outwards)
    {
        var angle = float.DegreesToRadians(walk.StartDegrees) + walk.Walked / walk.Reach.X + ahead;
        outwards = new Vector3(MathF.Cos(angle), 0f, MathF.Sin(angle));
        var middle = new Vector3(walk.Middle.X, 0f, walk.Middle.Y);
        var (inland, sea) = (walk.Reach.X, walk.Reach.Y);
        for (var i = 0; i < 12; i++)
        {
            var between = (inland + sea) / 2f;
            var at = middle + outwards * between;
            if (terrains.TryGetHeight(at.X, at.Z, out var height) && height > 0f)
                inland = between;
            else
                sea = between;
        }

        return middle + outwards * inland;
    }

    [System]
    private static void Walk(ref LocalTransform place, ref CoastWalk walk, Res<ScheduleTime> time, Res<Terrains> terrains)
    {
        walk.Walked += walk.MetersPerSecond * (float)time.Value.Delta;
        var shore = Waterline(walk, terrains.Value, 0f, out var out3D);
        var stands = shore - out3D * Beside;
        terrains.Value.TryGetHeight(stands.X, stands.Z, out var ground);
        var along = Vector3.Cross(out3D, Vector3.UnitY);
        place.Translation = stands with { Y = ground + EyeHeight };
        var forward = Vector3.Normalize(out3D + along * walk.Along - Vector3.UnitY * walk.Down);
        var right = Vector3.Normalize(Vector3.Cross(forward, Vector3.UnitY));
        var up = Vector3.Cross(right, forward);
        place.Rotation = Quaternion.CreateFromRotationMatrix(new Matrix4x4(
            right.X, right.Y, right.Z, 0f,
            up.X, up.Y, up.Z, 0f,
            -forward.X, -forward.Y, -forward.Z, 0f,
            0f, 0f, 0f, 1f));
    }
}
