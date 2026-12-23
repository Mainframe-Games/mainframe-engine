using System.Numerics;

namespace MainframeEngine.Tests.Lighting;

/// <summary>ADR 0307: reflection probes without a GPU (registration, updates, packing, the capture cameras).</summary>
public sealed class ReflectionProbeTests
{
    [Fact]
    public void AProbeRegistersWithItsWorldAndQueuesACapture()
    {
        var tree = new SceneTree();
        var scene = new Node3D { Name = "Scene" };
        var probe = new ReflectionProbe3D { Position = new Vector3(1f, 2f, 3f), Extents = new Vector3(2f, 1f, 4f) };
        scene.AddChild(probe);
        tree.ChangeScene(scene);

        var world = probe.GetWorld3D()!;
        Assert.Same(probe, Assert.Single(world.ReflectionProbes));
        Assert.True(probe.CapturePending);
        Assert.Equal(new Aabb(new Vector3(-1f, 1f, -1f), new Vector3(3f, 3f, 7f)), probe.WorldBounds);

        probe.CapturePending = false;
        probe.Update();
        Assert.True(probe.CapturePending);

        scene.RemoveChild(probe);
        Assert.Empty(world.ReflectionProbes);
        tree.Shutdown();
    }

    [Fact]
    public void SunStepModeQueuesACaptureOnlyWhenTheSunSteps()
    {
        var tree = new SceneTree();
        var scene = new Node3D { Name = "Scene" };
        var cycle = new DayNightCycle();
        var probe = new ReflectionProbe3D { UpdateMode = ReflectionProbeUpdateMode.SunStep };
        scene.AddChild(cycle);
        scene.AddChild(probe);
        tree.ChangeScene(scene);
        cycle.TimeOfDay = 8f;
        cycle.Apply();

        probe.PollSunStep(); // records the current step
        probe.CapturePending = false;
        probe.PollSunStep();
        Assert.False(probe.CapturePending); // no step

        cycle.TimeOfDay = 10f;
        cycle.Apply();
        probe.PollSunStep();
        Assert.True(probe.CapturePending);

        // Once: the step is ignored.
        probe.UpdateMode = ReflectionProbeUpdateMode.Once;
        probe.CapturePending = false;
        cycle.TimeOfDay = 12f;
        cycle.Apply();
        probe.PollSunStep();
        Assert.False(probe.CapturePending);
        tree.Shutdown();
    }

    [Fact]
    public void PackingPutsSmallerBoxesFirstAndMarksBoxProjection()
    {
        Span<ReflectionProbeEntry> entries =
        [
            new(new Vector3(-10f), new Vector3(10f), new Vector3(0f, 1f, 0f), 2f, 1.5f, BoxProjection: false, Cube: 1),
            new(new Vector3(-1f), new Vector3(1f), new Vector3(0f, 0.5f, 0f), -1f, 1f, BoxProjection: true, Cube: 2),
            new(new Vector3(-5f), new Vector3(5f), Vector3.Zero, 0f, -3f, BoxProjection: true, Cube: 3),
        ];
        var rows = new ReflectionProbeRows();
        var info = ReflectionProbePacking.Pack(entries, rows.AsSpan());

        Assert.Equal(3f, info.X);
        Assert.Equal(0b011, (int)info.Y); // the two box-projected probes are now first and second
        var r = rows.AsSpan();
        Assert.Equal(new Vector4(-1f, -1f, -1f, 2f), r[0]); // cube 2, the smallest box
        Assert.Equal(new Vector4(1f, 1f, 1f, 0f), r[1]);    // a negative blend distance is 0
        Assert.Equal(new Vector4(0f, 0.5f, 0f, 1f), r[2]);
        Assert.Equal(3f, r[3].W);
        Assert.Equal(0f, r[5].W);                            // a negative intensity is 0
        Assert.Equal(new Vector4(10f, 10f, 10f, 2f), r[7]); // the largest box last
        Assert.Equal(new Vector4(0f, 1f, 0f, 1.5f), r[8]);
    }

    [Fact]
    public void PackingStopsAtTheLimit()
    {
        var entries = new ReflectionProbeEntry[ShaderLimits.MaxReflectionProbes + 3];
        for (var i = 0; i < entries.Length; i++)
            entries[i] = new ReflectionProbeEntry(new Vector3(-i - 1), new Vector3(i + 1), Vector3.Zero, 1f, 1f, false, i + 1);
        var rows = new ReflectionProbeRows();
        var info = ReflectionProbePacking.Pack(entries, rows.AsSpan());
        Assert.Equal(ShaderLimits.MaxReflectionProbes, (int)info.X);
        Assert.Equal(ShaderLimits.MaxReflectionProbes, (int)rows.AsSpan()[^3].W);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 1)]
    [InlineData(2, 2)]
    [InlineData(3, 4)]
    [InlineData(5, 8)]
    [InlineData(100, 8)]
    public void TheAtlasHoldsAPowerOfTwoOfProbes(int probes, int capacity) =>
        Assert.Equal(capacity, ReflectionProbeAtlas.CapacityFor(probes));

    [Fact]
    public void CaptureViewsAreRotationsThatMirrorTheSkyFacesInX()
    {
        var position = new Vector3(3f, -2f, 7f);
        for (var face = 0; face < 6; face++)
        {
            var view = ReflectionProbeAtlas.CaptureView(face, position);
            var rotation = view;
            rotation.M41 = rotation.M42 = rotation.M43 = 0f;
            Assert.Equal(1f, rotation.GetDeterminant(), 4); // no mirror: front faces stay front faces

            // The capture position maps to the view's origin, and every point lands where the sky face puts it with x negated.
            Assert.True(Vector3.Transform(position, view).Length() < 1e-4f);
            var point = position + new Vector3(0.3f, -0.8f, 0.5f);
            var captured = Vector3.Transform(point, view);
            var sky = Vector3.Transform(point - position, SkyRadiance.FaceView(face));
            Assert.Equal(-sky.X, captured.X, 4);
            Assert.Equal(sky.Y, captured.Y, 4);
            Assert.Equal(sky.Z, captured.Z, 4);
        }
    }

    [Fact]
    public void FrameDataCarriesTheProbeRows()
    {
        Assert.Equal(16 * 3 * ShaderLimits.MaxReflectionProbes, ReflectionProbeRows.Size);
        Assert.Equal(1264, FrameData.Size);
        Assert.Equal(FrameData.Size, System.Runtime.InteropServices.Marshal.SizeOf<FrameData>());
        Assert.Equal(FrameData.Size - 16 - ReflectionProbeRows.Size - 16, // the render origin's row comes last
            (int)System.Runtime.InteropServices.Marshal.OffsetOf<FrameData>(nameof(FrameData.ReflectionProbeInfo)));
    }
}
