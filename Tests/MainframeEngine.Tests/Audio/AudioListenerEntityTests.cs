using System.Numerics;
using MainframeEngine.Audio;
using MainframeEngine.Ecs;

namespace MainframeEngine.Tests.Audio;

/// <summary>#377: an entity with an <see cref="AudioListener"/> is where 3D sound is heard, as a current <see cref="AudioListener3D"/> is.</summary>
[Collection(nameof(Scene.SerialResources))]
public sealed class AudioListenerEntityTests : IDisposable
{
    private readonly SceneTree _tree = new();
    private readonly AudioServer _server;

    public AudioListenerEntityTests() => _server = AudioTestUtil.CreateServer(_tree);

    public void Dispose()
    {
        _tree.Shutdown();
        _server.Dispose();
    }

    private World World => _tree.World;

    private Vector3 Heard()
    {
        _tree.Tick(AudioTestUtil.Frame);
        return _server.Listener3D.Origin;
    }

    [Fact]
    public void TheSidesAreItsOwn()
    {
        _tree.Root.AddChild(new Camera3D { Position = new Vector3(0, 50, 0) });
        var ear = World.Spawn(new LocalTransform(new Vector3(100, 0, 0)), new AudioListener());
        World.Spawn(new LocalTransform(new Vector3(105, 0, 0)), new AudioEmitter3D(ResourceHandle.Of(AudioTestUtil.Constant(0.5f, 10f))) { UnitSize = 1f });
        var output = AudioTestUtil.Render(_server, 2048, _tree);
        Assert.Equal(0f, output[2000], 3);
        Assert.Equal(0.1f, output[2001], 3);

        World.Get<LocalTransform>(ear).Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI);
        output = AudioTestUtil.Render(_server, 4800, _tree);
        Assert.Equal(0.1f, output[^2], 3);
        Assert.Equal(0f, output[^1], 3);
    }

    [Fact]
    public void TheHighestEnabledOneIsUsedThenTheCamera()
    {
        _tree.Root.AddChild(new Camera3D { Position = new Vector3(9, 0, 0) });
        Assert.Equal(9f, Heard().X);
        var a = World.Spawn(new LocalTransform(new Vector3(1, 0, 0)), new AudioListener { Priority = 1 });
        Assert.Equal(1f, Heard().X);
        var b = World.Spawn(new LocalTransform(new Vector3(2, 0, 0)), new AudioListener { Priority = 1 });
        Assert.Equal(1f, Heard().X); // it was in use
        World.Get<AudioListener>(b).Priority = 2;
        Assert.Equal(2f, Heard().X);
        World.Get<AudioListener>(b).Enabled = false;
        Assert.Equal(1f, Heard().X);
        World.Despawn(a);
        Assert.Equal(9f, Heard().X);

        var node = new AudioListener3D { Current = true, Position = new Vector3(5, 0, 0) };
        _tree.Root.AddChild(node);
        World.Get<AudioListener>(b).Enabled = true;
        Assert.Equal(5f, Heard().X); // a node's comes first
        node.Current = false;
        Assert.Equal(2f, Heard().X);
    }
}
