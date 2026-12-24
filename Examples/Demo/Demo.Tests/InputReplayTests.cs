using System.Numerics;
using System.Text;
using MainframeEngine;

namespace Demo.Tests;

/// <summary>
/// <c>--seed</c> and <c>--replay-input</c> on the real project: the Physics 3D scene replayed twice from one
/// <c>.mfinput</c> file has every crate in the same place at every tick (docs/input/input-replay.md).
/// </summary>
[Collection(nameof(SerialRmlUi))] // runs alone: the run seeds GameRandom
public sealed class InputReplayTests
{
    private const int Frames = 150;

    private const string Replay = """
        {"format":1,"project":"Demo","scene":"Assets/Scenes/physics_3d.mfscene","fixedFps":60,"seed":5,"engine":"test"}
        {"tick":10,"action":"rain","hold":2}
        {"tick":40,"action":"drop","hold":1}
        {"tick":70,"action":"rain","hold":2}

        """;

    // One line per tick: how many crates, and the exact bits of each one's position and rotation. The scene's UI needs
    // a UiServer, which the headless host does not have, so the test stands the tree up itself and drives the host's
    // own InputRun.
    private static List<string> Run(string replayPath, params string[] extra)
    {
        var settings = ProjectSettings.Load(Path.Combine(AppContext.BaseDirectory, "project.mfproj"));
        var options = GameHostOptions.Parse(["--replay-input", replayPath, .. extra]).WithInputReplay();
        using var servers = new ServerRegistry();
        servers.Register(new UiServer(options: new UiServerOptions { HotReload = false }));
        servers.Register(new PhysicsServer3D(settings.Physics.Physics3D));
        var tree = new SceneTree(servers);
        try
        {
            tree.Input.Map = settings.Input;
            using var run = InputRun.For(options, settings, tree)!;
            tree.Root.SetSize(new Vector2(1280, 720));
            DemoSystems.AddTo(tree);
            tree.Show(DemoScenes.ById("physics_3d")!);
            var ticks = new List<string>(Frames);
            var line = new StringBuilder();
            uint frame = 0;
            while (frame < Frames)
            {
                run.Update();
                TestTime.Tick(tree, ref frame);
                var crates = Physics3D.Snapshot(tree.World, Physics3D.PileOf(tree.World)).Crates;
                line.Clear().Append(crates.Count);
                foreach (var (p, r, _, _) in crates)
                {
                    foreach (var value in (ReadOnlySpan<float>)[p.X, p.Y, p.Z, r.X, r.Y, r.Z, r.W])
                        line.Append(' ').Append(BitConverter.SingleToInt32Bits(value).ToString("x8"));
                }

                ticks.Add(line.ToString());
            }

            return ticks;
        }
        finally
        {
            tree.Shutdown();
        }
    }

    [Fact]
    public void ThePhysicsSceneReplaysToTheSameCratesAtEveryTick()
    {
        var path = Path.Combine(Path.GetTempPath(), $"demo-replay-{Guid.NewGuid():N}.mfinput");
        File.WriteAllText(path, Replay);
        var recorded = Path.ChangeExtension(path, ".recorded.mfinput");
        try
        {
            var first = Run(path, "--record-input", recorded);
            var hashes = InputReplay.Load(recorded).Hashes;
            var second = Run(recorded, "--record-input", path);

            Assert.Equal(Frames, hashes.Count);
            Assert.Equal(hashes, InputReplay.Load(path).Hashes); // every component of every entity
            Assert.Equal(first, second);
            Assert.StartsWith("15 ", first[0], StringComparison.Ordinal);
            Assert.StartsWith("36 ", first[^1], StringComparison.Ordinal); // the stack, two rains of ten and one drop
            Assert.NotEqual(first[0], first[^1]);
            Assert.NotEqual(first, Run(path, "--seed", "6")); // the crates rain somewhere else
        }
        finally
        {
            File.Delete(path);
            File.Delete(recorded);
        }
    }
}
