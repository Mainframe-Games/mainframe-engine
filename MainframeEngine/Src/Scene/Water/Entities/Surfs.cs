using System.Numerics;

namespace MainframeEngine.Ecs;

/// <summary>
/// The simulated water of a world's <see cref="Surf"/>s (docs/worlds/surf.md). A system takes it as <c>Res&lt;Surfs&gt;</c>. The water of an entity is there once the ground under it is,
/// from the start of the frame after both were spawned; without a GPU it never is.
/// </summary>
public sealed class Surfs
{
    private const int MostQuads = 256;

    // Metres at the sides over which the ocean's waves turn into the simulated ones. Less than the band that is steered to them.
    internal const float Blend = 6f;

    // Metres below the still sea where there is no terrain.
    private const float NoGround = -10f;

    // Of a square that follows the camera: it moves in this share of its side.
    private const int MovesPerSide = 32;

    // Metres to the still sea. With no ground between them there is no surf, and the ocean draws the sea alone.
    private const float DeepestSurf = -6f;
    private const float HighestSurf = 1.5f;

    // The coarse ground around a square, for the colour of the ocean's shallows: metres between its heights, rows read in a frame, and the metres
    // the camera may be from its middle before it is read anew around the camera.
    private const float SurroundingSpacing = 4f;
    private const int SurroundingRows = 8;
    private const float SurroundingReach = 80f;

    // Where there is no terrain around it.
    private const float NoSeabed = -60f;

    private readonly World _world;
    private readonly Query _query;
    private readonly EntitySlots<Shown> _slots = new();
    private readonly Action<Shown> _release;
    private World3D? _world3D;
    private Vector3? _eye;
    private readonly List<SurfPress> _pressing = []; // with the places in the world

    internal Surfs(World world)
    {
        _world = world;
        _query = world.Query<Surf, LocalTransform>();
        _release = Drop;
    }

    /// <summary>The tree whose world it is, for the renderer.</summary>
    internal SceneTree? Tree { get; set; }

    /// <summary>The water of an entity.</summary>
    /// <param name="entity">The entity with the <see cref="Surf"/>.</param>
    /// <returns>Null when it has none or it is not there yet.</returns>
    public SurfWater? Of(Entity entity) =>
        _world.TryGet<Surf>(entity, out var surf) && _slots.IsOf(surf.Slot, entity) ? _slots[surf.Slot].Water : null;

    /// <summary>Where the cells of an entity's water are: the middle of the square at the level of the still sea, turned to its sides. It moves with <see cref="Surf.FollowCamera"/>.</summary>
    /// <param name="entity">The entity with the <see cref="Surf"/>.</param>
    /// <param name="place">In the world; it holds for the frame that was prepared last.</param>
    /// <returns>False when it has no water yet.</returns>
    public bool TryGetPlace(Entity entity, out Transform3D place)
    {
        place = Transform3D.Identity;
        if (Of(entity) is not { } water)
            return false;
        var it = _slots[_world.Get<Surf>(entity).Slot];
        place = it.Place;
        var moved = new Vector3(it.X, 0f, it.Z) * water.CellSize;
        place.Origin = Vector3.Transform(moved, it.Place.ToMatrix4x4());
        return true;
    }

    /// <summary>
    /// Has a round body press the sand around the camera in this frame: a foot, a wheel, a crate. It leaves a dent with a rim where it is lower than the ground of the terrain, at most
    /// 12 cm deep, in the layers with a <see cref="TerrainLayer.Porosity"/>. The tracks stay until a wave of the <see cref="Surf"/> washes them out or the camera is 16 m away.
    /// What floats (<see cref="Floating3D"/>) does it by itself while it is in the water. Call it in every frame in which the body touches the ground; 64 bodies count.
    /// </summary>
    /// <param name="from">The middle of one end, in the world.</param>
    /// <param name="to">Of the other; the same for a ball.</param>
    /// <param name="radius">In metres.</param>
    public void Press(Vector3 from, Vector3 to, float radius)
    {
        if (_pressing.Count < SurfTracks.Most && radius > 0f && _slots.InUse > 0)
            _pressing.Add(new SurfPress(from, radius, to, default, default));
    }

    /// <summary>The tracks of an entity's <see cref="Surf"/>; null while there are none.</summary>
    internal SurfTracks? TracksOf(Entity entity) => Of(entity) is null ? null : _slots[_world.Get<Surf>(entity).Slot].Tracks;

    /// <inheritdoc cref="Rivers.Sync"/>
    internal bool Sync(World3D world3D)
    {
        if ((_slots.InUse == 0 && _query.IsEmpty) || Tree?.Servers.Render is not { Vulkan: not null } render)
            return false;
        _world3D = world3D;
        _slots.Begin();
        foreach (var chunk in _query)
        {
            var rows = chunk.ReadColumn<Surf>();
            for (var i = 0; i < rows.Length; i++)
            {
                var entity = chunk.Entities[i];
                var slot = rows[i].Slot;
                if (!_slots.Meet(slot, entity))
                {
                    slot = _slots.Give(entity, static () => new Shown());
                    chunk.Column<Surf>()[i].Slot = slot;
                }

                var it = _slots[slot];
                (it.Owner, it.Given, it.Place) = (entity, rows[i], EntityPlace.Transform3D(chunk, i, world3D.OriginCell));
            }
        }

        _slots.TakeBack(_release);
        var spawned = false;
        for (var i = 1; i <= _slots.Last; i++)
        {
            if (_slots.Find(i) is not { } it)
                continue;
            var settings = it.Given.Settings;
            var ocean = _world.Oceans.Around(it.Place.Origin);
            if (it.Water is { } old && (old.Settings != settings || ocean is null != it.Ocean is null || (!it.Given.FollowCamera && (it.X != 0 || it.Z != 0))))
                Drop(it);
            it.Ocean = ocean;
            if (it.Water is null && FirstGround(it, settings) is { } ground)
            {
                it.Water = new SurfWater(render, settings, ground, default, inOcean: ocean is not null);
                it.Body.Report = it.Water.Report;
                if (ocean is not null)
                    continue;
                world3D.Water.Register(it.Body);
                var quads = Math.Min(settings.Cells, MostQuads);
                var sheet = new PlaneMesh { Size = new Vector2(settings.Size), SubdivideWidth = quads - 1, SubdivideDepth = quads - 1 };
                it.Sheet = Generated.Spawn(_world, it.Owner, LocalTransform.Identity,
                    new MeshInstance(ResourceHandle.Of<Mesh>(sheet), ResourceHandle.Of<Material>(it.Water.Material)) { CastsShadows = false, Visible = it.Given.Visible });
                spawned = true;
            }

            if (!it.Sheet.IsNull && _world.Read<MeshInstance>(it.Sheet).Visible != it.Given.Visible)
                _world.Get<MeshInstance>(it.Sheet).Visible = it.Given.Visible;
        }

        return spawned;
    }

    /// <summary>Lets the water run and gives it to the ocean to draw. Once a frame, when transforms are final.</summary>
    /// <param name="eye">Where the camera is.</param>
    /// <param name="delta">Seconds; 0 while the game is paused.</param>
    internal void Advance(Vector3? eye, float delta)
    {
        _eye = eye;
        if (_world3D is not { } world3D)
            return;
        var shown = default(SurfPatch);
        for (var i = 1; i <= _slots.Last; i++)
        {
            if (_slots.Find(i) is not { Water: { } water } it)
                continue;
            var across = Vector3.TransformNormal(Vector3.UnitX, it.Place.ToMatrix4x4());
            var axis = Vector2.Normalize(new Vector2(across.X, across.Z));
            if (it.Ocean is { } ocean)
            {
                var (movedX, movedZ) = it.Given.FollowCamera && eye is { } to ? Follow(it, axis, to, water.Settings) : default;
                var middle = Middle(it, axis, water.CellSize);
                water.FollowOcean(new OceanFrame(OceanWaves.Under(ocean.Material, world3D.ActiveEnvironment), middle, axis, Tree!.ShaderTime));
                ReadSurroundings(it, eye ?? new Vector3(middle.X, 0f, middle.Y));
                var rests = it.Given.FollowCamera && !it.HasShore;
                if (!rests && (movedX != 0 || movedZ != 0))
                    water.Move(movedX, movedZ, it.Ground);
                if (it.Given.Visible && shown.Cells is null)
                {
                    ocean.Surf = it.Body;
                    Track(it, water, rests, middle, axis, eye, delta, world3D);
                    var from = middle - new Vector2(world3D.RenderOrigin.X, world3D.RenderOrigin.Z);
                    shown = new SurfPatch(water.Shared, new Vector4(from, axis.X, axis.Y), new Vector4(rests ? 0f : water.Settings.Size, water.Settings.Cells, Blend, 1f),
                        it.Place.Origin.Y - world3D.RenderOrigin.Y,
                        new Vector4(it.Surroundings - new Vector2(world3D.RenderOrigin.X, world3D.RenderOrigin.Z), 1f / SurroundingSpacing, SurfWater.SurroundingHeights), ocean.Material,
                        it.Tracks?.Buffers, it.Tracks?.Place(world3D.RenderOrigin) ?? default);
                }

                if (rests)
                {
                    water.Tell(false, 0, 0);
                    water.Rest();
                    continue;
                }
            }

            var at = Middle(it, axis, water.CellSize);
            it.Body.Put(it.Place.Origin, axis, at, water.Settings.Size);
            foreach (ref readonly var body in _world.Floaters.Pressing)
                water.Press(body.Within(new Vector3(at.X, it.Place.Origin.Y, at.Y), axis));
            water.Tell(it.Body.IsAsked, it.X, it.Z);
            water.Advance(delta); // in a pause too: it has to be told that no step is due
        }

        world3D.Surf = shown;
        _pressing.Clear();
    }

    // What presses the sand, from the first body on.
    private void Track(Shown it, SurfWater water, bool rests, Vector2 middle, Vector2 axis, Vector3? eye, float delta, World3D world3D)
    {
        const float Weight = 0.03f; // metres that a body which floats sinks into the sand where it lies on it
        if (eye is not { } to)
            return;
        var floating = _world.Floaters.Pressing;
        if (it.Tracks is null)
        {
            if (_pressing.Count == 0 && !Any(floating))
                return;
            it.Tracks = new SurfTracks(Tree!.Servers.Render!, water);
        }

        it.Tracks.Follow(to, world3D.OriginCell);
        foreach (ref readonly var body in floating)
            Press(it.Tracks, body, Weight);
        foreach (var body in _pressing)
            Press(it.Tracks, body, 0f);
        it.Tracks.Advance(delta, rests ? null : water, middle, axis);

        bool Any(ReadOnlySpan<SurfPress> bodies)
        {
            foreach (ref readonly var body in bodies)
                if (MathF.Min(Above(body.From), Above(body.To)) - Weight < body.Radius)
                    return true;
            return false;
        }

        void Press(SurfTracks tracks, in SurfPress body, float sinks) =>
            tracks.Press(body.From with { Y = Above(body.From) - sinks }, body.To with { Y = Above(body.To) - sinks }, body.Radius);

        float Above(Vector3 place) => _world.Terrains.TryGetHeight(place.X, place.Z, out var ground) ? place.Y - ground : float.MaxValue;
    }

    internal void Clear()
    {
        _slots.Clear(_release);
        if (_world3D is { } world3D)
            world3D.Surf = default;
        _world3D = null;
    }

    private static Vector2 Middle(Shown it, Vector2 axis, float cellSize) =>
        new Vector2(it.Place.Origin.X, it.Place.Origin.Z) + it.X * cellSize * axis + it.Z * cellSize * new Vector2(-axis.Y, axis.X);

    // The cells by which the square moves to stay around the camera, with the ground at the new place. It lags behind by one move, so it does not go to and fro.
    private (int X, int Z) Follow(Shown it, Vector2 axis, Vector3 eye, in SurfSettings settings)
    {
        var cells = settings.Cells;
        var move = Math.Max(cells / MovesPerSide, 1);
        var away = (new Vector2(eye.X, eye.Z) - Middle(it, axis, settings.Size / cells)) * (cells / settings.Size / move);
        var (x, z) = ((int)Vector2.Dot(away, axis) * move, (int)Vector2.Dot(away, new Vector2(-axis.Y, axis.X)) * move);
        // Tiles of the ground may have come or gone.
        var sameGround = GroundsAround(Middle(it, axis, settings.Size / cells), settings.Size / 2f) == it.GroundsRead;
        if (sameGround && x == 0 && z == 0)
            return default;
        (it.X, it.Z) = (it.X + x, it.Z + z);
        if (sameGround)
            MoveGround(it, axis, x, z, settings);
        else
            ReadGround(it, axis, settings);
        it.GroundsRead = GroundsAround(Middle(it, axis, settings.Size / cells), settings.Size / 2f);
        var had = it.HasShore && sameGround;
        it.HasShore = IsShore(it.Ground);
        // Water that rested is not of this time: all of it begins anew.
        return had ? (x, z) : (cells, cells);
    }

    // The heights of the cells that stay are kept, for reading them from the terrain is what takes the time.
    private void MoveGround(Shown it, Vector2 axis, int movedX, int movedZ, in SurfSettings settings)
    {
        var cells = settings.Cells;
        Shift(it.Ground, cells, movedX, movedZ);
        var fresh = Math.Min(Math.Abs(movedX), cells);
        for (var z = 0; z < cells; z++)
        {
            if (z + movedZ < 0 || z + movedZ >= cells)
                Read(it, axis, z, 0, cells, settings);
            else
                Read(it, axis, z, movedX > 0 ? cells - fresh : 0, fresh, settings);
        }
    }

    /// <summary>Gives each cell the value of the one <paramref name="x"/> and <paramref name="z"/> further on. Those that would get theirs from outside keep any value.</summary>
    internal static void Shift(Span<float> values, int cells, int x, int z)
    {
        var stay = cells - Math.Abs(x);
        if (stay <= 0)
            return;
        for (var i = 0; i < cells; i++)
        {
            var to = z >= 0 ? i : cells - 1 - i; // no row is written before it was read
            var from = to + z;
            if (from >= 0 && from < cells)
                values.Slice(from * cells + Math.Max(x, 0), stay).CopyTo(values[(to * cells + Math.Max(-x, 0))..]);
        }
    }

    // A few rows a frame, and all of them at first. What is there stays in use until the new ground is complete.
    private void ReadSurroundings(Shown it, Vector3 eye)
    {
        const int Side = SurfWater.SurroundingHeights;
        const float Half = Side * SurroundingSpacing / 2f;
        var first = it.Heights.Length == 0;
        if (first)
            it.Heights = new float[Side * Side];
        if (it.RowsRead == Side)
        {
            var away = Vector2.Abs(new Vector2(eye.X, eye.Z) - it.Surroundings - new Vector2(Half));
            if (MathF.Max(away.X, away.Y) < SurroundingReach && GroundsAround(it.Surroundings + new Vector2(Half), Half) == it.GroundsAround)
                return;
            it.RowsRead = 0;
        }

        if (it.RowsRead == 0)
        {
            it.NextSurroundings = new Vector2(MathF.Round((eye.X - Half) / SurroundingSpacing), MathF.Round((eye.Z - Half) / SurroundingSpacing)) * SurroundingSpacing;
            it.GroundsAround = GroundsAround(it.NextSurroundings + new Vector2(Half), Half);
        }

        var until = first ? Side : it.RowsRead + SurroundingRows;
        for (; it.RowsRead < until; it.RowsRead++)
        {
            for (var x = 0; x < Side; x++)
            {
                var at = it.NextSurroundings + new Vector2(x, it.RowsRead) * SurroundingSpacing;
                it.Heights[it.RowsRead * Side + x] = _world.Terrains.TryGetHeight(at.X, at.Y, out var height) ? height - it.Place.Origin.Y : NoSeabed;
            }
        }

        if (it.RowsRead < Side)
            return;
        it.Surroundings = it.NextSurroundings;
        it.Water!.SetSurroundings(it.Heights);
    }

    private static bool IsShore(ReadOnlySpan<float> ground)
    {
        var (low, high) = (new Vector<float>(float.MaxValue), new Vector<float>(float.MinValue));
        var i = 0;
        for (; i <= ground.Length - Vector<float>.Count; i += Vector<float>.Count)
        {
            var heights = new Vector<float>(ground[i..]);
            (low, high) = (Vector.Min(low, heights), Vector.Max(high, heights));
        }

        var (lowest, highest) = (float.MaxValue, float.MinValue);
        for (var lane = 0; lane < Vector<float>.Count; lane++)
            (lowest, highest) = (MathF.Min(lowest, low[lane]), MathF.Max(highest, high[lane]));
        for (; i < ground.Length; i++)
            (lowest, highest) = (MathF.Min(lowest, ground[i]), MathF.Max(highest, ground[i]));
        return lowest < HighestSurf && highest > DeepestSurf;
    }

    // Above the still sea, by cell; null while there is no terrain under the middle, or none at all for a square that goes with the camera.
    private float[]? FirstGround(Shown it, in SurfSettings settings)
    {
        var across = Vector3.TransformNormal(Vector3.UnitX, it.Place.ToMatrix4x4());
        var axis = Vector2.Normalize(new Vector2(across.X, across.Z));
        (it.X, it.Z) = (0, 0);
        var follows = it.Given.FollowCamera && it.Ocean is not null;
        if (follows)
        {
            if (_eye is not { } eye || _world.Terrains.IsEmpty)
                return null;
            var move = Math.Max(settings.Cells / MovesPerSide, 1);
            var away = (new Vector2(eye.X, eye.Z) - Middle(it, axis, 0f)) * (settings.Cells / settings.Size / move);
            (it.X, it.Z) = ((int)Vector2.Dot(away, axis) * move, (int)Vector2.Dot(away, new Vector2(-axis.Y, axis.X)) * move);
        }
        else if (!_world.Terrains.TryGetHeight(it.Place.Origin.X, it.Place.Origin.Z, out _))
        {
            return null;
        }

        it.Ground = new float[settings.Cells * settings.Cells];
        ReadGround(it, axis, settings);
        it.GroundsRead = GroundsAround(Middle(it, axis, settings.Size / settings.Cells), settings.Size / 2f);
        it.HasShore = IsShore(it.Ground);
        return it.Ground;
    }

    private void ReadGround(Shown it, Vector2 axis, in SurfSettings settings)
    {
        for (var z = 0; z < settings.Cells; z++)
            Read(it, axis, z, 0, settings.Cells, settings);
    }

    /// <summary>At which of 5 × 5 places in a square there is a terrain, a bit each: the tiles of a streamed ground come after the camera is there, and what was read before is not of them.</summary>
    /// <param name="middle">The middle of the square.</param>
    /// <param name="reach">From there to its sides.</param>
    private uint GroundsAround(Vector2 middle, float reach)
    {
        var there = 0u;
        for (var i = 0; i < 25; i++)
        {
            var at = middle + new Vector2(i % 5 - 2, i / 5 - 2) * (reach / 2f);
            there |= _world.Terrains.At(at.X, at.Y) is null ? 0u : 1u << i;
        }

        return there;
    }

    // Heights of the terrain into a row of cells, from `first` on. The sea is no deeper for the simulation than where there is no terrain: its steps are too long for that.
    private void Read(Shown it, Vector2 axis, int z, int first, int count, in SurfSettings settings)
    {
        var (cells, cellSize) = (settings.Cells, settings.Size / settings.Cells);
        var start = Middle(it, axis, cellSize) + ((z + 0.5f) * cellSize - settings.Size / 2f) * new Vector2(-axis.Y, axis.X);
        for (var x = first; x < first + count; x++)
        {
            var at = start + ((x + 0.5f) * cellSize - settings.Size / 2f) * axis;
            it.Ground[z * cells + x] = _world.Terrains.TryGetHeight(at.X, at.Y, out var height) ? MathF.Max(height - it.Place.Origin.Y, NoGround) : NoGround;
        }
    }

    private void Drop(Shown it)
    {
        Generated.Despawn(_world, ref it.Sheet);
        if (it.Water is { } water)
        {
            ResourceHandle.Release(water.Material);
            water.Dispose();
        }

        it.Tracks?.Dispose();
        (it.Water, it.Tracks) = (null, null);
        it.Body.Report = null;
        _world3D?.Water.Unregister(it.Body);
        if (it.Ocean is { } ocean && ReferenceEquals(ocean.Surf, it.Body))
            ocean.Surf = null;
        (it.Heights, it.RowsRead) = ([], 0);
    }

    private sealed class Shown
    {
        public Entity Owner;
        public Surf Given;
        public Transform3D Place;
        public SurfWater? Water;
        public SurfTracks? Tracks;
        public Entity Sheet; // without an ocean
        public OceanSurface? Ocean;
        public readonly SurfBody Body = new();
        public float[] Ground = [];
        public int X; // cells from the entity to the middle, along its axes
        public int Z;
        public bool HasShore;
        public uint GroundsRead; // GroundsAround when Ground was read
        public uint GroundsAround; // and when Heights were
        public float[] Heights = []; // of the surroundings
        public Vector2 Surroundings; // the place of the first of them
        public Vector2 NextSurroundings;
        public int RowsRead;
    }
}
