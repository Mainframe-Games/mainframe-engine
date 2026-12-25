using System.Numerics;
using MainframeEngine.Ecs;
using MainframeEngine.Tests.Physics;

namespace MainframeEngine.Tests.Audio;

/// <summary>#404: a sound behind a wall is heard from the doorway that it comes through (docs/audio/audio.md#sounds-around-corners).</summary>
[Collection(nameof(Scene.SerialResources))]
public sealed class AroundCornersTests : IDisposable
{
    private const uint Walls = 1u << 4;

    private readonly PhysicsHarness3D _h = new();
    private readonly AudioServer _server;
    private readonly float[] _buffer = new float[1600];

    private readonly Entity _door;

    // Two rooms, one 5 m ahead of the other, in a closed building. The doorway between them is 1.2 m wide, 6 m to the right.
    public AroundCornersTests()
    {
        _server = AudioTestUtil.CreateServer(_h.Tree);
        _server.OccluderLayers = Walls;
        Wall(new Vector3(0, -1.75f, -5), new Vector3(30, 0.5f, 30));
        Wall(new Vector3(0, 1.75f, -5), new Vector3(30, 0.5f, 30));
        Wall(new Vector3(-15, 0, -5), new Vector3(0.5f, 3, 30));
        Wall(new Vector3(15, 0, -5), new Vector3(0.5f, 3, 30));
        Wall(new Vector3(0, 0, -20), new Vector3(30, 3, 0.5f));
        Wall(new Vector3(0, 0, 10), new Vector3(30, 3, 0.5f));
        Wall(new Vector3(-4.8f, 0, -5), new Vector3(20.4f, 3, 0.3f)); // to x = 5.4
        Wall(new Vector3(10.8f, 0, -5), new Vector3(8.4f, 3, 0.3f)); // from 6.6
        _door = _h.World.Spawn(new LocalTransform(new Vector3(7.3f, 0, -5)), new Body3D(BodyMode.Kinematic) { Layer = Walls }, new Collider3D(new BoxShape3D { Size = new Vector3(1.2f, 3, 0.2f) }), new BodyVelocity3D());
    }

    public void Dispose() => _h.Dispose();

    private Entity Wall(Vector3 at, Vector3 size) =>
        _h.World.Spawn(new LocalTransform(at), new Body3D(BodyMode.Static) { Layer = Walls }, new Collider3D(new BoxShape3D { Size = size }));

    private Entity Sound(Vector3 place) =>
        _h.World.Spawn(new LocalTransform(place), new AudioEmitter3D(ResourceHandle.Of(AudioTestUtil.Constant(0.5f, 5f))) { Loop = true });

    private void Frame()
    {
        _h.Tree.Tick(AudioTestUtil.Frame);
        _server.RenderNullDevice(800, _buffer);
    }

    // Once it is steady, in dB below what it is without walls: 10 m are within the unit size.
    private (float Left, float Right) Heard()
    {
        for (var i = 0; i < 90; i++)
            Frame();
        return (AudioMath.LinearToDb(_buffer[^2] / 0.5f), AudioMath.LinearToDb(_buffer[^1] / 0.5f));
    }

    [Theory]
    [InlineData(0f)]
    [InlineData(-1.5f)] // on the floor
    [InlineData(1.5f)] // on the ceiling
    public void ItComesFromTheDoorway(float height)
    {
        Sound(new Vector3(0, height, -10));
        var open = Heard();
        Assert.InRange(open.Right, -14f, -6f); // 16 m instead of 10 is -4 dB, and the turn of 100° another -9 at most
        Assert.True(open.Right > open.Left + 6f, $"It is not on the right: {open}");

        _h.World.Get<LocalTransform>(_door).Translation = new Vector3(6, 0, -5); // shut
        var shut = Heard();
        Assert.InRange(shut.Right, -16f, -14f);
        Assert.Equal(shut.Left, shut.Right, 0.1f);
    }

    [Fact]
    public void InSightItIsWhereItIs()
    {
        Sound(new Vector3(0, 0, 8));
        var heard = Heard();
        Assert.Equal(0f, heard.Left, 0.1f);
        Assert.Equal(0f, heard.Right, 0.1f);
    }

    [Fact]
    public void ItCanBeTurnedOff()
    {
        _server.AroundCorners = false;
        Sound(new Vector3(0, 0, -10));
        var heard = Heard();
        Assert.Equal(-15f, heard.Left, 0.5f);
        Assert.Equal(heard.Left, heard.Right, 0.1f);
        _server.AroundCorners = true;
        heard = Heard();
        Assert.True(heard.Right > heard.Left + 6f);
    }

    [Fact]
    public void OneShotsComeAroundCornersToo()
    {
        var first = Sound(new Vector3(0, 0, -10)); // has the ways worked out
        Heard();
        _h.World.Despawn(first);
        Heard();
        _server.PlayOneShot(AudioTestUtil.Constant(0.5f, 30f), position: new Vector3(0, 0, -10));
        var heard = Heard();
        Assert.True(heard.Right > heard.Left + 6f, $"{heard}");
    }

    [Fact]
    public void ItDoesNotAllocate()
    {
        for (var i = 0; i < 20; i++)
            Sound(new Vector3(i - 10, 0, -10));
        var ear = _h.World.Spawn(new LocalTransform(Vector3.Zero), new AudioListener());
        Heard();
        var at = 0f;
        Assert.Equal(0, AllocationGate.SmallestWindow(() =>
        {
            for (var i = 0; i < 30; i++)
            {
                at += 0.02f;
                _h.World.Get<LocalTransform>(ear).Translation = new Vector3(MathF.Sin(at) * 3f, 0, 0);
                Frame();
            }
        }));
    }
}
