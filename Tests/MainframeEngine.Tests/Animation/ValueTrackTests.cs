using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine.Tests.Animation;

/// <summary>G1.1–G1.4: what value, bezier and rotation tracks give between their keys, and tracks in a scene file.</summary>
public sealed class ValueTrackTests
{
    private static ValueTrack Value(string property, int components, float[] times, float[] values,
        AnimationInterpolation interpolation = AnimationInterpolation.Linear) =>
        new() { Path = "Lamp", Property = property, Components = components, Times = times, Values = values, Interpolation = interpolation };

    [Fact]
    public void ValueTracksInterpolateNearestLinearCubicAndWithTransitions()
    {
        var times = new[] { 0f, 1f, 2f, 3f };
        var values = new[] { 0f, 10f, 0f, 10f };
        Assert.Equal(5f, Value("Energy", 1, times, values).Sample(0.5)[0], 3);
        Assert.Equal(0f, Value("Energy", 1, times, values, AnimationInterpolation.Nearest).Sample(0.9)[0]);
        var cubic = Value("Energy", 1, times, values, AnimationInterpolation.Cubic).Sample(1.5)[0];
        Assert.Equal(5f, cubic, 3); // symmetric segment: halfway
        var eased = Value("Energy", 1, times, values);
        eased.Transitions = [2f, 1f, 1f, 1f]; // ease in
        Assert.True(eased.Sample(0.5)[0] < 5f);
        Assert.Equal(10f, Value("Energy", 1, times, values).Sample(9)[0]); // past the last key: held
    }

    [Fact]
    public void QuaternionCubicPassesThroughTheKeys()
    {
        var track = new Rotation3DTrack
        {
            Times = [0, 1, 2],
            Values = [Quaternion.Identity, Quaternion.CreateFromAxisAngle(Vector3.UnitY, 1f), Quaternion.CreateFromAxisAngle(Vector3.UnitY, 2f)],
            Interpolation = AnimationInterpolation.Cubic,
        };
        var half = track.Sample(0.5);
        Assert.Equal(0.5f, 2 * MathF.Acos(Math.Clamp(half.W, -1f, 1f)), 2);
        Assert.Equal(1f, 2 * MathF.Acos(Math.Clamp(track.Sample(1.0).W, -1f, 1f)), 3);
    }

    [Fact]
    public void BezierTracksFollowTheirHandles()
    {
        var track = new BezierTrack
        {
            Path = "Lamp",
            Property = "Energy",
            Times = [0f, 1f],
            Values = [0f, 10f],
            OutHandles = [new Vector2(0.3f, 0f), Vector2.Zero],
            InHandles = [Vector2.Zero, new Vector2(-0.3f, 0f)]
        };
        Assert.Equal(0f, track.Sample(0), 3);
        Assert.Equal(10f, track.Sample(1), 3);
        Assert.Equal(5f, track.Sample(0.5), 2); // symmetric handles: halfway in time is halfway in value
        Assert.True(track.Sample(0.1) < 1f); // flat handles ease in
    }

    private static MethodTrack Methods(float[] times, string[] methods, string[] arguments) =>
        new() { Path = "Lamp", Times = times, Methods = methods, Arguments = arguments };

    [Fact]
    public void AnimationsRoundTripThroughAScene()
    {
        var animation = new MainframeEngine.Animation { ResourceName = "all", Length = 3f, LoopMode = AnimationLoopMode.PingPong };
        animation.AddTrack(Value("Tint", 4, [0f, 1f], [1, 0, 0, 1, 0, 0, 1, 1], AnimationInterpolation.Cubic));
        animation.AddTrack(new BezierTrack { Path = "Lamp", Property = "Energy", Times = [0f, 1f], Values = [0f, 1f], InHandles = [new(-0.1f, 0f), new(-0.2f, 0.5f)], OutHandles = [new(0.2f, 0f), Vector2.Zero] });
        animation.AddTrack(Methods([1f], ["Flash"], ["[2, \"blue\"]"]));
        animation.AddTrack(new Position3DTrack { Path = "Lamp", Times = [0f, 1f], Values = [Vector3.Zero, Vector3.One], Transitions = [0.5f, 1f], LoopWrap = false });
        var library = new AnimationLibrary();
        library.Animations.Add(animation);
        using var world = new World();
        world.Spawn(new Animator(ResourceHandle.Of(library), "all"));
        using var other = new World();
        var loaded = EntityScene.Parse(EntityScene.FromWorld(world).ToJson()).Spawn(other);
        var copy = other.Read<Animator>(loaded.All[0]).Library.Value!.Get("all")!;
        Assert.Equal(4, copy.Tracks.Count);
        var value = Assert.IsType<ValueTrack>(copy.Tracks[0]);
        Assert.Equal(AnimationInterpolation.Cubic, value.Interpolation);
        Assert.Equal(4, value.Components);
        Assert.Equal(new Vector2(-0.2f, 0.5f), Assert.IsType<BezierTrack>(copy.Tracks[1]).InHandles[1]);
        Assert.Equal("[2, \"blue\"]", Assert.IsType<MethodTrack>(copy.Tracks[2]).Arguments[0]);
        var position = Assert.IsType<Position3DTrack>(copy.Tracks[3]);
        Assert.False(position.LoopWrap);
        Assert.Equal([0.5f, 1f], position.Transitions);
    }
}
