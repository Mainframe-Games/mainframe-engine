using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine.Tests.Rendering.Meshes;

/// <summary>#374: <see cref="MeshInstance"/>s of entities in the render world, beside those of nodes.</summary>
public sealed class EntityMeshesTests : IDisposable
{
    // Counts looks as the renderer does, without a GPU.
    private sealed class Looks : IEntityLooks
    {
        private readonly Dictionary<EntityLook, int> _places = [];
        private readonly HashSet<Mesh> _changed = [];

        public HashSet<Mesh> NotLoaded { get; } = [];
        public int Count => _places.Count;

        public void Change(Mesh mesh) => _changed.Add(mesh);

        public List<EntityLook> Updated { get; } = [];

        public void Update(EntityLook look)
        {
            Updated.Add(look);
            _places.TryAdd(look, _places.Count);
            var ready = look.Source is { } mesh && !NotLoaded.Contains(mesh);
            look.Changed = ready != look.Ready || (look.Source is { } known && _changed.Contains(known));
            look.Ready = ready;
            if (!ready)
                return;
            if (!look.Owner.IsNull)
                look.Pose ??= new SkinState();
            look.Bounds = look.Source!.Bounds;
            look.MeshSlot = _places[look];
        }

        public int SetOf(EntityLook look, bool mirrored) => _places[look] * 2 + (mirrored ? 1 : 0);

        public List<EntityLook> Skinned { get; } = [];

        public void Skin(EntityLook look) => Skinned.Add(look);

        public void Release(EntityLook look) => Assert.True(_places.Remove(look) || !look.Ready); // one out of reach was never updated

        public List<Mesh?> ExpectedMeshes { get; } = [];

        public void Expect(EntityLook look)
        {
            if (look.ExpectedMesh is null)
                ExpectedMeshes.Add(look.Source);
        }

        public List<Material> Expected { get; } = [];

        public void Expect(Material material) => Expected.Add(material);

        public void Forget(Material material) => Assert.True(Expected.Remove(material));

        public void EndFrame()
        {
            _changed.Clear();
            Skinned.Clear();
            Updated.Clear();
        }
    }

    private readonly World _world = new();
    private readonly RenderWorld _render = new();
    private readonly EntityMeshes _meshes;
    private readonly Looks _looks = new();
    private readonly BoxMesh _box = new();
    private readonly BoxMesh _large = new() { Size = new Vector3(4f) };
    private uint _frame;

    public EntityMeshesTests() => _meshes = new EntityMeshes(_world);

    public void Dispose()
    {
        _meshes.Clear();
        _world.Dispose();
    }

    private Entity Spawn(Vector3 position, Mesh? mesh = null) =>
        _world.Spawn(new LocalTransform(position), default(GlobalTransform), new MeshInstance(ResourceHandle.Of(mesh ?? _box)));

    // As the renderer does for a view.
    private List<EntityMultiMeshes.Item> Shown(Vector3 camera = default, ShadowReach? shadows = null)
    {
        var near = new List<EntityMultiMeshes.Item>();
        _meshes.Multis.Near(camera, shadows, near);
        return near.FindAll(_meshes.Multis.Update);
    }

    [Fact]
    public void AMultiMeshIsShownWithALookOfItsOwn()
    {
        var grass = new MultiMesh { Mesh = _box, InstanceCount = 3 };
        Assert.False(_meshes.Any);
        var near = _world.Spawn(new LocalTransform(new Vector3(1, 2, 3)), default(GlobalTransform), new MultiMeshInstance(ResourceHandle.Of(grass)), new VisibilityRange(0f, 50f));
        var far = _world.Spawn(new LocalTransform(new Vector3(9, 0, 0)), new MultiMeshInstance(ResourceHandle.Of(grass)));
        Assert.True(_meshes.Any);
        Frame();
        Assert.Equal(2, Shown().Count);
        Assert.Equal(2, _looks.Count);
        Assert.Equal(0, _render.Count);
        var shown = Shown().Single(item => item.ObjectId == (EntityMeshes.ObjectIdBit | (uint)near.Index));
        Assert.Equal(new Vector3(1, 2, 3), shown.Model.Translation);
        Assert.Equal(50f, shown.Range.End);

        _world.Get<MultiMeshInstance>(near).Visible = false;
        _world.Get<MultiMeshInstance>(far).Material = ResourceHandle.Of<Material>(new StandardMaterial3D());
        Frame();
        Assert.Equal((uint)far.Index, Assert.Single(Shown()).ObjectId & ~EntityMeshes.ObjectIdBit);
        Assert.Equal(2, _looks.Count); // the look with the old material is gone

        grass.Mesh = null;
        Frame();
        Assert.Empty(Shown());

        _world.Despawn(near);
        _world.Despawn(far);
        Frame();
        Assert.Equal(0, _looks.Count);
        Assert.False(_meshes.Any);
    }

    private sealed class Between(Aabb bounds, float begin, float end) : IMultiMeshRange
    {
        public float End { get; set; } = end;
        public int Asked { get; private set; }
        public MultiMeshReach Reach
        {
            get
            {
                Asked++;
                return new MultiMeshReach(bounds, begin, End);
            }
        }

        public bool HasShadowRange => false;

        public bool IsDrawn(Vector3 camera, in Matrix4x4 model, in Aabb around) => true;

        public bool Casts(Vector3 camera, in Matrix4x4 model, in Aabb around) => true;
    }

    [Fact]
    public void TheRendererKnowsTheMaterialsOfMultiMeshesOutOfReach()
    {
        var (bark, other) = (new StandardMaterial3D(), new StandardMaterial3D());
        var trees = new MultiMesh { Mesh = _box, InstanceCount = 3, Range = new Between(new Aabb(new Vector3(-1f), new Vector3(1f)), 10f, 50f) };
        var entity = _world.Spawn(new LocalTransform(new Vector3(100, 0, 0)), new MultiMeshInstance(ResourceHandle.Of(trees), ResourceHandle.Of<Material>(bark)));
        Frame();
        Assert.Empty(Shown());
        Assert.Equal([bark], _looks.Expected);

        _world.Get<MultiMeshInstance>(entity).Material = ResourceHandle.Of<Material>(other);
        Frame();
        Assert.Equal([other], _looks.Expected);
        _world.Despawn(entity);
        Frame();
        Assert.Empty(_looks.Expected);
    }

    [Fact]
    public void TheRendererKnowsWhatMayGrowOnATerrain()
    {
        var (grass, fern) = (new StandardMaterial3D(), new StandardMaterial3D());
        var data = new TerrainData { FoliageTypes = [new FoliageType { Mesh = _box, Material = grass }, new FoliageType { Mesh = _box, Material = fern }] };
        var terrain = _world.Spawn(LocalTransform.Identity, new global::MainframeEngine.Ecs.Terrain(ResourceHandle.Of(data)));
        var world3D = new World3D();
        _world.Terrains.Sync(world3D);
        Frame();
        Assert.Equal([grass, fern], _looks.Expected);
        Frame();
        Assert.Equal(2, _looks.Expected.Count);
        _world.Despawn(terrain);
        _world.Terrains.Sync(world3D);
        Frame();
        Assert.Empty(_looks.Expected);
    }

    [Fact]
    public void TheRendererKnowsTheMeshesOfMultiMeshesOutOfReachAndOfWhatMayGrow()
    {
        var plant = new BoxMesh();
        var trees = new MultiMesh { Mesh = _box, InstanceCount = 3, Range = new Between(new Aabb(new Vector3(-1f), new Vector3(1f)), 10f, 50f) };
        _world.Spawn(new LocalTransform(new Vector3(100, 0, 0)), new MultiMeshInstance(ResourceHandle.Of(trees)));
        _world.Spawn(LocalTransform.Identity, new global::MainframeEngine.Ecs.Terrain(ResourceHandle.Of(new TerrainData { FoliageTypes = [new FoliageType { Mesh = plant }] })));
        _world.Terrains.Sync(new World3D());
        Frame();
        Assert.Empty(Shown());
        Assert.Contains(_box, _looks.ExpectedMeshes);
        Assert.Contains(plant, _looks.ExpectedMeshes);
        var count = _looks.ExpectedMeshes.Count;
        Frame();
        Assert.Equal(count, _looks.ExpectedMeshes.Count);
    }

    [Fact]
    public void MultiMeshesOutOfReachCostNothing()
    {
        var range = new Between(new Aabb(new Vector3(-1f), new Vector3(1f)), 10f, 50f);
        var trees = new MultiMesh { Mesh = _box, InstanceCount = 3, Range = range };
        var entity = _world.Spawn(new LocalTransform(new Vector3(100, 0, 0)), new MultiMeshInstance(ResourceHandle.Of(trees)) { ShadowCasterLod = ShadowCasterLod.Coarse });
        Frame();
        Assert.Empty(Shown()); // 99 m away
        Assert.Equal(0, _looks.Count);
        Assert.Single(Shown(new Vector3(52, 0, 0)));
        Assert.Empty(Shown(new Vector3(48, 0, 0)));
        Assert.Single(Shown(new Vector3(90, 0, 0))); // the far corners are 11 m away
        Assert.Empty(Shown(new Vector3(95, 0, 0)));

        var asked = range.Asked;
        Frame();
        Frame();
        Assert.Equal(asked, range.Asked);

        range.End = 200f;
        _world.Get<MultiMeshInstance>(entity).CastsShadows = true; // whoever changes the range says so
        Frame();
        Assert.Single(Shown());

        _world.Get<LocalTransform>(entity).Translation = new Vector3(300, 0, 0);
        Frame();
        Assert.Empty(Shown());

        var lights = new LightEnvironment();
        lights.DirectionalLights.Add(new DirectionalLight { Direction = new Vector3(-1, -1, 0), CastsShadows = true, MaxShadowDistance = 50f });
        var shadows = new ShadowReach();
        shadows.Read(lights, default);
        Assert.Empty(Shown(default, shadows)); // its shadow falls at x = 300
        _world.Get<LocalTransform>(entity).Translation = new Vector3(300, 300, 0);
        Frame();
        Assert.Single(Shown(default, shadows)); // from up there it falls on the camera
        _world.Get<LocalTransform>(entity).Translation = new Vector3(-300, -300, 0);
        Frame();
        Assert.Empty(Shown(default, shadows)); // behind it, seen from the sun

        _world.Despawn(entity);
        Frame();
        Assert.Equal(0, _looks.Count);
        Assert.Equal(0, _meshes.Multis.Count);
    }

    [Fact]
    public void WhatFacesTheCameraHasBoundsThatHoldItAnyWayItIsTurned()
    {
        var sign = _world.Spawn(new LocalTransform(new Vector3(5, 0, 0), Quaternion.Identity, new Vector3(2f)), new MeshInstance(ResourceHandle.Of<Mesh>(new QuadMesh { Size = new Vector2(3f, 4f) })), new FacesCamera());
        Frame();
        var row = Rows().Values.Single();
        Assert.True((row.Instance.Flags & RenderInstanceFlags.FacesCamera) != 0);
        Assert.Equal(BillboardMode.Enabled, _meshes.FacesAt(row.Instance.Slot));
        Assert.Equal(new Vector3(0, -5, -5), row.Bounds.Min);
        Assert.Equal(new Vector3(10, 5, 5), row.Bounds.Max);

        _world.Get<FacesCamera>(sign).Mode = BillboardMode.Disabled;
        Frame();
        row = Rows().Values.Single();
        Assert.False((row.Instance.Flags & RenderInstanceFlags.FacesCamera) != 0);
        Assert.Equal(new Vector3(8, 4, 0), row.Bounds.Max);

        _world.Get<FacesCamera>(sign).Mode = BillboardMode.FixedY;
        Frame();
        _world.Remove<FacesCamera>(sign);
        Frame();
        Assert.Equal(new Vector3(8, 4, 0), Rows().Values.Single().Bounds.Max);
    }

    private void Frame(JobScheduler? jobs = null, WorldCell origin = default)
    {
        Extract(jobs, origin);
        _looks.EndFrame();
    }

    private void Extract(JobScheduler? jobs = null, WorldCell origin = default)
    {
        _world.PropagateTransforms(jobs);
        _meshes.Extract(_looks, _render, origin, ++_frame, moves: true, jobs);
        _render.MoveToAreas();
    }

    private Dictionary<uint, (RenderInstance Instance, Matrix4x4 Model, Matrix4x4 Previous, Aabb Bounds, RenderRange Range)> Rows()
    {
        var rows = new Dictionary<uint, (RenderInstance, Matrix4x4, Matrix4x4, Aabb, RenderRange)>();
        foreach (var chunk in _render.Instances)
            for (var i = 0; i < chunk.Count; i++)
                rows.Add(chunk.ReadColumn<RenderInstance>()[i].ObjectId, (chunk.ReadColumn<RenderInstance>()[i], chunk.ReadColumn<RenderModel>()[i].Value,
                    chunk.ReadColumn<RenderPreviousModel>()[i].Value, chunk.ReadColumn<RenderBounds>()[i].World, chunk.ReadColumn<RenderRange>()[i]));
        return rows;
    }

    private (RenderInstance Instance, Matrix4x4 Model, Matrix4x4 Previous, Aabb Bounds, RenderRange Range) RowOf(Entity entity) =>
        Rows()[EntityMeshes.ObjectIdBit | (uint)entity.Index];

    private bool IsDrawn(Entity entity) =>
        Rows().TryGetValue(EntityMeshes.ObjectIdBit | (uint)entity.Index, out var row) && (row.Instance.Flags & RenderInstanceFlags.Ready) != 0;

    [Fact]
    public void AnEntityIsDrawnWhereItIs()
    {
        var entity = Spawn(new Vector3(1, 2, 3));
        _world.Get<LocalTransform>(entity).Scale = new Vector3(2f);
        Frame();

        var row = RowOf(entity);
        Assert.Equal(RenderInstanceFlags.Visible | RenderInstanceFlags.Ready | RenderInstanceFlags.CastsShadows, row.Instance.Flags);
        Assert.Equal(Matrix4x4.CreateScale(2f) * Matrix4x4.CreateTranslation(1, 2, 3), row.Model);
        Assert.Equal(row.Model, row.Previous);
        Assert.Equal(new Vector3(0, 1, 2), row.Bounds.Min);
        Assert.Equal(new Vector3(2, 3, 4), row.Bounds.Max);
        Assert.Equal(2f, row.Range.MaxScale);
        Assert.Equal(1f, row.Range.LodBias);
    }

    [Fact]
    public void WhatMovesHasMotionForOneFrame()
    {
        var entity = Spawn(Vector3.Zero);
        var still = Spawn(new Vector3(5, 0, 0));
        Frame();
        _world.Get<LocalTransform>(entity).Translation = new Vector3(0, 0, 1);
        Frame();

        var row = RowOf(entity);
        Assert.Equal(_frame, row.Instance.MovedFrame);
        Assert.Equal(Matrix4x4.Identity, row.Previous);
        Assert.Equal(Matrix4x4.CreateTranslation(0, 0, 1), row.Model);
        Assert.Equal(1u, RowOf(still).Instance.MovedFrame);
    }

    [Fact]
    public void AnAttachedEntityFollowsItsParent()
    {
        var parent = _world.Spawn(new LocalTransform(new Vector3(10, 0, 0)), default(GlobalTransform));
        var child = _world.Spawn(new LocalTransform(new Vector3(0, 1, 0)), default(GlobalTransform), new Parent(parent), new MeshInstance(ResourceHandle.Of<Mesh>(_box)));
        Frame();
        Assert.Equal(new Vector3(10, 1, 0), RowOf(child).Model.Translation);

        _world.Get<LocalTransform>(parent).Translation = new Vector3(20, 0, 0);
        Frame();
        Assert.Equal(new Vector3(20, 1, 0), RowOf(child).Model.Translation);
    }

    [Fact]
    public void CellsCountFromTheOrigin()
    {
        var entity = _world.Spawn(new LocalTransform(new Vector3(1, 0, 0)), default(GlobalTransform), new WorldCell(100, 0, 0), new MeshInstance(ResourceHandle.Of<Mesh>(_box)));
        Frame(origin: new WorldCell(99, 0, 0));
        Assert.Equal(new Vector3(65, 0, 0), RowOf(entity).Model.Translation);
        Frame(origin: new WorldCell(100, 0, 0)); // nobody wrote the entity
        Assert.Equal(new Vector3(1, 0, 0), RowOf(entity).Model.Translation);
    }

    [Fact]
    public void HidingAndShowingDrawAtRest()
    {
        var entity = Spawn(Vector3.Zero);
        Frame();
        _world.Get<MeshInstance>(entity).Visible = false;
        Frame();
        Assert.False(IsDrawn(entity));

        _world.Get<LocalTransform>(entity).Translation = Vector3.UnitX;
        Frame();
        _world.Get<MeshInstance>(entity).Visible = true;
        Frame();
        var row = RowOf(entity);
        Assert.True(IsDrawn(entity));
        Assert.Equal(Vector3.UnitX, row.Model.Translation);
        Assert.Equal(row.Model, row.Previous);
    }

    [Fact]
    public void TheSettingsReachTheCulling()
    {
        var entity = Spawn(Vector3.Zero);
        Frame();
        var set = RowOf(entity).Instance.Set;

        ref var instance = ref _world.Get<MeshInstance>(entity);
        instance.CastsShadows = false;
        instance.LodBias = 3f;
        instance.ShadowCasterLod = ShadowCasterLod.Coarse;
        instance.Mesh = ResourceHandle.Of<Mesh>(_large);
        _world.Add(entity, new VisibilityRange(10f, 50f) { EndMargin = 5f });
        Frame();

        var row = RowOf(entity);
        Assert.Equal(RenderInstanceFlags.Visible | RenderInstanceFlags.Ready | RenderInstanceFlags.HasRange | RenderInstanceFlags.Fades, row.Instance.Flags);
        Assert.Equal(ShadowCasterLod.Coarse, row.Instance.CasterLod);
        Assert.NotEqual(set, row.Instance.Set);
        Assert.Equal(new Vector3(2f), row.Bounds.Max);
        Assert.Equal((10f, 55f, 3f, 0f, 45f), (row.Range.Begin, row.Range.End, row.Range.LodBias, row.Range.WholeBegin, row.Range.WholeEnd));

        _world.Remove<VisibilityRange>(entity);
        Frame();
        Assert.Equal((0f, 0f), (RowOf(entity).Range.Begin, RowOf(entity).Range.End));
        Assert.Equal(1, _looks.Count);
    }

    [Fact]
    public void AMirroredEntityHasASetOfItsOwn()
    {
        var entity = Spawn(Vector3.Zero);
        Frame();
        var set = RowOf(entity).Instance.Set;
        _world.Get<LocalTransform>(entity).Scale = new Vector3(-1, 1, 1);
        Frame();
        Assert.Equal(set + 1, RowOf(entity).Instance.Set);
        Assert.NotEqual(RenderInstanceFlags.None, RowOf(entity).Instance.Flags & RenderInstanceFlags.Mirrored);
        _world.Get<LocalTransform>(entity).Scale = Vector3.One;
        Frame();
        Assert.Equal(set, RowOf(entity).Instance.Set);
    }

    [Fact]
    public void AMeshThatIsNotThereYetIsDrawnLater()
    {
        _looks.NotLoaded.Add(_box);
        var entity = Spawn(Vector3.UnitY);
        Frame();
        Assert.False(IsDrawn(entity));

        _looks.NotLoaded.Clear();
        Frame();
        Assert.True(IsDrawn(entity));
        Assert.Equal(Vector3.UnitY, RowOf(entity).Model.Translation);
    }

    [Fact]
    public void AMeshThatChangesIsReadAgain()
    {
        var entity = Spawn(Vector3.Zero);
        var other = Spawn(Vector3.Zero, _large);
        Frame();
        var otherBounds = RowOf(other).Bounds;
        _box.Size = new Vector3(8f);
        _looks.Change(_box);
        Frame();
        Assert.Equal(new Vector3(4f), RowOf(entity).Bounds.Max);
        Assert.Equal(otherBounds, RowOf(other).Bounds);
    }

    [Fact]
    public void AMeshThatNobodyShowsIsLeftUntilSomebodyDoes()
    {
        var shown = Spawn(Vector3.Zero);
        var hidden = Spawn(Vector3.UnitX, _large);
        var alsoHidden = Spawn(Vector3.UnitZ, _large);
        _world.Get<MeshInstance>(hidden).Visible = false;
        _world.Get<MeshInstance>(alsoHidden).Visible = false;
        Extract();
        Assert.Equal(2, _looks.Updated.Count); // also the hidden one is made at once, so that it is there when it is shown
        _looks.EndFrame();

        Extract();
        Assert.Same(_box, Assert.Single(_looks.Updated).Source);
        _looks.EndFrame();

        _large.Size = new Vector3(8f); // while nobody looks
        _looks.Change(_large);
        Frame();
        _world.Get<MeshInstance>(shown).Visible = false; // as a terrain changes the level of a chunk
        _world.Get<MeshInstance>(hidden).Visible = true;
        Extract();
        Assert.Contains(_looks.Updated, look => look.Source == _large); // in the frame in which it is drawn, not in the one after
        _looks.EndFrame();
        Assert.Equal((false, true, false), (IsDrawn(shown), IsDrawn(hidden), IsDrawn(alsoHidden)));
        Assert.Equal(new Vector3(5f, 4f, 4f), RowOf(hidden).Bounds.Max);

        Extract();
        Assert.Same(_large, Assert.Single(_looks.Updated).Source);
        _looks.EndFrame();
        _world.Get<MeshInstance>(alsoHidden).Visible = true;
        Frame();
        _world.Despawn(hidden); // the other still shows it
        Frame();
        Extract();
        Assert.Same(_large, Assert.Single(_looks.Updated).Source);
        _looks.EndFrame();
        _world.Despawn(alsoHidden);
        _world.Despawn(shown);
        Frame();
        Assert.Equal(0, _looks.Count);
    }

    // As when a tile of a terrain comes with the levels of all its chunks: what is seen is there at once, and the rest does not hold up the frame.
    [Fact]
    public void HiddenMeshesComeAFewAFrame()
    {
        var hidden = Enumerable.Range(0, 30).Select(i => Spawn(new Vector3(i, 0f, 0f), new BoxMesh())).ToArray();
        foreach (var entity in hidden)
            _world.Get<MeshInstance>(entity).Visible = false;
        var shown = Enumerable.Range(0, 10).Select(i => Spawn(new Vector3(i, 5f, 0f), new BoxMesh())).ToArray();

        Frame();
        Assert.All(shown, entity => Assert.True(IsDrawn(entity)));
        Assert.InRange(_looks.Count, 11, 20);

        var before = _looks.Count;
        _world.Get<MeshInstance>(hidden[29]).Visible = true;
        Frame();
        Assert.True(IsDrawn(hidden[29])); // in the frame in which it is shown
        Assert.InRange(_looks.Count, before + 1, before + 6);

        for (var i = 0; i < 10; i++)
            Frame();
        Assert.Equal(40, _looks.Count);
        Assert.Equal(11, shown.Concat(hidden).Count(IsDrawn));
    }

    [Fact]
    public void AHiddenMeshIsLookedAtUntilItIsReady()
    {
        _looks.NotLoaded.Add(_box);
        var entity = Spawn(Vector3.Zero);
        _world.Get<MeshInstance>(entity).Visible = false;
        Frame();
        Extract();
        Assert.Single(_looks.Updated);
        _looks.EndFrame();
        _looks.NotLoaded.Clear();
        Frame();
        Extract();
        Assert.Empty(_looks.Updated);
    }

    [Fact]
    public void WhatIsGoneIsNotDrawn()
    {
        var despawned = Spawn(Vector3.Zero);
        var removed = Spawn(Vector3.Zero);
        var replaced = Spawn(Vector3.Zero);
        var kept = Spawn(Vector3.Zero, _large);
        Frame();
        Assert.Equal((4, 4, 2), (_meshes.Count, _render.Count, _looks.Count));

        _world.Despawn(despawned);
        _world.Remove<MeshInstance>(removed);
        _world.Remove<MeshInstance>(replaced);
        _world.Add(replaced, new MeshInstance(ResourceHandle.Of<Mesh>(_large)));
        Frame();
        Assert.Equal((2, 2, 1), (_meshes.Count, _render.Count, _looks.Count));
        Assert.True(IsDrawn(replaced) && IsDrawn(kept));

        _world.Despawn(replaced);
        _world.Despawn(kept);
        Assert.True(_meshes.Any); // there is something to take away
        Frame();
        Assert.Equal((0, 0, 0), (_meshes.Count, _render.Count, _looks.Count));
        Assert.False(_meshes.Any);
    }

    [Fact]
    public void ACopyOfAnEntityHasARowOfItsOwn()
    {
        var entity = Spawn(Vector3.Zero);
        Frame();
        var copy = _world.Spawn(new LocalTransform(Vector3.UnitZ), default(GlobalTransform), _world.Read<MeshInstance>(entity));
        Frame();
        Assert.Equal(2, _render.Count);
        Assert.Equal(Vector3.Zero, RowOf(entity).Model.Translation);
        Assert.Equal(Vector3.UnitZ, RowOf(copy).Model.Translation);
    }

    [Fact]
    public void APickFindsTheEntity()
    {
        var tree = new SceneTree(new ServerRegistry());
        var entity = tree.World.Spawn(new LocalTransform(Vector3.Zero), new MeshInstance(ResourceHandle.Of<Mesh>(_box)));
        var pick = ObjectIdPicker.ResultOf(PickResult.IdOf(entity), tree.World);
        Assert.True(pick.Hit);
        Assert.Equal(entity, pick.Entity);

        tree.World.Despawn(entity);
        Assert.Equal(Entity.Null, ObjectIdPicker.ResultOf(PickResult.IdOf(entity), tree.World).Entity);
        tree.Shutdown();
    }

    [Fact]
    public void ManyMoveOnAnyNumberOfWorkersAlike()
    {
        const int count = 5_000;
        var random = new Random(374);
        var entities = new Entity[count];
        for (var i = 0; i < count; i++)
            entities[i] = Spawn(new Vector3(random.NextSingle() * 3000f, 0f, random.NextSingle() * 3000f), i % 3 == 0 ? _large : _box);
        using var jobs = new JobScheduler(3, "Entity meshes test");
        Frame(jobs);

        for (var frame = 0; frame < 5; frame++)
        {
            foreach (var entity in entities.AsSpan(frame * 700, 1500))
            {
                ref var local = ref _world.Get<LocalTransform>(entity);
                local.Translation += new Vector3(random.NextSingle() * 400f, 0f, 0f);
                local.Scale.X = -local.Scale.X;
            }

            Frame(jobs);
        }

        var rows = Rows();
        Assert.Equal(count, rows.Count);
        for (var i = 0; i < count; i++)
        {
            var row = rows[EntityMeshes.ObjectIdBit | (uint)entities[i].Index];
            var local = _world.Read<LocalTransform>(entities[i]);
            Assert.Equal(local.Translation, row.Model.Translation);
            Assert.Equal(local.Scale.X < 0f, (row.Instance.Flags & RenderInstanceFlags.Mirrored) != 0);
            Assert.Equal((i % 3 == 0 ? _large : _box).Bounds.Transform(row.Model), row.Bounds);
        }

        for (var i = 0; i < count; i += 2)
            _world.Despawn(entities[i]);
        Frame(jobs);
        rows = Rows();
        Assert.Equal(count / 2, rows.Count);
        for (var i = 0; i < count; i++)
            Assert.Equal(i % 2 == 1, rows.ContainsKey(EntityMeshes.ObjectIdBit | (uint)entities[i].Index));
    }

    [Fact]
    public void MovingAllocatesNothing()
    {
        for (var i = 0; i < 3_000; i++)
            Spawn(new Vector3(i % 50, 0f, i / 50));
        using var jobs = new JobScheduler(2, "Entity meshes test");
        var query = _world.Query<LocalTransform>();
        void Move()
        {
            foreach (var chunk in query)
                foreach (ref var local in chunk.Column<LocalTransform>())
                    local.Translation.Y += 0.01f;
            Frame(jobs);
        }

        for (var i = 0; i < 3; i++)
            Move();
        Assert.Equal(0, AllocationGate.SmallestWindow(Move, () => jobs.WorkerAllocatedBytes));
    }

    private static ArrayMesh Bar() // three units long, its upper half on the second bone
    {
        var mesh = new ArrayMesh();
        mesh.AddSurface(new MeshSurface
        {
            Positions = [new Vector3(0f, 0f, 0f), new Vector3(1f, 0f, 0f), new Vector3(0f, 3f, 0f)],
            Normals = [Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitZ],
            UVs = [Vector2.Zero, Vector2.UnitX, Vector2.UnitY],
            Indices = [0, 1, 2],
            Joints = [0, 0, 0, 0, 0, 0, 0, 0, 1, 0, 0, 0],
            Weights = [Vector4.UnitX, Vector4.UnitX, Vector4.UnitX],
        });
        return mesh;
    }

    [Fact]
    public void ASkinnedMeshIsBoundedByItsPose()
    {
        var rig = new Rig { BoneNames = ["A", "B"], BoneParents = [-1, 0], BoneRests = [Transform3D.Identity, new Transform3D(Basis.Identity, Vector3.UnitY)] };
        var mesh = new MeshInstance(ResourceHandle.Of<Mesh>(Bar()));
        var skeletons = new Entity[2];
        var meshes = new Entity[2];
        for (var i = 0; i < 2; i++)
        {
            skeletons[i] = _world.Spawn(new LocalTransform(new Vector3(10f * i, 0f, 0f)), default(GlobalTransform), new Skeleton(ResourceHandle.Of(rig)));
            meshes[i] = _world.Spawn(new LocalTransform(Vector3.Zero), default(GlobalTransform), mesh, new Skinned(skeletons[i]), new Parent(skeletons[i]));
        }

        Frame();
        Assert.Equal(2, _looks.Count); // one each, their vertices differ
        var id = EntityMeshes.ObjectIdBit | (uint)meshes[1].Index;
        Assert.Equal(new Vector3(10f, 3f, 0f), Rows()[id].Bounds.Max with { X = 10f });

        _world.Skeletons.PoseOf(skeletons[1])!.SetPosition(1, new Vector3(0f, 5f, 0f)); // four up
        Frame();
        Assert.Equal(7f, Rows()[id].Bounds.Max.Y, 4);
        Assert.Equal(3f, Rows()[EntityMeshes.ObjectIdBit | (uint)meshes[0].Index].Bounds.Max.Y, 4);

        _world.Despawn(skeletons[1]); // the mesh stays as it was bent
        _world.Remove<Parent>(meshes[1]);
        Frame();
        Assert.Equal(7f, Rows()[id].Bounds.Max.Y, 4);

        _world.Remove<Skinned>(meshes[1]);
        Frame();
        Assert.Equal(3f, Rows()[id].Bounds.Max.Y, 4);
        _world.Despawn(meshes[0]);
        Frame();
        Assert.Equal(1, _looks.Count);
    }
}
