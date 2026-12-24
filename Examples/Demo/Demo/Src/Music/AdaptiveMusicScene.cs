using System.Numerics;
using MainframeEngine;
using MainframeEngine.Ecs;
using static Demo.EntityBuild;

namespace Demo;

/// <summary>
/// Adaptive music (docs/audio/adaptive-music.md): the Demo's adaptive song (<c>Assets/Music/adaptive_theme.mfsong</c>,
/// made in the editor's music mode and baked with <c>just bake-song</c> to <c>adaptive_theme.mfmusic</c> and its stems)
/// on a <see cref="MusicPlayer"/>. <c>intensity</c> fades the Perc and Lead layers in (the Lead's low-pass
/// opens with it), <c>area</c> moves Explore to Combat at the next bar and back with the Hit stinger;
/// <see cref="MusicPicture"/> draws the sections, the beats and the layers' gains, and <see cref="Soundtracks"/> has the controls.
/// </summary>
public static class AdaptiveMusicScene
{
    public const string MusicFile = "Assets/Music/adaptive_theme.mfmusic";

    public static EntityScene Build()
    {
        using var world = new World();
        var backdrop = new DemoShape { Size = new Vector2(1600, 900), Color = new Vector4(0.04f, 0.05f, 0.1f, 1), ColorBottom = new Vector4(0.1f, 0.04f, 0.12f, 1) };
        var ids = new Dictionary<string, Entity>
        {
            ["camera"] = world.Spawn(new LocalTransform2D(), new CameraView2D()),
            ["backdrop"] = world.Spawn(new LocalTransform2D(), Drawn(backdrop), new DrawOrder(0)),
            ["music"] = world.Spawn(
                new LocalTransform2D(),
                new MusicPlayer(ResourceHandle.Of(ResourceLoader.Load<AdaptiveMusic>(MusicFile))) { VolumeDb = -4f },
                new Soundtrack(),
                Drawn(new MusicPicture()),
                new DrawOrder(1)),
            ["panel"] = world.Spawn(Panel("Assets/AdaptiveMusic/panel.rml")),
        };
        return EntityScene.FromWorld(world, ids);
    }
}
