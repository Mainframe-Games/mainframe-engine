using System.Numerics;
using MainframeEngine.Ecs;
using MainframeEngine.Networking;

namespace MainframeEngine.Tests.Networking;

/// <summary>The ring of samples, the blends, and client-side interpolation end to end.</summary>
public sealed class InterpolationTests
{
    /// <summary>A ring with a span of its own.</summary>
    private sealed class Samples
    {
        public const int Capacity = 32;

        private readonly InterpolationSample<float>[] _samples = new InterpolationSample<float>[Capacity];
        private InterpolationRing _ring;

        public int Count => _ring.Count;

        public uint NewestTick => _ring.NewestTick<float>(_samples);

        public void Push(uint tick, float value, uint previousTick) => _ring.Push(_samples, tick, in value, previousTick);

        public bool Sample(in InterpolationTime time, out float from, out float to, out float t) => _ring.Sample(_samples, in time, out from, out to, out t);
    }

    private static InterpolationTime At(double renderTick, uint latest, double maxExtrapolation = 0) => new(renderTick, latest, maxExtrapolation);

    private static float Sample(Samples buffer, in InterpolationTime time)
    {
        Assert.True(buffer.Sample(in time, out var from, out var to, out var t));
        return NetLerp.Lerp(from, to, t);
    }

    [Fact]
    public void BlendsBetweenTheBracketingSamples()
    {
        var buffer = new Samples();
        Assert.False(buffer.Sample(At(1, 1), out _, out _, out _));

        buffer.Push(10, 0f, 10);
        Assert.Equal(0f, Sample(buffer, At(12, 10)));
        buffer.Push(11, 10f, 10);
        buffer.Push(12, 30f, 11);

        Assert.Equal(0f, Sample(buffer, At(5, 12)));     // before the oldest: the oldest
        Assert.Equal(5f, Sample(buffer, At(10.5, 12)));
        Assert.Equal(10f, Sample(buffer, At(11, 12)));
        Assert.Equal(20f, Sample(buffer, At(11.5, 12)));
        Assert.Equal(3, buffer.Count);
        Assert.Equal(12u, buffer.NewestTick);
    }

    [Fact]
    public void AMemberThatWasStillHoldsUntilThePreviousSnapshot()
    {
        // Still at 0 from tick 10; the next change arrives with the snapshot of tick 20 (previous snapshot: 19).
        var buffer = new Samples();
        buffer.Push(10, 0f, 10);
        buffer.Push(20, 10f, 19);
        Assert.Equal(3, buffer.Count);                    // a hold sample at 19
        Assert.Equal(0f, Sample(buffer, At(15, 20)));     // not 5: it had not started moving
        Assert.Equal(5f, Sample(buffer, At(19.5, 20)));
    }

    [Fact]
    public void ExtrapolatesLateDataButOnlyAsFarAsTheClamp()
    {
        var buffer = new Samples();
        buffer.Push(10, 0f, 10);
        buffer.Push(11, 1f, 10);

        Assert.Equal(2f, Sample(buffer, At(12, 11, maxExtrapolation: 3)));
        Assert.Equal(3f, Sample(buffer, At(15, 11, maxExtrapolation: 2))); // clamped at 2 ticks past the newest
        Assert.Equal(1f, Sample(buffer, At(15, 11, maxExtrapolation: 0)));

        // A newer snapshot came without this member: it is known to be still, so it holds.
        Assert.Equal(1f, Sample(buffer, At(15, 14, maxExtrapolation: 3)));
    }

    [Fact]
    public void KeepsTheNewestSamplesAndIgnoresOldOnes()
    {
        var buffer = new Samples();
        for (uint tick = 1; tick <= 40; tick++)
            buffer.Push(tick, tick, tick - 1);
        Assert.Equal(Samples.Capacity, buffer.Count);
        Assert.Equal(9f, Sample(buffer, At(0, 40))); // the oldest kept

        buffer.Push(30, -1f, 29);                     // older than the newest: ignored
        buffer.Push(40, 400f, 39);                    // same tick: replaced
        Assert.Equal(400f, Sample(buffer, At(40, 40)));
        Assert.Equal(219.5f, Sample(buffer, At(39.5, 40)));
    }

    [Fact]
    public void BlendsEveryInterpolatableType()
    {
        Assert.Equal(5.0, NetLerp.Lerp(0.0, 10.0, 0.5f));
        Assert.Equal(new Vector2(1, 2), NetLerp.Lerp(Vector2.Zero, new Vector2(2, 4), 0.5f));
        Assert.Equal(new Vector3(3, 0, 0), NetLerp.Lerp(Vector3.Zero, Vector3.UnitX, 3f)); // unclamped
        Assert.Equal(new Vector4(1), NetLerp.Lerp(Vector4.Zero, new Vector4(2), 0.5f));

        var a = Quaternion.Identity;
        var b = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 18); // 10°
        AssertRotation(Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 36), NetLerp.Lerp(a, b, 0.5f));
        AssertRotation(Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 9), NetLerp.Lerp(a, b, 2f)); // extrapolated 20°
        AssertRotation(b, NetLerp.Lerp(b, b, 3f));
        AssertRotation(Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 9), NetLerp.Lerp(a, -b, 2f)); // shortest path
    }

    private static void AssertRotation(Quaternion expected, Quaternion actual)
    {
        var dot = MathF.Abs(Quaternion.Dot(Quaternion.Normalize(expected), Quaternion.Normalize(actual)));
        Assert.True(dot > 0.9999f, $"expected {expected}, got {actual} (|dot| {dot})");
    }

    [Fact]
    public void ClientsShowInterpolatedMotionDelayedByTheInterpolationDelay()
    {
        using var net = NetHarness.WithTanks();
        var client = net.Join();
        var tank = net.SpawnTank();
        net.Step(3);
        var copy = net.Copy(client, tank);
        var (server, world) = (net.ServerTree.World, client.Tree.World);

        // Server: constant velocity along X, recorded at every network tick.
        var samples = new SortedDictionary<uint, float>();
        var checkedFrames = 0;
        for (var frame = 0; frame < 240; frame++)
        {
            server.Get<LocalTransform>(tank).Translation.X += 0.05f;
            net.Step();
            samples.TryAdd(net.Server.Tick, X(server, tank)); // captured when the tick advanced

            var render = client.Api.RenderTick;
            if (frame < 30 || !TryInterpolate(samples, render, out var expected))
                continue;
            Assert.Equal(expected, X(world, copy), 3);
            Assert.True(X(world, copy) < X(server, tank), "the client shows the past");
            checkedFrames++;
        }

        Assert.True(checkedFrames > 150, $"only {checkedFrames} frames had a bracketing pair");
        // About InterpolationDelay (0.1 s = 3 ticks at 30 Hz = 6 frames of 0.05) behind.
        Assert.InRange(X(server, tank) - X(world, copy), 0.2f, 0.45f);
    }

    [Fact]
    public void WhatStandsStillDoesNotDriftAndMotionBeginsNoEarlierThanItDid()
    {
        using var net = NetHarness.WithTanks();
        var client = net.Join();
        var tank = net.SpawnTank(5);
        net.Step(3);
        var copy = net.Copy(client, tank);
        var (server, world) = (net.ServerTree.World, client.Tree.World);
        Assert.Equal(5, X(world, copy)); // what it is spawned with is there at once
        net.Step(60);
        Assert.Equal(5, X(world, copy));

        server.Get<LocalTransform>(tank).Translation.X = 6;
        net.Step(2);
        Assert.Equal(5, X(world, copy)); // still in the delayed past
        net.Step(30);
        Assert.Equal(6, X(world, copy));
    }

    private static float X(World world, Entity entity) => world.Read<LocalTransform>(entity).Translation.X;

    private static bool TryInterpolate(SortedDictionary<uint, float> samples, double tick, out float value)
    {
        uint? before = null, after = null;
        foreach (var key in samples.Keys)
        {
            if (key <= tick)
                before = key;
            if (key >= tick)
            {
                after = key;
                break;
            }
        }

        value = 0;
        if (before is null || after is null)
            return false;
        if (before == after)
        {
            value = samples[before.Value];
            return true;
        }

        var t = (float)((tick - before.Value) / (after.Value - before.Value));
        value = samples[before.Value] + (samples[after.Value] - samples[before.Value]) * t;
        return true;
    }
}
