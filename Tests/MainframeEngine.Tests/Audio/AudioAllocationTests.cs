using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine.Tests.Audio;

/// <summary>
/// The audio allocation gate: with sounds playing — positional and not, moving, panning, looping, streamed, paused and
/// resumed, voices finishing and restarting — a steady-state frame allocates nothing, on the game thread (scene tree
/// tick + <see cref="AudioServer.Process"/>) or on the audio thread (here the same thread, rendering the null device).
/// </summary>
[Collection(nameof(Scene.SerialResources))]
public sealed class AudioAllocationTests
{
    [Fact]
    public void SteadyStateFramesWithPlayingSoundsDoNotAllocate()
    {
        var tree = new SceneTree();
        using var server = AudioTestUtil.CreateServer(tree);
        var world = tree.World;
        var listener = world.Spawn(LocalTransform.Identity, new AudioListener());

        var loop = AudioTestUtil.Sine(220f, 1f);
        loop.Loop = true;
        var shortSound = AudioTestUtil.Sine(880f, 0.05f);
        var emitters = new Entity[8];
        for (var i = 0; i < emitters.Length; i++)
        {
            emitters[i] = world.Spawn(LocalTransform.Identity, new AudioEmitter3D(ResourceHandle.Of(loop))
            {
                Bus = "SFX",
                UnitSize = 1f,
                MaxDistance = 50f,
                LowPassAtMaxDistance = i % 2 == 0 ? 800f : 0f,
                DopplerTracking = i % 3 == 0,
                AttenuationModel = (AttenuationModel)(1 + i % 5),
            });
        }

        var stream = new AudioStream { File = AudioTestUtil.Asset("stereo440_660.ogg"), LoadMode = AudioLoadMode.Stream, Loop = true };
        world.Spawn(new AudioEmitter(ResourceHandle.Of(stream)) { Bus = "Music" });
        var ui = world.Spawn(new AudioEmitter(ResourceHandle.Of(shortSound)) { Bus = "UI", PlaysWhilePaused = true, Playing = false });
        var hud = world.Spawn(new LocalTransform2D(Vector2.Zero), new AudioEmitter2D(ResourceHandle.Of(loop)) { Bus = "UI" });

        var finished = 0;
        var buffer = new float[800 * 2];

        void Frame(int i)
        {
            for (var e = 0; e < emitters.Length; e++)
            {
                var angle = i * 0.05f + e;
                world.Get<LocalTransform>(emitters[e]).Translation = new Vector3(MathF.Cos(angle) * (5 + e), 0, MathF.Sin(angle) * (5 + e));
            }

            world.Get<LocalTransform>(listener).Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, i * MathF.PI / 180f);
            world.Get<LocalTransform2D>(hud).Translation = new Vector2(MathF.Sin(i * 0.1f) * 500f, 0);
            if (i % 20 == 0)
            {
                ref var click = ref world.Get<AudioEmitter>(ui);
                finished += click.Playing ? 0 : 1;
                click.Play(); // it ends and starts again all the time
            }

            if (i % 50 == 0)
                server.PlayOneShot(shortSound, bus: "SFX", position: new Vector3(1, 0, 0));
            if (i % 90 == 0)
                tree.Paused = !tree.Paused; // pause transitions
            server.GetBus("SFX")!.VolumeDb = -(i % 12); // bus fader changes
            tree.Tick(AudioTestUtil.Frame);
            server.RenderNullDevice(800, buffer); // ≈ one 60 Hz frame of audio
        }

        for (var i = 0; i < 240; i++) // warm-up: JIT, handle lists, pools, stream ring, ArrayPool buckets
        {
            Frame(i);
            if (i % 10 == 0)
                Thread.Sleep(1); // let the streaming thread start and fill
        }

        var next      = 240;
        var allocated = AllocationGate.SmallestWindow(() =>
        {
            for (var end = next + 300; next < end; next++)
                Frame(next);
        });

        Assert.Equal(0, allocated);
        Assert.True(finished > 5);
        Assert.True(server.Stats.ActiveVoices >= 10);
        Assert.False(server.Stats.Faulted);
        tree.Shutdown();
    }
}
