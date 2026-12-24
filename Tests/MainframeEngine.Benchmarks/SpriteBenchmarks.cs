using System.Numerics;
using BenchmarkDotNet.Attributes;
using MainframeEngine.Ecs;

namespace MainframeEngine.Benchmarks;

/// <summary>
/// The canvas's frame with sprites of entities (ADR 0362): 10,000 in a 1920 × 1080 view, moved each frame and sorted by their height, and 100,000 of
/// which a tenth is seen.
/// </summary>
[MemoryDiagnoser]
public class SpriteBenchmarks : IDisposable
{
    private readonly World _world = new();
    private readonly World _wide = new();
    private readonly CanvasFrame _frame = new();
    private EntityCanvas _canvas = null!;
    private EntityCanvas _wideCanvas = null!;
    private float _time;

    [GlobalSetup]
    public void Setup()
    {
        var random = new Random(1);
        var texture = Texture2D.FromPixels(64, 64, new byte[64 * 64 * 4]);
        for (var i = 0; i < 10_000; i++)
        {
            var at = new Vector2(random.Next(1920), random.Next(1080));
            _world.Spawn(new LocalTransform2D(at), new Sprite(ResourceHandle.Of(texture)) { Region = new Rect2(i % 4 * 16, 0, 16, 16) }, new DrawOrder { Sort = DepthSort.ByY });
        }

        for (var i = 0; i < 100_000; i++)
        {
            _wide.Spawn(new LocalTransform2D(new Vector2(random.Next(19200), random.Next(1080))), new Sprite(ResourceHandle.Of(texture)) { Region = new Rect2(i % 4 * 16, 0, 16, 16) },
                new DrawOrder { Sort = DepthSort.ByY });
        }

        (_canvas, _wideCanvas) = (new EntityCanvas(_world), new EntityCanvas(_wide));
        for (var i = 0; i < 60; i++)
        {
            Entities10k();
            Entities100kTenthSeen();
        }
    }

    [GlobalCleanup]
    public void Dispose()
    {
        _world.Dispose();
        _wide.Dispose();
        GC.SuppressFinalize(this);
    }

    [Benchmark]
    public int Entities10k() => Frame(_world, _canvas);

    [Benchmark]
    public int Entities100kTenthSeen() => Frame(_wide, _wideCanvas);

    private int Frame(World world, EntityCanvas canvas)
    {
        _time += 0.01f;
        var by = MathF.Sin(_time);
        foreach (var chunk in world.Query<LocalTransform2D>())
        {
            foreach (ref var place in chunk.Column<LocalTransform2D>())
                place.Translation.Y += by;
        }

        _frame.Clear();
        canvas.Gather(Transform2D.Identity, Transform2D.Identity, new Rect2(0, 0, 1920, 1080));
        canvas.Append(_frame, int.MaxValue, Vector4.One, Transform2D.Identity, null, 0);
        return _frame.VertexCount;
    }
}
