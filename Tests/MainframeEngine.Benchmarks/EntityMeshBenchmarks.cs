using System.Numerics;
using BenchmarkDotNet.Attributes;
using MainframeEngine.Ecs;

namespace MainframeEngine.Benchmarks;

/// <summary>
/// 100 000 <see cref="MeshInstance"/>s of entities on their way to the renderer (#374): the frame's extraction into the render world when
/// nothing moved, 1 000 of them did, and all did, without the propagation of the transforms.
/// </summary>
[MemoryDiagnoser]
public class EntityMeshBenchmarks : IDisposable
{
    private const int Count = 100_000;

    private sealed class Looks : IEntityLooks
    {
        public void Update(EntityLook look)
        {
            look.Changed = !look.Ready;
            look.Ready = true;
            look.Bounds = look.Mesh.Value!.Bounds;
        }

        public int SetOf(EntityLook look, bool mirrored) => 0;

        public void Skin(EntityLook look)
        {
        }

        public void Release(EntityLook look)
        {
        }
    }

    private readonly World _world = new();
    private readonly RenderWorld _render = new();
    private readonly Looks _looks = new();
    private readonly Entity[] _entities = new Entity[Count];
    private EntityMeshes _meshes = null!;
    private Query _transforms = null!;
    private uint _frame;

    [GlobalSetup]
    public void Setup()
    {
        _meshes = new EntityMeshes(_world);
        _transforms = _world.Query<GlobalTransform>();
        var mesh = new MeshInstance(ResourceHandle.Of<Mesh>(new BoxMesh()));
        var random = new Random(374);
        for (var i = 0; i < Count; i++)
        {
            var place = new LocalTransform(new Vector3((random.NextSingle() - 0.5f) * 2560f, 0f, (random.NextSingle() - 0.5f) * 2560f));
            _entities[i] = _world.Spawn(place, GlobalTransform.From(place), mesh);
        }

        for (var i = 0; i < 4; i++)
        {
            StillMeshes();
            Moved1kMeshes();
            Moved100kMeshes();
        }
    }

    [GlobalCleanup]
    public void Dispose()
    {
        _meshes?.Clear();
        _world.Dispose();
        GC.SuppressFinalize(this);
    }

    private void Extract()
    {
        _meshes.Extract(_looks, _render, default, ++_frame, moves: true);
        _render.MoveToAreas();
    }

    [Benchmark(Description = "Extract 100k entity meshes, still")]
    public void StillMeshes() => Extract();

    /// <summary>Spread over all of them, so that every chunk has some.</summary>
    [Benchmark(Description = "Extract 100k entity meshes, 1k moved")]
    public void Moved1kMeshes()
    {
        for (var i = 0; i < Count; i += Count / 1_000)
            _world.Get<GlobalTransform>(_entities[i]).Row1.W += 0.01f;
        Extract();
    }

    [Benchmark(Description = "Extract 100k entity meshes, all moved")]
    public void Moved100kMeshes()
    {
        foreach (var chunk in _transforms)
            foreach (ref var transform in chunk.Column<GlobalTransform>())
                transform.Row1.W += 0.01f;
        Extract();
    }
}
