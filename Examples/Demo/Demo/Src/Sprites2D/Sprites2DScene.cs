using System.Numerics;
using MainframeEngine;
using MainframeEngine.Ecs;
using static Demo.EntityBuild;

namespace Demo;

/// <summary>
/// Sprites 2D (ADR 0362): <see cref="SpriteAnimator"/>s playing a <see cref="SpriteFrames"/> sliced from a generated sheet (<see cref="HeroArt"/>,
/// <c>Assets/Sprites2D/hero.png</c> + <c>hero.mfres</c>, and <c>hero_female</c>), drawn with nearest filtering: a dummy patrolling the ground (run, flipped at each turn), the
/// showcase dummy that the controls drive (idle, run or jump, speed, flip, backwards), and a row of coins spinning at different speeds, one of them backwards. <see cref="Sprites2D"/> has what moves.
/// </summary>
public static class Sprites2DScene
{
    public const string SheetPath = "Assets/Sprites2D/hero.png";
    public const string FramesPath = "Assets/Sprites2D/hero.mfres";
    public const string FemaleSheetPath = "Assets/Sprites2D/hero_female.png";
    public const string FemaleFramesPath = "Assets/Sprites2D/hero_female.mfres";

    /// <summary>From the middle of a picture to its feet, which stand where the entity is.</summary>
    public static readonly Vector2 Feet = new(0, -14);

    /// <summary>Pixel art.</summary>
    public static readonly CanvasLook Sharp = new() { Filter = CanvasTextureFilter.Nearest };

    public static EntityScene Build()
    {
        using var world = new World();
        var hero = ResourceHandle.Of(ResourceLoader.Load<SpriteFrames>(FramesPath));
        var female = ResourceHandle.Of(ResourceLoader.Load<SpriteFrames>(FemaleFramesPath));
        var ids = new Dictionary<string, Entity>
        {
            ["camera"] = world.Spawn(new LocalTransform2D(), new CameraView2D()),
            ["sky"] = world.Spawn(new LocalTransform2D(), Drawn(new DemoShape { Size = new Vector2(4000, 2400), Color = new Vector4(0.16f, 0.2f, 0.34f, 1) }), new DrawOrder(0)),
            ["ground"] = world.Spawn(
                new LocalTransform2D(new Vector2(0, 760)),
                Drawn(new DemoShape { Size = new Vector2(4000, 1200), Color = new Vector4(0.24f, 0.42f, 0.28f, 1), ColorBottom = new Vector4(0.12f, 0.22f, 0.16f, 1) }),
                new DrawOrder(1)),
        };
        Add("showcase", hero, new(-130, 160), 8f, "idle", Feet);
        world.Add(ids["showcase"], new ShownHero());
        float[] speeds = [0.5f, 1f, 1.5f, 2f, -1f];
        for (var i = 0; i < speeds.Length; i++)
        {
            Add($"coin{i}", hero, new(130 + i * 90, -150), 2.5f, "coin", default);
            world.Add(ids[$"coin{i}"], new Spinning(speeds[i]));
        }

        Add("patrol", female, new(240, 160), 4f, "run", Feet);
        world.Add(ids["patrol"], new Patrol2D { MinX = 120, MaxX = 540, Speed = 140 });
        world.Add(ids["patrol"], new Spinning(1f));
        ids["panel"] = world.Spawn(Panel("Assets/Sprites2D/panel.rml"));
        return EntityScene.FromWorld(world, ids);

        void Add(string id, ResourceHandle<SpriteFrames> frames, Vector2 place, float scale, string animation, Vector2 offset)
        {
            var entity = ids[id] = world.Spawn(new LocalTransform2D(place, 0f, new Vector2(scale)), new Sprite { Offset = offset }, new SpriteAnimator(frames, animation), Sharp);
            world.Add(entity, new DrawOrder(2));
        }
    }

    /// <summary>The sheet and its SpriteFrames (one animation per row), from <c>--write-scenes</c>.</summary>
    public static SpriteFrames CreateFrames(Texture2D sheet)
    {
        var frames = new SpriteFrames();
        var grid = new SpriteSheetGrid(new Vector2I(HeroArt.Cell, HeroArt.Cell));
        for (var row = 0; row < HeroArt.Animations.Length; row++)
        {
            var (name, speed, loop) = HeroArt.Animations[row];
            var animation = frames.AddAnimation(name);
            animation.Speed = speed;
            animation.Loop = loop;
            animation.AddFrames(sheet, grid, [new(0, row), new(1, row), new(2, row), new(3, row)]);
        }

        return frames;
    }

    /// <summary>
    /// Writes <c>hero.png</c> (+ its <c>.mfmeta</c>), <c>hero.mfres</c> and those of <c>hero_female</c> under <paramref name="assets"/> (the Demo's
    /// <c>Assets</c> folder), and copies them where the running game loads content from (the build output), so the
    /// scenes written next can load them before the next build.
    /// </summary>
    public static void WriteAssets(string assets)
    {
        // Fixed UIDs: scenes reference them.
        Write("hero", "tex_5f1d2c3b4a69", SheetPath, FramesPath, female: false);
        Write("hero_female", "tex_5f1d2c3b4a6a", FemaleSheetPath, FemaleFramesPath, female: true);

        void Write(string name, string sheetUid, string sheetPath, string framesPath, bool female)
        {
            var folder = Path.Combine(assets, "Sprites2D");
            var png = Path.Combine(folder, name + ".png");
            HeroArt.Write(png, female);
            if (!File.Exists(png + ".mfmeta"))
                File.WriteAllText(png + ".mfmeta", $"{{\n  \"uid\": \"{sheetUid}\"\n}}");
            var output = Path.GetDirectoryName(ContentPaths.Resolve(sheetPath))!;
            Mirror(folder, output, name + ".png", name + ".png.mfmeta");
            AssetDatabase.Current.Scan();
            var sheet = ResourceLoader.Load<Texture2D>(sheetPath);
            try
            {
                // Saved where the game loads it (so scenes reference it by its project path), then copied back to the source.
                var uid = ResourceSaver.Save(CreateFrames(sheet), framesPath);
                Mirror(output, folder, name + ".mfres");
                Log.Info($"Wrote {name}.png and {name}.mfres ({uid})");
            }
            finally
            {
                sheet.Release();
            }
        }
    }

    private static void Mirror(string from, string to, params string[] files)
    {
        if (string.Equals(Path.GetFullPath(from), Path.GetFullPath(to), StringComparison.Ordinal))
            return;
        Directory.CreateDirectory(to);
        foreach (var file in files)
            File.Copy(Path.Combine(from, file), Path.Combine(to, file), overwrite: true);
    }
}
