using MainframeEngine;
using MainframeEngine.Ecs;

namespace Demo.Tests;

[Collection(nameof(SerialRmlUi))]
public sealed class ParticlesSceneTests() : SceneTest("particles")
{
    private ParticleEffect3D Effect(string id) => Read<ParticleEmitter3D>(id).Effect.Value!;

    [Fact]
    public void TheCampfireAndTheRainHaveTheirLooks()
    {
        var flames = Assert.IsType<StandardMaterial3D>(Effect("flames").MaterialOverride);
        Assert.Equal(StandardMaterial3D.BlendModeEnum.Add, flames.BlendMode);
        Assert.True(flames.VertexColorUseAsAlbedo);
        Assert.NotNull(flames.AlbedoTexture);
        Assert.True(Effect("flames").ProcessMaterial!.Color.X > 1f, "HDR flames, for the glow");

        var smoke = Assert.IsType<StandardMaterial3D>(Effect("smoke").MaterialOverride);
        Assert.Equal((AlphaMode.Blend, ShadingMode.BlinnPhong), (smoke.Transparency, smoke.ShadingMode)); // lit by the fire
        Assert.Equal(GpuParticles3D.DrawOrderEnum.ViewDepth, Effect("smoke").DrawOrder);
        Assert.True(Effect("rain").ProcessMaterial!.ParticleFlagAlignY);
        Assert.Equal(BillboardMode.Particles, Assert.IsType<StandardMaterial3D>(Effect("rain").MaterialOverride).BillboardMode);
    }

    [Fact]
    public void TheSlidersSetTheWindAndTheFire()
    {
        Assert.Equal((0.4f, 0.5f), (Read<GranularParams>("wind").First.Value, Read<GranularParams>("fire").First.Value));
        Panel.Set("wind", 1f);
        Panel.Set("fire", 0.1f);
        Tick();
        Assert.Equal((1f, 0.1f), (Read<GranularParams>("wind").First.Value, Read<GranularParams>("fire").First.Value));
        foreach (var sound in (ReadOnlySpan<AudioStream>)[Read<AudioEmitter>("wind").Stream.Value!, Read<AudioEmitter3D>("fire").Stream.Value!])
            Assert.True(Assert.IsType<GranularSound>(sound).Preload(), sound.LoadError);
    }

    [Fact]
    public void ThePanelTogglesTheRainAndTheGlowAndFiresTheSparks()
    {
        var post = World.Resource<SceneEnvironment>().PostProcess!;
        Assert.True(Read<ParticleEmitter3D>("rain").Emitting && post.GlowEnabled);
        Panel.Set("rain", false);
        Panel.Set("glow", false);
        Tick();
        Assert.False(Read<ParticleEmitter3D>("rain").Emitting || post.GlowEnabled);

        Assert.True(Effect("sparks").OneShot);
        Assert.False(Read<ParticleEmitter3D>("sparks").Emitting);
        Press("burst");
        Assert.True(Read<ParticleEmitter3D>("sparks").Emitting);
    }
}
