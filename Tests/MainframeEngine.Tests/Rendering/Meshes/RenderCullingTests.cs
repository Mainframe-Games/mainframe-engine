using System.Numerics;

namespace MainframeEngine.Tests.Rendering.Meshes;

/// <summary>#362: culling in slices on the workers finds and places what a plain loop over the rows does.</summary>
public sealed class RenderCullingTests : IDisposable
{
    private const int Count = 9_000;
    private const int Sets = 5;
    private const int BlendedSet = 4;

    private static readonly LodRange[] Levels = [new(default, 0.01f), new(default, 0.05f)];

    private sealed record Item(int Set, Matrix4x4 Model, Aabb Bounds, RenderRange Range, RenderInstanceFlags Flags, ShadowCasterLod CasterLod, uint ObjectId);

    private readonly RenderWorld _world = new();
    private readonly JobScheduler _jobs = new(0, "Culling test");
    private readonly RenderCulling _culling;
    private readonly List<Item> _items = [];

    // Sets 0 and 1 have one surface, 2 has two (one casts), 3 levels of detail, 4 is blended.
    private static RenderSetInfo Info(int set) => set switch
    {
        2 => new RenderSetInfo { Draws = [[], []], Casters = [[]], Levels = 1 },
        3 => new RenderSetInfo { Draws = [Levels], Casters = [Levels], Levels = 3 },
        BlendedSet => new RenderSetInfo { Draws = [[]], Casters = [[]], Levels = 1, OneByOne = true },
        _ => new RenderSetInfo { Draws = [[]], Casters = [[]], Levels = 1 },
    };

    public RenderCullingTests()
    {
        _culling = new RenderCulling(_jobs);
        for (var set = 0; set < Sets; set++)
            _culling.SetInfo(set, Info(set));
        var random = new Random(362);
        for (var i = 0; i < Count; i++)
        {
            var node = new MeshInstance3D();
            _world.Add(node);
            var model = Matrix4x4.CreateTranslation((random.NextSingle() - 0.5f) * 200f, random.NextSingle() * 5f, (random.NextSingle() - 0.5f) * 200f);
            var bounds = new Aabb(-Vector3.One, Vector3.One).Transform(model);
            var flags = random.Next(10) switch
            {
                0 => RenderInstanceFlags.None,
                1 => RenderInstanceFlags.Visible | RenderInstanceFlags.PerFrame,
                2 or 3 => RenderInstanceFlags.Visible | RenderInstanceFlags.Ready,
                _ => RenderInstanceFlags.Visible | RenderInstanceFlags.Ready | RenderInstanceFlags.CastsShadows,
            };
            var range = new RenderRange { LodBias = 1f, MaxScale = 1f, WholeEnd = float.PositiveInfinity };
            if (random.Next(4) == 0)
            {
                flags |= RenderInstanceFlags.HasRange;
                range.End = 60f;
                if (random.Next(2) == 0)
                {
                    flags |= RenderInstanceFlags.Fades;
                    range.WholeEnd = 50f;
                }
            }

            var set = random.Next(Sets);
            _world.Write(node, model, bounds, range, 1, moves: false);
            ref var instance = ref _world.Instance(node);
            instance.Set = set;
            instance.Flags = flags;
            instance.CasterLod = (ShadowCasterLod)random.Next(3);
            _items.Add(new Item(set, model, bounds, range, flags, instance.CasterLod, instance.ObjectId));
        }
    }

    public void Dispose() => _jobs.Dispose();

    private static CullLens Lens()
    {
        var camera = new Vector3(0f, 10f, 40f);
        var projection = DepthConvention.Reverse(Matrix4x4.CreatePerspectiveFieldOfView(1f, 16f / 9f, 0.1f, 150f));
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

    private static bool IsDrawn(Item item) => (item.Flags & RenderInstanceFlags.Ready) != 0;

    private static bool InRange(Item item, Vector3 camera) => (item.Flags & RenderInstanceFlags.HasRange) == 0
        || Vector3.Distance(camera, item.Bounds.Center) < item.Range.End;

    private static bool IsFading(Item item, Vector3 camera) => (item.Flags & RenderInstanceFlags.Fades) != 0 && InRange(item, camera)
        && Vector3.Distance(camera, item.Bounds.Center) > 50f;

    private static List<string> Expected(Item item, LodRange[][] draws, in CullLens lens)
    {
        var lines = new List<string>();
        for (var d = 0; d < draws.Length; d++)
            lines.Add($"{item.Set}.{d}.{LodSelection.Select(draws[d], lens.AllowedError(item.Bounds, item.Range))} {item.ObjectId} {item.Model}");
        return lines;
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(7)]
    public void AViewSeesWhatEveryRowSays(int workers)
    {
        _jobs.WorkerCount = workers;
        var lens = Lens();
        for (var repeat = 0; repeat < 3; repeat++)
        {
            var seen = _items.Where(i => IsDrawn(i) && !IsFading(i, lens.CameraPosition)).ToList();
            var inView = seen.Where(i => InRange(i, lens.CameraPosition) && lens.Frustum.Intersects(i.Bounds)).ToList();
            var placed = PlaceView(lens, out var batches);

            Assert.True(_culling.SliceCount > 1, "one slice tests no threads");
            Assert.Equal(_items.Count(IsDrawn), _culling.Instances);
            Assert.Equal(seen.Count(i => !InRange(i, lens.CameraPosition)), _culling.OutOfRange);
            Assert.Equal(seen.Count(i => InRange(i, lens.CameraPosition)) - inView.Count, _culling.Culled);
            Assert.Equal(inView.Where(i => i.Set != BlendedSet).SelectMany(i => Expected(i, Info(i.Set).Draws, lens)).Order(StringComparer.Ordinal),
                Lines(batches, placed, _culling.Rows).Order(StringComparer.Ordinal));

            var rows = Enumerable.Range(0, _culling.SliceCount).SelectMany(s => _culling.OneByOne(s).ToArray()).ToList();
            Assert.Equal(inView.Count(i => i.Set == BlendedSet), rows.Count(r => r.ColourOnly));
            Assert.Equal(_items.Count(i => (i.Flags & RenderInstanceFlags.PerFrame) != 0 || IsDrawn(i) && IsFading(i, lens.CameraPosition)), rows.Count(r => !r.ColourOnly));

            var casters = seen.Where(i => (i.Flags & RenderInstanceFlags.CastsShadows) != 0
                && MeshRenderer.CasterPasses(i.CasterLod, InRange(i, lens.CameraPosition)) != 0).ToList();
            Assert.Equal(casters.Count, _culling.CasterCount);
            Assert.Equal(casters.Aggregate(Aabb.Empty, (box, i) => box.Merge(i.Bounds)), _culling.CasterBounds);
            _culling.Release();
        }
    }

    [Theory]
    [InlineData(0, false, 0f, 25f)]
    [InlineData(3, false, 0f, 25f)]
    [InlineData(3, true, 0f, 500f)]
    [InlineData(7, false, 40f, 500f)]
    public void AShadowPassDrawsTheCastersItCovers(int workers, bool coarse, float range, float size)
    {
        _jobs.WorkerCount = workers;
        var lens = Lens();
        _culling.CullView(_world, lens);
        Aabb[] slices = [];
        _culling.CopyCasterBounds(ref slices);
        _culling.Release();
        var light = new Vector3(20f, 30f, 0f);
        var projection = Matrix4x4.CreateLookAt(light, new Vector3(20f, 0f, 1f), Vector3.UnitY)
            * Matrix4x4.CreateOrthographicOffCenter(-size, size, -size, size, 100f, -100f);
        var pass = new ShadowPass { Coarse = coarse, Frustum = new Frustum(projection), LightPosition = light, LightRange = range };
        var mask = coarse ? MeshRenderer.CoarsePasses : MeshRenderer.FinePasses;
        var expected = _items.Where(i => IsDrawn(i) && (i.Flags & RenderInstanceFlags.CastsShadows) != 0 && !IsFading(i, lens.CameraPosition)
                && (MeshRenderer.CasterPasses(i.CasterLod, InRange(i, lens.CameraPosition)) & mask) != 0 && pass.Frustum.Intersects(i.Bounds)
                && (range == 0f || MeshRenderer.SphereIntersects(i.Bounds, light, range)))
            .SelectMany(i => Expected(i, Info(i.Set).Casters, lens)).Order(StringComparer.Ordinal).ToList();
        Assert.NotEmpty(expected);

        foreach (var bounds in new[] { slices, null })
        {
            _culling.CullCasters(_world, lens, pass, bounds);
            var batches = _culling.Batches.ToArray();
            for (var i = batches.Length - 1; i >= 0; i--)
                if (batches[i].Count > 0)
                    _culling.Order(i, (ulong)(batches[i].Set * 100 + batches[i].Lod));
            var order = _culling.AssignOrdered(out var count).ToArray();
            var instances = new MeshInstanceData[count];
            unsafe
            {
                fixed (MeshInstanceData* target = instances)
                    _culling.PlaceCasters(target);
            }

            Assert.Equal(order.OrderBy(i => batches[i].Set).ThenBy(i => batches[i].Lod), order);
            batches = _culling.Batches.ToArray();
            var end = 0;
            foreach (var index in order) // one after another, so that equal draws can be joined
            {
                Assert.Equal(end, batches[index].First);
                end += batches[index].Count;
            }

            Assert.Equal(expected, batches.SelectMany(b => instances.AsSpan(b.First, b.Count).ToArray().Select(i => $"{b.Set}.{b.Draw}.{b.Lod} {i.ObjectId} {i.Model}"))
                .Order(StringComparer.Ordinal));
            _culling.Release();
        }
    }

    [Fact]
    public void ThePlacesDoNotDependOnTheWorkers()
    {
        var lens = Lens();
        var alone = PlaceView(lens, out _);
        _culling.Release();
        _jobs.WorkerCount = 7;
        for (var repeat = 0; repeat < 5; repeat++)
        {
            Assert.Equal(alone, PlaceView(lens, out _));
            _culling.Release();
        }
    }

    private unsafe PlacedInstance[] PlaceView(in CullLens lens, out RenderBatch[] batches)
    {
        _culling.CullView(_world, lens);
        var placed = new PlacedInstance[_culling.Assign()];
        fixed (PlacedInstance* target = placed)
            _culling.PlaceView(target, null);
        batches = _culling.Batches.ToArray();
        return placed;
    }

    private static IEnumerable<string> Lines(RenderBatch[] batches, PlacedInstance[] placed, RenderRows rows) =>
        batches.SelectMany(b => placed.AsSpan(b.First, b.Count).ToArray().Select(i => $"{b.Set}.{b.Draw}.{b.Lod} {rows.Instance(i.Row).ObjectId} {rows.Model(i.Row)}"));
}
