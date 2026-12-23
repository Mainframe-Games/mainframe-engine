using System.Numerics;
using MainframeEngine;

namespace UpgradeSample;

/// <summary><c>--write-scenes &lt;dir&gt;</c>: writes <c>Enemy.mfscene</c> and <c>Main.mfscene</c> from code.</summary>
public static class SceneBuilder
{
    private const string EnemyScenePath = "Assets/Scenes/Enemy.mfscene";

    private static readonly Vector4 Wall = new(0.39f, 0.45f, 0.55f, 1);

    public static int WriteAll(string directory)
    {
        Directory.CreateDirectory(directory);
        var enemy = Path.Combine(directory, "Enemy.mfscene");
        Write(BuildEnemy(), enemy);
        // Copied where the running game loads content from (the build output), so Main can load it before the next build.
        var loaded = ContentPaths.Resolve(EnemyScenePath);
        Directory.CreateDirectory(Path.GetDirectoryName(loaded)!);
        File.Copy(enemy, loaded, overwrite: true);
        AssetDatabase.Current.Scan();
        Write(BuildMain(), Path.Combine(directory, "Main.mfscene"));
        return 0;
    }

    private static void Write(Node root, string path)
    {
        try
        {
            Log.Info($"Wrote {Path.GetFileName(path)} ({SceneSaver.Save(root, path)})");
        }
        finally
        {
            root.Free();
        }
    }

    private static T Add<T>(Node root, Node parent, T child) where T : Node
    {
        parent.AddChild(child);
        child.Owner = root;
        return child;
    }

    private static Node BuildEnemy()
    {
        var enemy = new Enemy { Name = "Enemy" };
        Add(enemy, enemy, new CollisionShape2D { Name = "Shape", Shape = new CircleShape2D { Radius = 14f } });
        Add(enemy, enemy, new Box { Name = "Visual", Size = new Vector2(28, 28), Color = new Vector4(0.91f, 0.36f, 0.25f, 1) });
        return enemy;
    }

    private static Node BuildMain()
    {
        var root = new Game { Name = "Main" };
        Add(root, root, new Camera2D { Name = "Camera", Current = true });
        Add(root, root, new Box { Name = "Backdrop", Size = new Vector2(960, 540), Color = new Vector4(0.06f, 0.08f, 0.14f, 1) });
        StaticRect(root, "Top", new Vector2(0, -250), new Vector2(900, 20));
        StaticRect(root, "Bottom", new Vector2(0, 250), new Vector2(900, 20));
        StaticRect(root, "Left", new Vector2(-440, 0), new Vector2(20, 480));
        StaticRect(root, "Right", new Vector2(440, 0), new Vector2(20, 480));

        var player = Add(root, root, new Player { Name = "Player", Position = new Vector2(-300, 100) });
        Add(root, player, new CollisionShape2D { Name = "Shape", Shape = new CircleShape2D { Radius = 16f } });
        Add(root, player, new Box { Name = "Visual", Size = new Vector2(32, 32), Color = new Vector4(0.27f, 0.55f, 0.94f, 1) });
        var hurtbox = Add(root, player, new Area2D { Name = "Hurtbox" });
        Add(root, hurtbox, new CollisionShape2D { Name = "Shape", Shape = new CircleShape2D { Radius = 22f } });

        var pickups = Add(root, root, new Node2D { Name = "Pickups" });
        Vector2[] coins = [new(-120, 100), new(-80, -60), new(-340, -60)];
        for (var i = 0; i < coins.Length; i++)
        {
            var coin = Add(root, pickups, new Pickup { Name = $"Coin{i}", Position = coins[i] });
            Add(root, coin, new CollisionShape2D { Name = "Shape", Shape = new CircleShape2D { Radius = 12f } });
            Add(root, coin, new Box { Name = "Visual", Size = new Vector2(18, 18), Color = new Vector4(0.98f, 0.8f, 0.08f, 1) });
        }

        var spawner = Add(root, root, new EnemySpawner
        {
            Name = "Enemies",
            EnemyScene = ResourceLoader.Load<PackedScene>(EnemyScenePath),
        });
        Add(root, spawner, new MainframeEngine.Timer { Name = "Timer", WaitTime = 1.5f, Autostart = true });

        // A beacon the AnimationPlayer turns: a looping value track on the node's rotation.
        var beacon = Add(root, root, new Node2D { Name = "Beacon", Position = new Vector2(0, -150) });
        Add(root, beacon, new Box { Name = "Visual", Size = new Vector2(60, 12), Color = new Vector4(0.2f, 0.83f, 0.6f, 1) });
        var turn = new Animation { ResourceName = "turn", Length = 2f, LoopMode = AnimationLoopMode.Linear };
        turn.AddTrack(new ValueTrack { Path = "Beacon", Property = "RotationDegrees", Times = [0f, 2f], Values = [0f, 360f] });
        var library = new AnimationLibrary();
        library.Animations.Add(turn);
        var animations = Add(root, root, new AnimationPlayer { Name = "Animations", CallbackModeProcess = AnimationCallbackMode.Physics, Autoplay = "turn" });
        animations.Libraries.Add(library);

        var ui = Add(root, root, new UiLayer { Name = "Ui", Layer = 10 });
        Add(root, ui, new Hud { Name = "Hud" });
        return root;
    }

    private static void StaticRect(Node root, string name, Vector2 at, Vector2 size)
    {
        var body = Add(root, root, new StaticBody2D { Name = name, Position = at });
        Add(root, body, new CollisionShape2D { Name = "Shape", Shape = new RectangleShape2D { Size = size } });
        Add(root, body, new Box { Name = "Visual", Size = size, Color = Wall });
    }
}
