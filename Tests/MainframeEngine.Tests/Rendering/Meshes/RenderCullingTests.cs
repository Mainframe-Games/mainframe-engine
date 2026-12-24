using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine.Tests.Rendering.Meshes;

/// <summary>#362: culling in slices on the workers finds and places what a plain loop over the rows does.</summary>
public sealed class RenderCullingTests() : RenderCullingCases(size: 200f, areas: false);

/// <summary>#441: the same in a world of 1.2 km whose chunks hold one area each, so that whole chunks are skipped.</summary>
public sealed class RenderCullingInAreasTests() : RenderCullingCases(size: 1200f, areas: true);

public abstract class RenderCullingCases : IDisposable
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
    private readonly List<Entity> _rows = [];
    private readonly Random _random = new(362);
    private readonly float _size;
    private readonly bool _areas;

    // Sets 0 and 1 have one surface, 2 has two (one casts), 3 levels of detail, 4 is blended.
    private static RenderSetInfo Info(int set) => set switch
    {
        2 => new RenderSetInfo { Draws = [[], []], Casters = [[]], Levels = 1 },
        3 => new RenderSetInfo { Draws = [Levels], Casters = [Levels], Levels = 3 },
        BlendedSet => new RenderSetInfo { Draws = [[]], Casters = [[]], Levels = 1, OneByOne = true },
        _ => new RenderSetInfo { Draws = [[]], Casters = [[]], Levels = 1 },
    };

    protected RenderCullingCases(float size, bool areas)
    {
        _size = size;
        _areas = areas;
        _culling = new RenderCulling(_jobs);
        for (var set = 0; set < Sets; set++)
            _culling.SetInfo(set, Info(set));
        for (var i = 0; i < Count; i++)
        {
            _rows.Add(_world.Add(i, (uint)i + 1));
            _items.Add(null!);
            Place(i);
        }

        if (areas)
            _world.MoveToAreas();
    }

    // Puts an instance somewhere with something to draw. With areas, half of the world has neither ranges nor what faces the camera, and in a
    // part all have ranges: the chunks that can be skipped.
    private void Place(int index)
    {
        var random = _random;
        var row = _rows[index];
        var model = Matrix4x4.CreateTranslation((random.NextSingle() - 0.5f) * _size, random.NextSingle() * 5f, (random.NextSingle() - 0.5f) * _size);
        var varied = !_areas || model.M41 > 0f && model.M43 > 0f;
        var allRanged = _areas && model.M41 > 0f && model.M43 < 0f;
        var bounds = new Aabb(-Vector3.One, Vector3.One).Transform(model);
        var flags = random.Next(10) switch
        {
            0 => RenderInstanceFlags.None,
            1 when varied => RenderInstanceFlags.Visible | RenderInstanceFlags.Ready | RenderInstanceFlags.FacesCamera,
            1 or 2 or 3 => RenderInstanceFlags.Visible | RenderInstanceFlags.Ready,
            _ => RenderInstanceFlags.Visible | RenderInstanceFlags.Ready | RenderInstanceFlags.CastsShadows,
        };
        var range = new RenderRange { LodBias = 1f, MaxScale = 1f, WholeEnd = float.PositiveInfinity };
        if (varied && random.Next(4) == 0 || allRanged)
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
        if (_world.Write(row, model, bounds, range, 1, moves: false))
            _world.AddStrays([row]);
        ref var instance = ref _world.Instance(row);
        instance.Set = set;
        instance.Flags = flags;
        instance.CasterLod = (ShadowCasterLod)random.Next(allRanged && model.M43 < -_size / 4f ? 2 : 3);
        _items[index] = new Item(set, model, bounds, range, flags, instance.CasterLod, instance.ObjectId);
    }

    /// <summary>Some instances go elsewhere, some leave, and the areas follow in one of two frames.</summary>
    private void Change(int repeat)
    {
        for (var i = 0; i < 300; i++)
            Place(_random.Next(_items.Count));
        for (var i = 0; i < 50; i++)
        {
            var index = _random.Next(_items.Count);
            _world.Remove(_rows[index]);
            _rows.RemoveAt(index);
            _items.RemoveAt(index);
        }

        if (_areas && repeat % 2 == 0)
            _world.MoveToAreas();
    }

    public void Dispose()
    {
        _jobs.Dispose();
        GC.SuppressFinalize(this);
    }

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

    private static bool Faces(Item item) => (item.Flags & RenderInstanceFlags.FacesCamera) != 0;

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
        for (var repeat = 0; repeat < 4; repeat++)
        {
            var seen = _items.Where(i => IsDrawn(i) && !Faces(i) && !IsFading(i, lens.CameraPosition)).ToList();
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
            Assert.Equal(_items.Count(i => Faces(i) || IsDrawn(i) && IsFading(i, lens.CameraPosition)), rows.Count(r => !r.ColourOnly));

            var casters = seen.Where(i => (i.Flags & RenderInstanceFlags.CastsShadows) != 0
                && MeshRenderer.CasterPasses(i.CasterLod, InRange(i, lens.CameraPosition)) != 0).ToList();
            Assert.Equal(casters.Count, _culling.CasterCount);
            Assert.Equal(casters.Aggregate(Aabb.Empty, (box, i) => box.Merge(i.Bounds)), _culling.CasterBounds);
            _culling.Release();
            Change(repeat);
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
        _culling.Release();
        var light = new Vector3(20f, 30f, 0f);
        var projection = Matrix4x4.CreateLookAt(light, new Vector3(20f, 0f, 1f), Vector3.UnitY)
            * Matrix4x4.CreateOrthographicOffCenter(-size, size, -size, size, 100f, -100f);
        var pass = new ShadowPass { Coarse = coarse, Frustum = new Frustum(projection), LightPosition = light, LightRange = range };
        var mask = coarse ? MeshRenderer.CoarsePasses : MeshRenderer.FinePasses;
        var expected = _items.Where(i => IsDrawn(i) && !Faces(i) && (i.Flags & RenderInstanceFlags.CastsShadows) != 0 && !IsFading(i, lens.CameraPosition)
                && (MeshRenderer.CasterPasses(i.CasterLod, InRange(i, lens.CameraPosition)) & mask) != 0 && pass.Frustum.Intersects(i.Bounds)
                && (range == 0f || MeshRenderer.SphereIntersects(i.Bounds, light, range)))
            .SelectMany(i => Expected(i, Info(i.Set).Casters, lens)).Order(StringComparer.Ordinal).ToList();
        Assert.NotEmpty(expected);

        for (var repeat = 0; repeat < 2; repeat++)
        {
            _culling.CullCasters(_world, lens, pass);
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
    public void ABoxInsideTheFrustumHasEverythingInItInside()
    {
        var frustum = Lens().Frustum;
        var random = new Random(441);
        var inside = 0;
        for (var i = 0; i < 2000; i++)
        {
            var center = new Vector3((random.NextSingle() - 0.5f) * 120f, random.NextSingle() * 20f, (random.NextSingle() - 0.5f) * 120f);
            var half = new Vector3(random.NextSingle() * 12f);
            var box = new Aabb(center - half, center + half);
            var corners = Enumerable.Range(0, 8).Select(c => center + half * new Vector3((c & 1) * 2 - 1, (c & 2) - 1, (c & 4) / 2 - 1));
            var contains = frustum.Contains(box);
            Assert.Equal(corners.All(c => frustum.Contains(c)), contains);
            inside += contains ? 1 : 0;
        }

        Assert.InRange(inside, 50, 1950);
        Assert.False(frustum.Contains(Aabb.Empty));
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
