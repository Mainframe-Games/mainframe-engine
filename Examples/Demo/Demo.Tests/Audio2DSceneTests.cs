using System.Numerics;
using MainframeEngine;
using MainframeEngine.Ecs;
using Silk.NET.Input;

namespace Demo.Tests;

[Collection(nameof(SerialRmlUi))]
public sealed class Audio2DSceneTests() : SceneTest("audio_2d", static servers => servers.Register(AudioServer.Create(new AudioOptions { Device = AudioDeviceMode.NullManual, BusLayoutPath = null }, null)))
{
    private AudioServer Audio => Servers.Get<AudioServer>()!;

    [Fact]
    public void TheEmitterLoopsAStreamedSoundOnTheSfxBus()
    {
        var emitter = Read<AudioEmitter2D>("emitter");
        Assert.Equal("SFX", emitter.Bus.Value);
        Assert.Equal(AudioLoadMode.Stream, emitter.Stream.Value!.LoadMode);
        Assert.True(emitter.Stream.Value.Loop);
        Assert.True(emitter.Playing);
    }

    [Fact]
    public void TheEmitterCrossesTheListenerWithinItsHalfWidth()
    {
        float min = 0f, max = 0f;
        for (var i = 0; i < 60 * 3; i++)
        {
            Tick();
            var at = Read<LocalTransform2D>("emitter").Translation;
            min = MathF.Min(min, at.X);
            max = MathF.Max(max, at.X);
            Assert.Equal(-140f, at.Y);
        }

        var width = Read<Sweeping>("emitter").HalfWidth;
        Assert.InRange(min, -width, -width * 0.9f);
        Assert.InRange(max, width * 0.9f, width);
    }

    [Fact]
    public void AClickPlaysABlipWhereItIsAndLeavesARingThatFades()
    {
        Click(new Vector2(740, 460));
        var rings = World.Query<FadingRing, AudioEmitter2D, LocalTransform2D>();
        Assert.Equal(1, rings.EntityCount);
        foreach (var chunk in rings)
        {
            Assert.Equal(new Vector2(100, 100), chunk.ReadColumn<LocalTransform2D>()[0].Translation); // from the middle of the screen
            var blip = chunk.ReadColumn<AudioEmitter2D>()[0];
            Assert.Equal("Assets/Audio/click_blip.ogg", blip.Stream.Value!.File);
            Assert.Equal(0.1f, blip.Stream.Value.PitchRandomness);
            Assert.True(blip.Stream.Value.Preload(), blip.Stream.Value.LoadError); // the recording decodes
        }

        Tick(70);
        Assert.Equal(0, rings.EntityCount);
    }

    [Fact]
    public void TheFadersMoveTheBusesUntilTheSceneIsLeft()
    {
        var before = (Audio.Master.VolumeDb, Audio.GetBus("SFX")!.VolumeDb, Audio.GetBus("Music")!.VolumeDb);
        Panel.Set("master", -40f);
        Panel.Set("sfx", -41f);
        Panel.Set("music", -42f);
        Tick();
        Assert.Equal((-40f, -41f, -42f), (Audio.Master.VolumeDb, Audio.GetBus("SFX")!.VolumeDb, Audio.GetBus("Music")!.VolumeDb));

        Tree.Show(DemoScenes.ById("audio_3d")!);
        Tick(2);
        Assert.Equal(before, (Audio.Master.VolumeDb, Audio.GetBus("SFX")!.VolumeDb, Audio.GetBus("Music")!.VolumeDb));
    }
}
