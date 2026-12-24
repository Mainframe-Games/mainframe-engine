using System.Numerics;
using BenchmarkDotNet.Attributes;
using MainframeEngine.Ecs;

namespace MainframeEngine.Benchmarks;

/// <summary>
/// Culling a large world (#441): 100 000 static instances in 1 600 cells of 64 m, 2.56 km across, with a view that reaches 300 m.
/// Most chunks are skipped by the bounds their instances share.
/// </summary>
[MemoryDiagnoser]
public unsafe class CellCullBenchmarks
{
    private const int Count = 100_000;
    private const int Moving = 1_000;
    private const float Size = 40 * 64f;

    private readonly RenderWorld _world = new();
    private readonly RenderCulling _culling = new();
    private readonly PlacedInstance[] _placed = new PlacedInstance[Count];
    private readonly MeshInstanceData[] _instances = new MeshInstanceData[Count];
    private readonly Entity[] _rows = new Entity[Count];
    private readonly List<Entity> _strays = new(Count);
    private readonly Vector3[] _positions = new Vector3[Count];
    private readonly Aabb _bounds = new BoxMesh().Bounds;
    private CullLens _lens;
    private ShadowPass _pass;
    private uint _frame = 1;

    [GlobalSetup]
    public void Setup()
    {
        LodRange[] levels = [new(default, 0.005f), new(default, 0.02f), new(default, 0.08f)];
        for (var set = 0; set < 4; set++)
            _culling.SetInfo(set, new RenderSetInfo { Draws = [levels], Casters = [levels], Levels = levels.Length + 1 });
        var random = new Random(441);
        for (var i = 0; i < Count; i++)
        {
            _rows[i] = _world.Add(i, (uint)i + 1);
            _positions[i] = new Vector3((random.NextSingle() - 0.5f) * Size, 0f, (random.NextSingle() - 0.5f) * Size);
            Write(i, _positions[i]);
            ref var instance = ref _world.Instance(_rows[i]);
            instance.Set = i & 3;
            instance.Flags = RenderInstanceFlags.Visible | RenderInstanceFlags.Ready | RenderInstanceFlags.CastsShadows;
        }

        MoveToAreas();
        var camera = new Vector3(0f, 30f, 60f);
        var projection = DepthConvention.Reverse(Matrix4x4.CreatePerspectiveFieldOfView(1f, 16f / 9f, 0.1f, 300f));
        _lens = new CullLens
        {
            Frustum = new Frustum(Matrix4x4.CreateLookAt(camera, Vector3.Zero, Vector3.UnitY) * projection),
            CameraPosition = camera,
            LodPixelScale = LodSelection.PixelScale(projection, 1080f),
            LodPerspective = true,
            LodThreshold = 1f,
            CollectCasters = true,
        };
        var light = Matrix4x4.CreateLookAt(new Vector3(10f, 100f, 0f), Vector3.Zero, Vector3.UnitY) * Matrix4x4.CreateOrthographicOffCenter(-60f, 60f, -60f, 60f, 500f, -500f);
        _pass = new ShadowPass { Frustum = new Frustum(light) };
        Cull100k();
        CullShadowPass100k();
        Cull100kMoving();
        Cull100kMoving();
    }

    private void Write(int index, Vector3 position)
    {
        var model = Matrix4x4.CreateTranslation(position);
        if (_world.Write(_rows[index], model, _bounds.Transform(model), new RenderRange { LodBias = 1f, MaxScale = 1f }, _frame, moves: true))
            _strays.Add(_rows[index]);
    }

    private void MoveToAreas()
    {
        _world.AddStrays(_strays);
        _strays.Clear();
        _world.MoveToAreas();
    }

    [Benchmark(Description = "Cull a view, 100k in 1600 cells")]
    public int Cull100k()
    {
        _culling.CullView(_world, _lens);
        var count = _culling.Assign();
        fixed (PlacedInstance* target = _placed)
            _culling.PlaceView(target, null);
        _culling.Release();
        return count;
    }

    [Benchmark(Description = "Cull a shadow pass, 100k in 1600 cells")]
    public int CullShadowPass100k()
    {
        _culling.CullCasters(_world, _lens, _pass);
        for (var i = 0; i < _culling.Batches.Length; i++)
            if (_culling.Batches[i].Count > 0)
                _culling.Order(i, (ulong)i);
        _culling.AssignOrdered(out var count);
        fixed (MeshInstanceData* target = _instances)
            _culling.PlaceCasters(target);
        _culling.Release();
        return count;
    }

    /// <summary>1 000 instances all over the world move 20 m there and back, so that some change their cell every frame.</summary>
    [Benchmark(Description = "Move 1k and cull a view, 100k in 1600 cells")]
    public int Cull100kMoving()
    {
        _frame++;
        var offset = new Vector3((_frame & 1) * 20f, 0f, 0f);
        for (var i = 0; i < Moving; i++)
            Write(i * (Count / Moving), _positions[i * (Count / Moving)] + offset);
        MoveToAreas();
        return Cull100k();
    }
}
