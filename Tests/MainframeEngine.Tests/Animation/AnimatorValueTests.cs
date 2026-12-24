using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine.Tests.Animation;

/// <summary>Value, bezier, method and audio tracks on entities (docs/animation/entities.md#values): the same values as an <see cref="AnimationPlayer"/> sets.</summary>
public sealed class AnimatorValueTests : IDisposable
{
    private const float Delta = 1f / 60f;

    private static readonly GameTime Frame = new() { DeltaTime = Delta };

    private readonly SceneTree _tree = new(new ServerRegistry());
    private readonly AnimationLibrary _library = new();

    private World World => _tree.World;

    public void Dispose() => _tree.Shutdown();

    private static ValueTrack Value(string path, string property, int components, float[] times, params float[] values) =>
        new() { Path = path, Property = property, Components = components, Times = times, Values = values };

    private void Clip(string name, float length, AnimationLoopMode loop, params AnimationTrack[] tracks)
    {
        var clip = new MainframeEngine.Animation { Length = length, LoopMode = loop };
        foreach (var track in tracks)
            clip.AddTrack(track);
        _library.Add(name, clip);
    }

    private Entity Play(string clip) => World.Spawn(new Animator(ResourceHandle.Of(_library), clip));

    private void Tick(int frames = 1)
    {
        for (var i = 0; i < frames; i++)
            _tree.Tick(Frame);
    }

    private Entity Lamp(Entity animator, string path = "Lamp") =>
        World.Spawn(new LocalTransform(new Vector3(1f, 2f, 3f)), new OmniLightSource { Energy = 7f, Range = 9f }, new AnimationTarget(animator, path));

    /// <summary>Loops, a crossfade, one that interrupts it, and a switch: the light and the place of a lamp, value for value what the node's are.</summary>
    [Fact]
    public void ItSetsTheFieldsAsAnAnimationPlayerSetsProperties()
    {
        Clip("glow", 1f, AnimationLoopMode.Linear, Value("Lamp", "Energy", 1, [0f, 0.5f, 1f], 1f, 5f, 1f), Value("Lamp", "Color:y", 1, [0f, 1f], 0f, 1f),
            Value("Lamp", "Position", 3, [0f, 1f], 0f, 0f, 0f, 1f, 2f, 3f), Value("Lamp", "RotationDegrees:y", 1, [0f, 1f], 0f, 360f), Value("Lamp", "RotationDegrees:x", 1, [0f, 1f], 10f, 20f));
        Clip("dim", 1f, AnimationLoopMode.PingPong, new BezierTrack { Path = "Lamp", Property = "Energy", Times = [0f, 1f], Values = [0f, 3f], OutHandles = [new Vector2(0.3f, 0f)], InHandles = [default, new Vector2(-0.3f, 0f)] },
            Value("Lamp", "Range", 1, [0f, 1f], 2f, 4f));
        var light = new LampNode { Name = "Lamp", Energy = 7f, Range = 9f, Position = new Vector3(1f, 2f, 3f) };
        var root = new Node3D();
        root.AddChild(light);
        var player = new AnimationPlayer { CallbackModeProcess = AnimationCallbackMode.Manual };
        player.AddAnimationLibrary("", _library);
        root.AddChild(player);
        _tree.Root.AddChild(root);

        var animator = Play("");
        var lamp = Lamp(animator);
        (int Frame, string Clip, float Blend)[] plan = [(0, "glow", 0f), (40, "dim", 0.3f), (50, "glow", 0.4f), (120, "dim", 0f)];
        var next = 0;
        for (var frame = 0; frame < 200; frame++)
        {
            var starts = next < plan.Length && plan[next].Frame == frame;
            if (starts)
            {
                World.Get<Animator>(animator).Play(plan[next].Clip, plan[next].Blend);
                player.Play(plan[next].Clip, plan[next].Blend);
                next++;
            }

            player.Advance(starts ? 0f : Delta);
            Tick();
            var (source, place) = (World.Read<OmniLightSource>(lamp), World.Read<LocalTransform>(lamp));
            Assert.Equal(light.Energy, source.Energy, 1e-4f);
            Assert.Equal(light.Range, source.Range, 1e-4f);
            Assert.True(Vector3.Distance(light.Color, source.Color) < 1e-4f, $"frame {frame}: {light.Color} {source.Color}");
            Assert.True(Vector3.Distance(light.Position, place.Translation) < 1e-4f, $"frame {frame}: {light.Position} {place.Translation}");
            Assert.True(Math.Abs(Quaternion.Dot(light.Rotation, place.Rotation)) > 0.9999f, $"frame {frame}: {light.RotationDegrees}");
        }
    }

    [Fact]
    public void SwitchesFlipAtTheirKeysAndA2DPlaceTurnsInDegrees()
    {
        Clip("spin", 1f, AnimationLoopMode.None, Value("Fan", "RotationDegrees", 1, [0f, 1f], 0f, 180f), Value("Fan", "Sprite.Visible", 1, [0f, 0.5f], 1f, 0f),
            Value("Fan", "Sprite.Color:a", 1, [0f, 1f], 1f, 0f));
        var fan = World.Spawn(LocalTransform2D.Identity, new Sprite(), new Drawing(), new AnimationTarget(Play("spin"), "Fan"));
        Tick(16);
        Assert.Equal(MathF.PI / 4f, World.Read<LocalTransform2D>(fan).Rotation, 1e-3f);
        Assert.True(World.Read<Sprite>(fan).Visible);
        Assert.Equal(0.75f, World.Read<Sprite>(fan).Color.A, 1e-3f);
        Tick(16);
        Assert.False(World.Read<Sprite>(fan).Visible);
        Assert.True(World.Read<Drawing>(fan).Visible);
    }

    /// <summary>A track that cannot be played says why, and the others go on.</summary>
    [Fact]
    public void WhatCannotBeSetIsLeftOut()
    {
        var log = new MemoryLogSink { Levels = Log.Level.Warning };
        Log.AddSink(log);
        try
        {
            Clip("odd", 1f, AnimationLoopMode.None, Value("Fan", "Color", 4, [0f], 1f, 1f, 1f, 1f), Value("Fan", "Fuel", 1, [0f], 1f), Value("Fan", "Offset", 1, [0f], 1f),
                Value("Fan", "Sprite.Texture", 1, [0f], 1f), Value("Fan", "Sprite.Offset", 2, [0f], 3f, 4f), new AudioTrack { Path = "Fan", Times = [0f], Streams = [null] });
            var fan = World.Spawn(new Sprite(), new CanvasLight(), new AnimationTarget(Play("odd"), "Fan"));
            Tick();
            Assert.Equal(new Vector2(3f, 4f), World.Read<Sprite>(fan).Offset);
            var said = log.Snapshot().Where(static entry => entry.Category == "Animator").Select(static entry => entry.Message).ToList();
            Assert.Equal(5, said.Count);
            Assert.Contains(said, static message => message.Contains("CanvasLight.Color, Sprite.Color", StringComparison.Ordinal));
            Assert.Contains(said, static message => message.Contains("no component with this field", StringComparison.Ordinal));
            Assert.Contains(said, static message => message.Contains("cannot be animated", StringComparison.Ordinal));
            Assert.Contains(said, static message => message.Contains("no AudioEmitter", StringComparison.Ordinal));
        }
        finally
        {
            Log.RemoveSink(log);
        }
    }

    [Fact]
    public void MethodKeysAreEventsAndAudioKeysPlayTheEmitter()
    {
        var chime = new AudioStream();
        Clip("open", 1f, AnimationLoopMode.None, new MethodTrack { Path = "Door", Times = [0.1f, 0.2f], Methods = ["Unlock", "Creak"], Arguments = ["[]", "[3]"] },
            new AudioTrack { Path = "Door", Times = [0.3f], Streams = [chime], StartOffsets = [0.25f] });
        var animator = Play("open");
        var door = World.Spawn(new LocalTransform(Vector3.Zero), new AudioEmitter3D { Playing = false }, new AnimationTarget(animator, "Door"));
        using var events = World.ReadEvents<ClipEvent>();
        Tick(17);
        Assert.Equal([("Unlock", door, "[]"), ("Creak", door, "[3]")], events.Read().ToArray().Select(static e => (e.Name.Value, e.Target, e.Arguments.Value)));
        Assert.False(World.Read<AudioEmitter3D>(door).Playing);
        World.Get<Animator>(animator).Speed = 1f;
        Tick(3);
        var emitter = World.Read<AudioEmitter3D>(door);
        Assert.Same(chime, emitter.Stream.Value);
        Assert.Equal((true, 0.25f), (emitter.Playing, emitter.From));
    }

    /// <summary>A clip writes only the places that its tracks move, so others may move the rest, and it ends well when a target goes.</summary>
    [Fact]
    public void OnlyWhatAClipMovesIsItsOwn()
    {
        Clip("lid", 1f, AnimationLoopMode.Linear, new Position3DTrack { Path = "Lid", Times = [0f, 1f], Values = [Vector3.Zero, Vector3.UnitY] });
        Clip("glow", 1f, AnimationLoopMode.Linear, Value("Lamp", "Energy", 1, [0f, 1f], 1f, 5f), new Position3DTrack { Path = "Knob", Times = [0f], Values = [Vector3.Zero] });
        var animator = Play("lid");
        var lid = World.Spawn(new LocalTransform(Vector3.Zero), new AnimationTarget(animator, "Lid"));
        World.Spawn(new LocalTransform(Vector3.Zero), new AnimationTarget(animator, "Knob"));
        var lamp = Lamp(animator);
        Tick(5);
        World.Get<LocalTransform>(lamp).Translation = new Vector3(8f);
        World.Get<Animator>(animator).Play("glow");
        Tick();
        World.Get<LocalTransform>(lid).Translation = new Vector3(6f);
        Tick(5);
        Assert.Equal(new Vector3(8f), World.Read<LocalTransform>(lamp).Translation);
        Assert.Equal(new Vector3(6f), World.Read<LocalTransform>(lid).Translation);
        World.Remove<OmniLightSource>(lamp);
        Tick();
        World.Despawn(lamp);
        Tick(2);
    }

    /// <summary>Hundreds of lamps in several chunks, on workers: a field that stays the same is not stamped as written, and nothing is allocated.</summary>
    [Fact]
    public void ManyAllocateNothing()
    {
        Clip("glow", 1f, AnimationLoopMode.Linear, Value("Lamp", "Energy", 1, [0f, 1f], 1f, 5f), Value("Lamp", "RotationDegrees:y", 1, [0f, 1f], 0f, 360f));
        Clip("still", 1f, AnimationLoopMode.Linear, Value("Lamp", "Energy", 1, [0f, 1f], 2f, 2f));
        using var world = new World();
        using var jobs = new JobScheduler(3, "Animator values test");
        var animators = new Animators(world);
        var all = new Entity[300];
        for (var i = 0; i < all.Length; i++)
        {
            all[i] = world.Spawn(new Animator(ResourceHandle.Of(_library), "glow"));
            world.Spawn(new LocalTransform(Vector3.Zero), new OmniLightSource(), new AnimationTarget(all[i], "Lamp"));
        }

        var frame = 0;
        void Step()
        {
            if (frame++ % 20 == 0)
                foreach (var entity in all)
                    world.Get<Animator>(entity).Play(frame % 40 == 1 ? "glow" : "still", 0.1f);
            animators.Advance(Delta, fixedStep: false, jobs);
        }

        for (var i = 0; i < 100; i++)
            Step();
        Assert.Equal(0, AllocationGate.SmallestWindow(() =>
        {
            for (var i = 0; i < 80; i++)
                Step();
        }));
        for (var i = 0; i < 40; i++)
            Step(); // to the end of a "still"
        while (frame % 40 != 39)
            Step();
        var since = world.ChangeTick;
        world.AdvanceChangeTick();
        animators.Advance(Delta, fixedStep: false, jobs);
        foreach (var chunk in world.Query<OmniLightSource>())
            Assert.False(chunk.HasChanged<OmniLightSource>(since));
    }
}

/// <summary>A node with the values of a lamp, for an <see cref="AnimationPlayer"/> to set.</summary>
public sealed partial class LampNode : Node3D
{
    [Export] public float Energy { get; set; } = 1f;
    [Export] public float Range { get; set; } = 5f;
    [Export] public Vector3 Color { get; set; } = Vector3.One;
}
