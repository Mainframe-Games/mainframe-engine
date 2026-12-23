using System.Globalization;
using System.Numerics;
using MainframeEngine.Tests.Physics;

namespace MainframeEngine.Tests.Animation.Procedural;

/// <summary>G1g.2b: kerbs, stairs and a step too high, walked by the node and measured by the clip checks on their ground.</summary>
public class ProceduralStairsTests(ITestOutputHelper output)
{
    /// <summary>A flight of <paramref name="count"/> steps up along +Z from z = <paramref name="start"/>, a landing, and the same flight down.</summary>
    internal sealed class Stairs(int count, float rise = 0.17f, float tread = 0.28f, float start = 2f, float landing = 2f)
    {
        public float Top => count * rise;
        public float End => start + 2f * count * tread + landing;

        public void Build(PhysicsHarness3D harness)
        {
            harness.AddFloor(size: 200f);
            for (var i = 1; i <= count; i++)
            {
                var from = start + (i - 1) * tread;
                var to = start + 2f * count * tread + landing - (i - 1) * tread;
                harness.AddStaticBox(new Vector3(0, i * rise / 2f, (from + to) / 2f), new Vector3(4, i * rise, to - from), name: $"Stair{i}");
            }
        }

        /// <summary>The ground's height at <paramref name="z"/>.</summary>
        public float Height(float z)
        {
            var up = MathF.Floor((z - start) / tread) + 1f;
            var down = MathF.Floor((End - z) / tread) + 1f;
            return rise * Math.Clamp(MathF.Min(up, down), 0f, count);
        }
    }

    private static string Describe(AnimationCheckReport report) =>
        string.Join("\n", report.Findings.Select(f => string.Create(CultureInfo.InvariantCulture, $"{f.Check} {f.Severity} {f.Subject} {f.From:0.00}-{f.To:0.00}: {f.Message}")));

    // The share of a planted foot's sole, heel to toe tip, over the tread its ankle stands on.
    private static float OnTread(GaitScene scene, Foot foot, Stairs stairs)
    {
        var heel = scene.Heel(foot);
        var toes = scene.Toes(foot) ?? scene.End(foot);
        var tip = toes + (toes - heel) * 0.25f;
        var height = stairs.Height(scene.Legs.PlantedPosition(foot).Z);
        var on = 0;
        for (var i = 0; i <= 10; i++)
            if (MathF.Abs(stairs.Height(float.Lerp(heel.Z, tip.Z, i / 10f)) - height) < 0.01f)
                on++;
        return on / 11f;
    }

    [Fact]
    public void ClimbsAndDescendsStairs()
    {
        var stairs = new Stairs(6);
        using var scene = new GaitScene(ground: stairs.Build);
        scene.Run(0.3f);
        var recorder = new LocomotionRecorder(scene.Rig, "Skeleton");
        var origin = scene.Rig.SpaceTransform.Origin;
        recorder.Capture(scene.Time);
        scene.Legs.SetDirection(Vector3.UnitZ);

        var hips = scene.Rig.GetRigBone(HumanoidBone.Hips);
        float? lastHips = null;
        var worstHipsStep = 0f;
        var worstTread = 1f;
        var highest = 0f;
        scene.Run(14f, () =>
        {
            recorder.Capture(scene.Time);
            var y = scene.Rig.SpaceTransform.TransformPoint(scene.Rig.GetJointGlobalPose(hips).Origin).Y;
            if (lastHips is { } last)
                worstHipsStep = MathF.Max(worstHipsStep, MathF.Abs(y - last));
            lastHips = y;
            highest = MathF.Max(highest, scene.Body.GlobalPosition.Y);
            foreach (var foot in (Foot[])[Foot.Left, Foot.Right])
                if (scene.Legs.IsFootPlanted(foot))
                    worstTread = MathF.Min(worstTread, OnTread(scene, foot, stairs));
        });
        scene.Legs.Enabled = false;
        var report = AnimationChecks.Run(recorder.ToAnimation("stairs"), scene.Rig, "Skeleton", new AnimationCheckOptions
        {
            Root = PoseRootMode.Motion,
            Ground = (x, z) => stairs.Height(origin.Z + z) - origin.Y,
        });
        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"hips step {worstHipsStep:0.000} m, tread {worstTread:0.00}, top {highest:0.00}"));

        Assert.True(scene.Body.GlobalPosition.Z > stairs.End + 1f, $"stopped at z = {scene.Body.GlobalPosition.Z}");
        Assert.True(highest > stairs.Top - 0.02f, $"never reached the landing: {highest}");
        Assert.True(worstTread >= 0.6f, $"a foot stood {worstTread:P0} on its tread");
        Assert.True(worstHipsStep < 0.03f, $"the hips moved {worstHipsStep} m in one frame");
        Assert.True(report.Findings.Count == 0, Describe(report));
    }

    [Fact]
    public void StepsUpAKerb()
    {
        // A 30 cm kerb across the path from z = 2.
        const float edge = 2f, top = 0.3f;
        using var scene = new GaitScene(ground: h =>
        {
            h.AddFloor(size: 200f);
            h.AddStaticBox(new Vector3(0, top / 2f, edge + 5f), new Vector3(4, top, 10), name: "Kerb");
        });
        scene.Legs.SetDirection(Vector3.UnitZ);
        var cut = 0f;
        scene.Run(4f, () =>
        {
            foreach (var foot in (Foot[])[Foot.Left, Foot.Right])
            {
                if (scene.Legs.IsFootPlanted(foot))
                    continue;
                // Past the edge, no part of the swinging foot is below the kerb's top.
                var toes = scene.Toes(foot) ?? scene.End(foot);
                foreach (var point in (Vector3[])[scene.Heel(foot), toes])
                    if (point.Z > edge)
                        cut = MathF.Max(cut, top - point.Y);
            }
        });

        Assert.True(scene.Body.GlobalPosition.Y > top - 0.02f, $"did not climb the kerb: {scene.Body.GlobalPosition}");
        Assert.True(cut < 0.01f, $"a swinging foot cut {cut} m into the kerb");
        Assert.Contains(scene.Plants, p => p.Position.Y > top - 0.01f);
    }

    [Fact]
    public void BlockedByAStepTooHigh()
    {
        // A 60 cm step (the walk climbs 35 cm) across the path from z = 2.
        const float edge = 2f;
        using var scene = new GaitScene(ground: h =>
        {
            h.AddFloor(size: 200f);
            h.AddStaticBox(new Vector3(0, 0.3f, edge + 5f), new Vector3(4, 0.6f, 10), name: "Ledge");
        });
        var blocked = 0;
        var stopped = 0;
        scene.Legs.Blocked += () => blocked++;
        scene.Legs.Stopped += () => stopped++;
        scene.Legs.SetDirection(Vector3.UnitZ);
        scene.Run(5f);

        Assert.Equal(1, blocked);
        Assert.True(scene.Body.GlobalPosition.Z < edge - 0.2f && scene.Body.GlobalPosition.Y < 0.05f, $"at {scene.Body.GlobalPosition}");
        Assert.True(scene.Legs.IsFootPlanted(Foot.Left) && scene.Legs.IsFootPlanted(Foot.Right));
        Assert.True(stopped >= 1);
    }
}
