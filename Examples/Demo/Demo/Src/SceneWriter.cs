using MainframeEngine;

namespace Demo;

/// <summary>
/// <c>--write-scenes &lt;dir&gt;</c>: regenerates every Demo scene file from its builder, the Sound FX presets
/// (<c>&lt;dir&gt;/../Audio/Sfx/*.mfres</c>), the Sprites 2D sheet and SpriteFrames (<c>&lt;dir&gt;/../Sprites2D</c>) and the
/// Tiles 2D atlas and TileSet (<c>&lt;dir&gt;/../Tiles2D</c>).
/// </summary>
public static class SceneWriter
{
    public static int WriteAll(string directory)
    {
        Directory.CreateDirectory(directory);
        Sprites2DScene.WriteAssets(Path.GetFullPath(Path.Combine(directory, ".."))); // before the scene that loads them
        Tiles2DScene.WriteAssets(Path.GetFullPath(Path.Combine(directory, "..")));
        foreach (var scene in DemoScenes.All)
        {
            var uid = scene.Build().Save(Path.Combine(directory, scene.Id + ".mfscene"));
            Log.Info($"Wrote {scene.Id}.mfscene ({uid})");
        }

        return 0;
    }
}
