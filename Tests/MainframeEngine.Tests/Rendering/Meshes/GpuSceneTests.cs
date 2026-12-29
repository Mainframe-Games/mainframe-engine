using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using MainframeEngine.Ecs;

namespace MainframeEngine.Tests.Rendering.Meshes;

/// <summary>#442: which rows of a chunk the GPU draws, and when they have to be uploaded again. What it draws is in the render tests' GpuSceneTests.</summary>
public sealed class GpuSceneTests : IDisposable
{
    private const RenderInstanceFlags Shown = RenderInstanceFlags.Visible | RenderInstanceFlags.Ready;

    private static readonly RenderSetInfo[] Sets =
    [
        new() { Draws = [[]], Casters = [[]], Levels = 1 },
        new() { Draws = [[]], Casters = [[]], Levels = 1 },
        new() { Draws = [[]], Casters = [[]], Levels = 1, OneByOne = true }, // blended
    ];

    private readonly RenderWorld _world = new();
    private readonly List<Entity> _rows = [];
    private readonly JobScheduler _jobs = new(0, "GPU scene test");
    private readonly RenderCulling _culling;
    private GpuSceneChunk _chunk;

    public GpuSceneTests()
    {
        _culling = new RenderCulling(_jobs);
        _chunk.Reset();
    }

    public void Dispose() => _jobs.Dispose();

    private void Add(int set, RenderInstanceFlags flags)
    {
        _rows.Add(_world.Add(_rows.Count, (uint)_rows.Count + 1));
        Set(_rows[^1], set, flags);
    }

    private void Set(Entity row, int set, RenderInstanceFlags flags)
    {
        _world.Write(row, Matrix4x4.Identity, new Aabb(-Vector3.One, Vector3.One), new RenderRange { LodBias = 1f, MaxScale = 1f }, 1, moves: false);
        ref var instance = ref _world.Instance(row);
        instance.Set = set;
        instance.Flags = flags;
    }

    // As the renderer does once for each view; returns whether the chunk's rows changed since the last upload.
    private bool Update(int setChanges = 0)
    {
        _chunk.Changed = false;
        var tick = _world.BeginShared(_culling);
        Assert.Equal(1, _world.Rows.Chunks);
        _chunk.Update(_world.ChunkAt(0), tick, Sets, setChanges);
        return _chunk.Changed;
    }

    [Fact]
    public void RowsAreCountedBySet()
    {
        Add(1, Shown);
        Add(0, Shown);
        Add(1, Shown | RenderInstanceFlags.CastsShadows | RenderInstanceFlags.HasRange);
        Add(0, RenderInstanceFlags.Ready); // hidden: nobody's
        Update();

        Assert.Equal((4, 3, 0), (_chunk.Count, _chunk.Drawn.Total, _chunk.OnCpu.Count));
        Assert.Equal([1, 0], _chunk.Drawn.Sets.ToArray());
        Assert.Equal([2, 1], _chunk.Drawn.Rows.ToArray());
    }

    [Theory]
    [InlineData(0, (int)(Shown | RenderInstanceFlags.Fades))]
    [InlineData(0, (int)(Shown | RenderInstanceFlags.FacesCamera))]
    [InlineData(2, (int)(Shown))]
    public void TheCpuKeepsWhatTheGpuCannotDraw(int set, int flags)
    {
        Add(0, Shown);
        Add(set, (RenderInstanceFlags)flags);
        Update();

        Assert.Equal(1, _chunk.Drawn.Total);
        Assert.Equal([1], _chunk.OnCpu.Rows.ToArray());
        Assert.Equal([0], _chunk.Drawn.Sets.ToArray());
    }

    [Fact]
    public void CastersAreListedOnTheirOwn()
    {
        const RenderInstanceFlags casts = Shown | RenderInstanceFlags.CastsShadows;
        Add(0, Shown);
        Add(1, casts);
        Add(2, casts); // blended: the CPU draws it, and the GPU its shadow
        Update();
        Assert.Equal((2, 0), (_chunk.Casting.Total, _chunk.CastingOnCpu.Count));
        Assert.Equal([1, 2], _chunk.Casting.Sets.ToArray());

        Add(0, casts | RenderInstanceFlags.Fades);
        Update();
        Assert.Equal(2, _chunk.Casting.Total);
        Assert.Equal([3], _chunk.CastingOnCpu.Rows.ToArray());
    }

    [Fact]
    public void OnlyChangedChunksAreUploadedAgain()
    {
        for (var i = 0; i < 10; i++)
            Add(0, Shown);
        Assert.True(Update());
        Assert.False(Update());

        Set(_rows[3], 1, Shown);
        Assert.True(Update());
        Assert.Equal(2, _chunk.Drawn.Sets.Length);

        _world.Remove(_rows[9]);
        Assert.True(Update());
        Assert.Equal(9, _chunk.Drawn.Total);
    }

    [Fact]
    public void EveryWriteGivesTheRowAnotherRevision()
    {
        Add(0, Shown);
        Add(0, Shown);
        Update();
        var before = Revisions();

        Update(); // reading changes none
        Assert.Equal(before, Revisions());

        _world.Instance(_rows[0]).Flags = RenderInstanceFlags.None;
        Assert.NotEqual(before[0], Revisions()[0]);
        Update();
        _world.Write(_rows[1], Matrix4x4.Identity, default, default, 2, moves: true);
        Assert.NotEqual(before[1], Revisions()[1]);

        ulong[] Revisions() => [.. _rows.Select(r => _world.ChunkAt(0).ReadColumn<RenderInstance>().ToArray().Single(i => i.Slot == _rows.IndexOf(r)).Revision)];
    }

    [Fact]
    public void ASetThatChangesIsReadAgainWithoutAnUpload()
    {
        Add(0, Shown);
        Update();
        var before = Sets[0];
        try
        {
            Sets[0].OneByOne = true; // its material became see-through
            Assert.False(Update(setChanges: 1));
            Assert.Equal((0, 1), (_chunk.Drawn.Total, _chunk.OnCpu.Count));
        }
        finally
        {
            Sets[0] = before;
        }
    }

    /// <summary>The offsets that the kernels read at (<c>include/gpu_scene.slang</c>).</summary>
    [Fact]
    public void StructsHaveTheShadersLayout()
    {
        Assert.Equal(GpuSceneBounds.Size, Unsafe.SizeOf<GpuSceneBounds>());
        Assert.Equal(GpuSceneDetail.Size, Unsafe.SizeOf<GpuSceneDetail>());
        Assert.Equal(GpuSceneModel.Size, Unsafe.SizeOf<GpuSceneModel>());
        Assert.Equal(GpuSceneMatrix.Size, Unsafe.SizeOf<GpuSceneMatrix>());
        Assert.Equal((GpuSceneRow.Size, 32, 96, 112), (Unsafe.SizeOf<GpuSceneRow>(), (int)Marshal.OffsetOf<GpuSceneRow>(nameof(GpuSceneRow.Model)),
            (int)Marshal.OffsetOf<GpuSceneRow>(nameof(GpuSceneRow.Detail)), (int)Marshal.OffsetOf<GpuSceneRow>(nameof(GpuSceneRow.Place))));
        Assert.Equal((16, 12, 16, 12, 16), (Unsafe.SizeOf<GpuCullGroup>(), Unsafe.SizeOf<GpuCullSet>(), Unsafe.SizeOf<GpuCullBucket>(), Unsafe.SizeOf<GpuCullDraw>(), Unsafe.SizeOf<GpuCullPush>()));
        Assert.Equal((96, 112, 128, 160, 176, 304), (Offset(nameof(GpuCullView.Camera)), Offset(nameof(GpuCullView.Origin)), Offset(nameof(GpuCullView.Perspective)),
            Offset(nameof(GpuCullView.Light)), Offset(nameof(GpuCullView.Occlusion)), Offset(nameof(GpuCullView.DecalLower))));

        Assert.Equal((64, 76, 80, 112), ((int)Marshal.OffsetOf<GpuOcclusionView>(nameof(GpuOcclusionView.Origin)), (int)Marshal.OffsetOf<GpuOcclusionView>(nameof(GpuOcclusionView.Levels)),
            (int)Marshal.OffsetOf<GpuOcclusionView>(nameof(GpuOcclusionView.Starts)), (int)Marshal.OffsetOf<GpuOcclusionView>(nameof(GpuOcclusionView.Width))));

        static int Offset(string field) => (int)Marshal.OffsetOf<GpuCullView>(field);
    }
}
