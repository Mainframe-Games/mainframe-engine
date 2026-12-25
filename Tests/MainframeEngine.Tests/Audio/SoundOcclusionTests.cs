using System.Numerics;
using MainframeEngine.Audio;
using MainframeEngine.Ecs;
using MainframeEngine.Tests.Physics;

namespace MainframeEngine.Tests.Audio;

/// <summary>#403: what is in the way of a sound muffles it (docs/audio/audio.md#sounds-behind-walls).</summary>
[Collection(nameof(Scene.SerialResources))]
public sealed class SoundOcclusionTests : IDisposable
{
    private const uint Walls = 1u << 4;
    private const float Open = 0.1f; // of the sound in these tests, 10 m from the listener in the middle

    private static readonly Vector3 Place = new(0, 0, -10);

    private readonly PhysicsHarness3D _h = new();
    private readonly AudioServer _server;

    public SoundOcclusionTests()
    {
        _server = AudioTestUtil.CreateServer(_h.Tree);
        _server.OccluderLayers = Walls;
        _server.AroundCorners = false; // AroundCornersTests has that
    }

    public void Dispose()
    {
        _h.Dispose();
    }

    private float[] Frames(int count)
    {
        var all = new List<float>();
        for (var i = 0; i < count; i++)
            all.AddRange(AudioTestUtil.Render(_server, 800, _h.Tree));
        return [.. all];
    }

    private float Level(int frames = 30) => Frames(frames)[^1];

    private Entity Wall(Vector3 at, Vector3 size, uint layer = Walls) =>
        _h.World.Spawn(new LocalTransform(at), new Body3D(BodyMode.Static) { Layer = layer }, new Collider3D(new BoxShape3D { Size = size }));

    private Entity Sound(AudioStream? sound = null) =>
        _h.World.Spawn(new LocalTransform(Place), new AudioEmitter3D(ResourceHandle.Of(sound ?? AudioTestUtil.Constant(Open, 5f))) { Loop = true });

    private static float Db(float db) => Open * MathF.Pow(10f, db / 20f);

    [Fact]
    public void AWallMufflesByItsMaterial()
    {
        var wall = Wall(new Vector3(0, 0, -5), new Vector3(20, 20, 0.5f));
        Frames(1);
        var sound = Sound();
        Assert.Equal(Db(-15f), Level(1), 3); // from its first sample on
        Assert.Equal(3, _server.Stats.OcclusionRays);

        _h.World.Add(wall, new SoundTransmission(-6f, 4000f));
        Assert.Equal(Db(-6f), Level(), 4);
        _h.World.Get<AudioEmitter3D>(sound).ThroughWalls = true;
        Assert.Equal(Open, Level(), 4);
        _h.World.Get<AudioEmitter3D>(sound).ThroughWalls = false;
        _h.World.Despawn(wall);
        Assert.Equal(Open, Level(), 4);

        Wall(new Vector3(0, 0, -5), new Vector3(20, 20, 0.5f), layer: 1); // nothing that keeps sounds out
        Assert.Equal(Open, Level(), 4);
    }

    [Fact]
    public void ItLosesItsHighs()
    {
        Sound(AudioTestUtil.Sine(6000f, 1f));
        var open = AudioTestUtil.Rms(Frames(20).AsSpan(^3200), 0);
        Wall(new Vector3(0, 0, -5), new Vector3(20, 20, 0.5f));
        var muffled = AudioTestUtil.Rms(Frames(30).AsSpan(^3200), 0);
        Assert.InRange(muffled / open, 0.02f, 0.1f); // -15 dB alone is 0.18
    }

    [Fact]
    public void BesideAnEdgeItIsHeardInPart()
    {
        // The middle ray and the left one end at the wall.
        Wall(new Vector3(-9.8f, 0, -9), new Vector3(20, 20, 0.2f));
        Sound();
        Assert.Equal(Db(-10f), Level(), 4);
    }

    [Fact]
    public void AChangeIsNotAbrupt()
    {
        var sound = Sound();
        Frames(20);
        Wall(new Vector3(0, 0, -5), new Vector3(20, 20, 0.5f));
        var output = Frames(30);
        var largest = 0f;
        for (var i = 2; i < output.Length; i++)
            largest = Math.Max(largest, Math.Abs(output[i] - output[i - 2]));
        Assert.InRange(output[^1], Db(-15.1f), Db(-14.9f));
        Assert.True(largest < 0.0002f, $"a step of {largest}");
        Assert.True(output[9600] > Db(-15f) * 1.1f, "it takes more than 0.1 s");
        Assert.True(_h.World.Read<AudioEmitter3D>(sound).Playing);
    }

    [Fact]
    public void ItsOwnBodyIsNotInTheWay()
    {
        var crate = _h.World.Spawn(new LocalTransform(Place), new Body3D(BodyMode.Static) { Layer = Walls }, new Collider3D(new BoxShape3D { Size = new Vector3(2f) }));
        _h.World.Spawn(new LocalTransform(Vector3.Zero), new Parent(crate), new AudioEmitter3D(ResourceHandle.Of(AudioTestUtil.Constant(Open, 5f))) { Loop = true });
        Assert.Equal(Open, Level(), 4);
    }

    [Fact]
    public void AOneShotIsMuffledAsItStarts()
    {
        Wall(new Vector3(0, 0, -5), new Vector3(20, 20, 0.5f));
        Frames(2);
        _server.PlayOneShot(AudioTestUtil.Constant(Open, 5f), position: Place);
        Assert.Equal(Db(-15f) / 10f, Level(), 4); // its unit size is 1 m
    }

    [Fact]
    public void WhatAWallHidesGivesItsVoiceBackAndIsFoundAgain()
    {
        var wall = Wall(new Vector3(0, 0, -5), new Vector3(20, 20, 0.5f));
        _h.World.Add(wall, new SoundTransmission(-80f, 1500f));
        Sound();
        Frames(30);
        Assert.Equal((0, 1), (_server.Stats.ActiveVoices, _server.Stats.VirtualVoices));
        _h.World.Despawn(wall);
        Assert.Equal(Open, Level(), 4);
    }

    [Fact]
    public void ManyShareTheRaysAndAllocateNothing()
    {
        Wall(new Vector3(0, 0, -5), new Vector3(20, 20, 0.5f));
        var sound = ResourceHandle.Of(AudioTestUtil.Sine(200f, 1f, 0.001f));
        for (var i = 0; i < 300; i++)
            _h.World.Spawn(new LocalTransform(new Vector3(i % 20 - 10, 0, -10 - i / 20)), new AudioEmitter3D(sound) { Loop = true });
        Frames(60);
        var buffer = new float[1600];
        var most = 0;
        void Window()
        {
            for (var i = 0; i < 60; i++)
            {
                _h.Tree.Tick(AudioTestUtil.Frame);
                _server.RenderNullDevice(800, buffer);
                most = Math.Max(most, _server.Stats.OcclusionRays);
            }
        }

        Window();
        Assert.Equal(0, AllocationGate.SmallestWindow(Window));
        Assert.InRange(most, 33, 96);
    }
}
