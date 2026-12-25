using MainframeEngine;
using MainframeEngine.Ecs;

namespace Demo.Tests;

[Collection(nameof(SerialRmlUi))]
public sealed class Audio3DSceneTests() : SceneTest("audio_3d")
{
    [Fact]
    public void TheEmitterLoopsAStreamedSoundOnTheSfxBusWithInverseAttenuation()
    {
        var emitter = Read<AudioEmitter3D>("speaker");
        Assert.Equal((AttenuationModel.Inverse, "SFX", true), (emitter.AttenuationModel, emitter.Bus.Value, emitter.Loop));
        Assert.Equal((AudioLoadMode.Stream, "Assets/Audio/ambient_hum.ogg"), (emitter.Stream.Value!.LoadMode, emitter.Stream.Value.File));
        Assert.True(Read<AudioListener>("listener").Enabled);
    }

    [Fact]
    public void TheSpeakerStaysOnItsCircleAndMoves()
    {
        var start = Read<LocalTransform>("speaker").Translation;
        for (var i = 0; i < 30; i++)
        {
            Tick();
            var p = Read<LocalTransform>("speaker").Translation;
            Assert.Equal(6f, MathF.Sqrt(p.X * p.X + p.Z * p.Z), 3);
            Assert.Equal(start.Y, p.Y);
        }

        Assert.NotEqual(start, Read<LocalTransform>("speaker").Translation);
        Assert.True(Tree.Root.DebugLines.LineCount > 0, "the rings");
    }

    [Fact]
    public void TheControlsSetTheEmitter()
    {
        Panel.Set("model", (int)AttenuationModel.Linear);
        Panel.Set("lowpass", false);
        Panel.Set("doppler", false);
        Panel.Set("speed", 0f);
        Tick();
        var (emitter, place) = (Read<AudioEmitter3D>("speaker"), Read<LocalTransform>("speaker"));
        Assert.Equal((AttenuationModel.Linear, 0f, false), (emitter.AttenuationModel, emitter.LowPassAtMaxDistance, emitter.DopplerTracking));
        Tick(5);
        Assert.Equal(place.Translation, Read<LocalTransform>("speaker").Translation);
    }

    [Fact]
    public void TheWallIsOnALayerThatKeepsSoundsOut()
    {
        var walls = ProjectSettings.Load(Path.Combine(AppContext.BaseDirectory, "project.mfproj")).Audio.OccluderLayers;
        Assert.NotEqual(0u, Read<Body3D>("wall").Layer & walls);
    }
}
