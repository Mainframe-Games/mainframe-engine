using System.Numerics;
using BenchmarkDotNet.Attributes;
using MainframeEngine.Ecs;

namespace MainframeEngine.Benchmarks;

/// <summary>
/// The CPU side of the mesh batcher for 100 000 instances, without a GPU (#362): <see cref="RenderCulling"/> over a render world,
/// on the engine's workers. Four sets of one box, half of them with three coarser levels of detail; every instance casts.
/// The blended draws, which sort one by one, are measured for 10 000.
/// </summary>
[MemoryDiagnoser]
public unsafe class MeshDrawListBenchmarks
{
    private const int Count = 100_000;
    private const int Few = 10_000;

    private static readonly LodRange[] Levels = [new(default, 0.005f), new(default, 0.02f), new(default, 0.08f)];

    private readonly RenderWorld _world = new();
    private readonly RenderCulling _culling = new();
    private readonly PlacedInstance[] _placed = new PlacedInstance[Count];
    private readonly PlacedInstance[] _all100k = new PlacedInstance[Count];
    private readonly InstanceWriter _writer = new();
    private readonly RenderRows _rows = new();
    private readonly MeshInstanceData[] _instances = new MeshInstanceData[Count * 2];
    private readonly DrawList<int> _transparent = new(Few);
    private readonly Matrix4x4[] _models = new Matrix4x4[Few];
    private readonly Aabb _bounds = new BoxMesh().Bounds;
    private CullLens _part, _all;
    private ShadowPass _pass;
    private Vector3 _forward;

    [GlobalSetup]
    public void Setup()
    {
        for (var set = 0; set < 4; set++)
        {
            LodRange[] levels = set < 2 ? [] : Levels;
            _culling.SetInfo(set, new RenderSetInfo { Draws = [levels], Casters = [levels], Levels = levels.Length + 1 });
        }

        var strays = new List<Entity>();
        for (var i = 0; i < Count; i++)
        {
            var row = _world.Add(i, (uint)i + 1);
            var model = Matrix4x4.CreateRotationY(i % 90) * Matrix4x4.CreateTranslation(i % 400 - 200, 0, i / 400 - 125);
            if (_world.Write(row, model, _bounds.Transform(model), new RenderRange { LodBias = 1f, MaxScale = 1f }, 1, moves: false))
                strays.Add(row);
            ref var instance = ref _world.Instance(row);
            instance.Set = i & 3;
            instance.Flags = RenderInstanceFlags.Visible | RenderInstanceFlags.Ready | RenderInstanceFlags.CastsShadows;
            if (i < Few)
                _models[i] = Matrix4x4.CreateTranslation(i % 100 - 50, 0, i / 100 - 50);
        }

        _world.AddStrays(strays);
        _world.MoveToAreas();
        _part = Lens(new Vector3(0, 30, 60));
        _all = Lens(new Vector3(0, 300, 300));
        var view = Matrix4x4.CreateLookAt(_part.CameraPosition, Vector3.Zero, Vector3.UnitY);
        _forward = -new Vector3(view.M13, view.M23, view.M33);
        var light = Matrix4x4.CreateLookAt(new Vector3(10, 100, 0), Vector3.Zero, Vector3.UnitY) * Matrix4x4.CreateOrthographicOffCenter(-60, 60, -60, 60, 500, -500);
        _pass = new ShadowPass { Frustum = new Frustum(light) };
        CullView();
        CullViewAllSeen();
        CullShadowPass();
        BuildAndSortTransparent10k();

        // Every instance, by set, as a view that sees them all places them.
        var rows = new List<PlacedInstance>();
        var next = 0;
        foreach (var chunk in _world.Instances)
        {
            for (var row = 0; row < chunk.Count; row++)
                rows.Add(new PlacedInstance { Row = next << 16 | row });
            _rows.Add(chunk);
            next++;
        }

        rows.OrderBy(r => _rows.Instance(r.Row).Set).ToArray().CopyTo(_all100k, 0);
        WriteInstancesAndPrevious();
    }

    private static CullLens Lens(Vector3 camera)
    {
        var projection = DepthConvention.Reverse(Matrix4x4.CreatePerspectiveFieldOfView(1f, 16f / 9f, 0.1f, 1000f));
        return new CullLens
        {
            Frustum = new Frustum(Matrix4x4.CreateLookAt(camera, Vector3.Zero, Vector3.UnitY) * projection),
            CameraPosition = camera,
            LodPixelScale = LodSelection.PixelScale(projection, 1080f),
            LodPerspective = true,
            LodThreshold = 1f,
            CollectCasters = true,
        };
    }

    /// <summary>A view that sees part of the 100 000: range, casters, frustum, level of detail, batches and their instances.</summary>
    [Benchmark(Description = "Cull and batch a view, 100k")]
    public int CullView() => Cull(_part);

    /// <summary>The same with nearly all of them in view: the most instances to write.</summary>
    [Benchmark(Description = "Cull and batch a view, 100k all seen")]
    public int CullViewAllSeen() => Cull(_all);

    private int Cull(in CullLens lens)
    {
        _culling.CullView(_world, lens);
        var count = _culling.Assign();
        fixed (PlacedInstance* target = _placed)
            _culling.PlaceView(target, null);
        _culling.Release();
        return count;
    }

    /// <summary>One shadow pass (a cascade) over the 100 000, with its instance data.</summary>
    [Benchmark(Description = "Cull and batch a shadow pass, 100k")]
    public int CullShadowPass()
    {
        _culling.CullCasters(_world, _part, _pass);
        for (var i = 0; i < _culling.Batches.Length; i++)
            if (_culling.Batches[i].Count > 0)
                _culling.Order(i, (ulong)i);
        _culling.AssignOrdered(out var count);
        fixed (MeshInstanceData* target = _instances)
            _culling.PlaceCasters(target);
        _culling.Release();
        return count;
    }

    /// <summary>Blended draws: cull, depth key, sort back to front.</summary>
    [Benchmark]
    public int BuildAndSortTransparent10k()
    {
        _transparent.Clear();
        for (var i = 0; i < _models.Length; i++)
        {
            var bounds = _bounds.Transform(_models[i]);
            if (!_part.Frustum.Intersects(bounds))
                continue;
            var depth = Vector3.Dot(bounds.Center - _part.CameraPosition, _forward);
            _transparent.Add(DrawSortKey.Transparent(0, depth, 1, i & 3), i);
        }

        _transparent.Sort();
        return _transparent.Count;
    }

    /// <summary>Writes 100 000 placed instances from the columns into the instance buffer (#363).</summary>
    [Benchmark(Description = "Write instances, 100k")]
    public int WriteInstances() => Write(previous: false);

    /// <summary>The same with last frame's matrices next to them, as a view with a depth prepass needs.</summary>
    [Benchmark(Description = "Write instances and previous matrices, 100k")]
    public int WriteInstancesAndPrevious() => Write(previous: true);

    private int Write(bool previous)
    {
        _writer.Clear();
        for (var set = 0; set < 4; set++)
            _writer.Add(set * (Count / 4), Count / 4);
        fixed (MeshInstanceData* target = _instances)
            _writer.Write(_rows, _all100k, [], 2, target, previous ? target + Count : null);
        return Count;
    }
}
