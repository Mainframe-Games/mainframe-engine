using System.Numerics;
using MainframeEngine;
using MainframeEngine.Ecs;

namespace Beach;

/// <summary>Somebody who is not seen walks along the shore ahead of a <see cref="CoastWalk"/>, now nearer to the water and now further. The sand keeps the prints until a wave takes them (<see cref="Surfs.Press"/>).</summary>
[Component]
public struct Footprints()
{
    /// <summary>This far ahead, in metres.</summary>
    [Export] public float Ahead = 4f;

    /// <summary>Metres up the beach from the waterline, in the middle.</summary>
    [Export] public float Beside = 4f;

    /// <summary>Metres by which that changes to either side.</summary>
    [Export] public float Sway = 1.5f;

    /// <summary>From one foot to the next, in metres.</summary>
    [Export] public float Step = 0.68f;
}

public static partial class FootprintSystems
{
    private const float Apart = 0.09f; // metres of a foot from the line of the walk
    private const float Sink = 0.045f;
    private const float WayPerSway = 9f; // metres

    [System]
    private static void Walk(in CoastWalk walk, in Footprints feet, Res<Terrains> terrains, Res<Surfs> surfs)
    {
        var walked = walk.Walked + feet.Ahead;
        var step = (int)(walked / feet.Step);
        var part = walked / feet.Step - step;
        var (here, next) = (At(walk, feet, terrains.Value, (step + 0.5f) * feet.Step), At(walk, feet, terrains.Value, (step + 1f) * feet.Step));
        var way = Vector3.Normalize((next - here) with { Y = 0f });
        var foot = here + new Vector3(-way.Z, 0f, way.X) * (step % 2 == 0 ? Apart : -Apart);

        // The heel is narrower than the ball and comes down first.
        if (part < 0.75f)
            Press(foot - way * 0.075f, 0.034f, 0.03f);
        if (part > 0.1f)
            Press(foot + way * 0.055f, 0.046f, 0.05f);

        void Press(Vector3 middle, float radius, float half)
        {
            var (from, to) = (middle - way * half, middle + way * half);
            surfs.Value.Press(On(terrains.Value, from, radius - Sink), On(terrains.Value, to, radius - Sink), radius);
        }
    }

    // Where the walk is after so many metres.
    private static Vector3 At(in CoastWalk walk, in Footprints feet, Terrains terrains, float walked)
    {
        var shore = CoastSystems.Waterline(walk, terrains, (walked - walk.Walked) / walk.Reach.X, out var outwards);
        return shore - outwards * (feet.Beside + feet.Sway * MathF.Sin(walked / WayPerSway));
    }

    private static Vector3 On(Terrains terrains, Vector3 place, float above) =>
        place with { Y = (terrains.TryGetHeight(place.X, place.Z, out var ground) ? ground : 0f) + above };
}
