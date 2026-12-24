using System.Numerics;
using BenchmarkDotNet.Attributes;
using MainframeEngine.Ecs;

namespace MainframeEngine.Benchmarks;

/// <summary>
/// G2b's tile map frame cost (docs/2d/tile-maps.md): three full-screen layers of 16 px tiles (a 512 × 512 ground, a
/// sparse decoration layer, a y-sorted object layer) in a 1920 × 1080 view, scrolled every frame.
/// <see cref="TileLayersOfEntities"/> is one canvas frame build: chunk culling, the y-sort and the CPU vertex transform
/// of every visible tile (about 8 200 per full layer; ADR 0364).
/// </summary>
[MemoryDiagnoser]
public class TileMapBenchmarks : IDisposable
{
    private int _frame;
    private readonly World _entities = new();
    private readonly CanvasFrame _entityFrame = new();
    private EntityCanvas _canvas = null!;

    [GlobalSetup]
    public void Setup()
    {
        var source = new TileSetAtlasSource { Texture = Texture2D.FromPixels(64, 64, new byte[64 * 64 * 4]), UseTexturePadding = false };
        for (var y = 0; y < 4; y++)
            for (var x = 0; x < 4; x++)
                source.CreateTile(new Vector2I(x, y));
        var set = new TileSet();
        set.AddSource(source);

        var ground = new TileMap { TileSet = set };
        var decor = new TileMap { TileSet = set };
        var objects = new TileMap { TileSet = set, YSortEnabled = true };
        for (var y = 0; y < 512; y++)
            for (var x = 0; x < 512; x++)
            {
                ground.SetCell(new Vector2I(x, y), 0, new Vector2I((x * 7 + y) % 4, (x + y * 3) % 4));
                if ((x * 31 + y * 17) % 5 == 0)
                    decor.SetCell(new Vector2I(x, y), 0, new Vector2I(1, 2));
                if ((x * 13 + y * 7) % 11 == 0)
                    objects.SetCell(new Vector2I(x, y), 0, new Vector2I(3, 3));
            }

        foreach (var (layer, order) in new[] { (ground, 0), (decor, 1), (objects, 2) })
            _entities.Spawn(new LocalTransform2D(), new TileLayer(ResourceHandle.Of(layer)), new DrawOrder { Order = order });
        _canvas = new EntityCanvas(_entities);
        for (var i = 0; i < 60; i++)
            TileLayersOfEntities();
    }

    [GlobalCleanup]
    public void Dispose()
    {
        _entities.Dispose();
        GC.SuppressFinalize(this);
    }

    [Benchmark]
    public int TileLayersOfEntities()
    {
        _frame++;
        var canvas = Transform2D.FromTrs(new Vector2(-(_frame * 13 % 6000), -(_frame * 7 % 6000)), 0, Vector2.One);
        _entityFrame.Clear();
        _canvas.Gather(canvas, Transform2D.Identity, new Rect2(0, 0, 1920, 1080));
        _canvas.Append(_entityFrame, int.MaxValue, Vector4.One, canvas, null, 0);
        return _entityFrame.VertexCount;
    }
}
