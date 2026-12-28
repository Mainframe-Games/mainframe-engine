using System.Diagnostics;
using MainframeEngine.Ecs;

namespace MainframeEngine;

/// <content>Draws <see cref="Ecs.MeshInstance"/>s: the GPU side of their looks, and those that are drawn one by one.</content>
internal sealed unsafe partial class MeshRenderer : IEntityLooks
{
    void IEntityLooks.Update(EntityLook look)
    {
        look.Changed = false;
        var ready = look.Ready;
        look.Ready = Resolve(look);
        if (look.Ready && !look.Owner.IsNull)
            SyncSkin(look);
        look.Changed |= look.Ready != ready;
    }

    int IEntityLooks.SetOf(EntityLook look, bool mirrored) =>
        ((mirrored ? look.MirroredSet : look.Set) ?? AddSet(look, mirrored)).Slot;

    void IEntityLooks.Release(EntityLook look)
    {
        if (_disposed) // which has destroyed everything already
            return;
        ReleaseExpected(look);
        Release(look);
    }

    void IEntityLooks.Expect(EntityLook look)
    {
        if (look.ExpectedMesh is not null || look.Source is not { } mesh)
            return;
        look.ExpectedMesh = AcquireMesh(mesh);
        look.ExpectedMesh.Reserve();
    }

    private void ReleaseExpected(EntityLook look)
    {
        if (look.ExpectedMesh is { } mesh)
            ReleaseMesh(mesh);
        look.ExpectedMesh = null;
    }

    void IEntityLooks.Skin(EntityLook look)
    {
        if (look.Skin is not { } skin || look.Pose is not { JointCount: > 0 } pose)
            return;
        skin.Pose = pose;
        if (skin.DoneVersion == pose.Version && skin.DoneFrames >= 2) // this frame's vertices and those of the last are the same: they stay
            skin.LastFrame = CurrentFrame >> 16;
        else
            _skinner!.Queue(skin, CurrentFrame);
    }

    // The vertices of an entity's own that its skeleton moves.
    private void SyncSkin(EntityLook look)
    {
        var mesh = look.Gpu!;
        var skin = look.Skin ??= (_skinner ??= new MeshSkinner(_ctx)).Create(mesh, _nextMeshId++);
        look.Pose ??= new SkinState();
        if (skin.SourceGeneration == mesh.Generation)
            return;
        skin.SourceGeneration = mesh.Generation;
        skin.View.SyncFromSource();
        skin.DoneVersion = -1;
    }

    private RenderSet AddSet(EntityLook look, bool mirrored)
    {
        var set = AcquireSet(look.Skin?.View ?? look.Gpu!, look.Materials, look.Extras, mirrored);
        if (mirrored)
            look.MirroredSet = set;
        else
            look.Set = set;
        return set;
    }

    // Brings the look's mesh and materials up to date; false when there is nothing to draw.
    private bool Resolve(EntityLook look)
    {
        var mesh = look.Source;
        if (!ReferenceEquals(mesh, look.ResolvedMesh))
            Release(look);
        if (mesh is null)
            return false;

        if (look.Gpu is null)
        {
            var started = SceneLoadPacing.IsActive ? Stopwatch.GetTimestamp() : 0;
            if (started != 0 && (Stopwatch.GetElapsedTime(0, _creationTicks) >= LoadCreationBudget || LayersDecoding(look, mesh)))
            {
                _deferredCreations++;
                return false;
            }

            look.ResolvedMesh = mesh;
            look.Gpu = AcquireMesh(mesh);
            ReleaseExpected(look);
            var created = Refresh(look, mesh, look.Gpu);
            EndCreation(started);
            return created;
        }

        return Refresh(look, mesh, look.Gpu);
    }

    private bool Refresh(EntityLook look, Mesh mesh, MeshGpu gpu)
    {
        UpdateMesh(gpu, CurrentFrame);
        if (!gpu.HasGeometry)
            return false;
        var material = look.Material.Value;
        var overlay = look.Overlay.Value;
        if (look.ResolvedGeneration == gpu.Generation && look.ResolvedChainGeneration == Material.ChainGeneration
            && ReferenceEquals(look.ResolvedMaterial, material) && ReferenceEquals(look.ResolvedOverlay, overlay))
            return true;

        look.ResolvedChainGeneration = Material.ChainGeneration;
        _surfaceMaterials.Clear();
        for (var s = 0; s < gpu.Surfaces.Length; s++)
            _surfaceMaterials.Add(MaterialOf(material, mesh, s));
        var (materials, extras) = AcquireMaterials(overlay, mesh.Ground, ref look.FirstMaterials); // before the old ones go, so that shared ones stay
        ReleaseSets(look);
        ReleaseMaterials(look.Materials, look.Extras);
        (look.Materials, look.Extras) = (materials, extras);
        (look.ResolvedMaterial, look.ResolvedOverlay) = (material, overlay);
        look.ResolvedGeneration = gpu.Generation;
        look.MeshSlot = gpu.Slot;
        look.Bounds = gpu.Bounds;
        look.Changed = true;
        return true;
    }

    private static Material MaterialOf(Material? given, Mesh mesh, int surface) =>
        given is SurfaceMaterials each ? each.Of(mesh, surface) : given ?? mesh.GetSurfaceMaterial(surface) ?? StandardMaterial3D.Default;

    private void ReleaseSets(EntityLook look)
    {
        if (look.Set is { } set)
            ReleaseSet(set);
        if (look.MirroredSet is { } mirrored)
            ReleaseSet(mirrored);
        look.Set = look.MirroredSet = null;
    }

    private void Release(EntityLook look)
    {
        ReleaseSets(look);
        ReleaseMaterials(look.Materials, look.Extras);
        (look.Materials, look.Extras) = ([], []);
        if (look.Skin is { } skin)
            _skinner?.Release(skin);
        look.Skin = null;
        if (look.GpuMulti is { } multi)
            Release(multi);
        look.GpuMulti = null;
        if (look.Gpu is { } gpu)
            ReleaseMesh(gpu);
        look.Gpu = null;
        look.ResolvedMesh = null;
        look.ResolvedGeneration = -1;
    }

    private readonly ShadowReach _shadowReach = new();
    private readonly List<EntityMultiMeshes.Item> _nearMultis = [];
    private readonly List<MultiMeshRun> _runs = [];

    // The multimeshes of entities, for one view.
    private void AddMultiMeshes(EntityMultiMeshes multis, in ViewPass pass)
    {
        var origin = pass.View.Origin;
        var casts = pass.Lens.CollectCasters;
        if (casts)
            _shadowReach.Read(pass.Lights, pass.Lens.CameraPosition);
        PrepareAhead();
        if (_multiMeshes.Capacity < multis.Count) // so that the frame in which one is first drawn allocates nothing
            _multiMeshes.EnsureCapacity((int)System.Numerics.BitOperations.RoundUpToPowerOf2((uint)multis.Count));
        var left = int.MaxValue;
        while (multis.Fresh(ref left) is { } fresh)
            SyncMultiMesh(fresh.Look!, fresh.Given.Instances.Value!, fresh.Look!.Gpu!, fresh.Model, fresh.ObjectId, origin);
        _nearMultis.Clear();
        var far = multis.Near(pass.Lens.CameraPosition, casts ? _shadowReach : null, _nearMultis);
        Stats.Instances += far + _nearMultis.Count;
        Stats.OutOfRange += far;
        foreach (var item in _nearMultis)
        {
            var look = item.Look!;
            var multimesh = item.Given.Instances.Value!;
            var range = multimesh.Range;
            var ofGpu = multimesh.GpuInstances is not null; // its bounds are those of the source
            MultiMeshGpu? multi = null;
            if (ofGpu)
            {
                if (!multis.Update(item) || (multi = SyncMultiMesh(look, multimesh, look.Gpu!, item.Model, item.ObjectId, origin)) is null)
                    continue;
            }

            var bounds = multi?.WorldBounds ?? multimesh.GetAabb().Transform(item.Model);
            var inRange = VisibilityRange.Holds(System.Numerics.Vector3.Distance(pass.Lens.CameraPosition, bounds.Center), item.Range.Begin, item.Range.End)
                && range?.IsDrawn(pass.Lens.CameraPosition, item.Model, bounds) != false;
            var hasShadowRange = range?.HasShadowRange == true;
            var passes = casts && item.Given.CastsShadows && !(range is not null && item.ShadowIsFar)
                ? CasterPasses(item.Given.ShadowCasterLod, hasShadowRange ? range!.Casts(pass.Lens.CameraPosition, item.Model, bounds) : inRange)
                : (byte)0;
            if (multi is null)
            {
                // What is not seen is not on the GPU: the instances of a large world, relative to its origin, would all have to be written again when that moves.
                if (passes == 0 && !inRange)
                {
                    Stats.OutOfRange++;
                    continue;
                }

                if (passes == 0 && !pass.Lens.Frustum.Intersects(bounds))
                {
                    Stats.Culled++;
                    continue;
                }

                if (!multis.Update(item) || (multi = SyncMultiMesh(look, multimesh, look.Gpu!, item.Model, item.ObjectId, origin)) is null)
                    continue;
            }

            PrepareMaterials(look.Materials, look.Extras, CurrentFrame);
            var drawn = new InstanceLook
            {
                ObjectId = item.ObjectId,
                Materials = look.Materials,
                Extras = look.Extras,
                CasterPasses = passes,
                ShadowRange = hasShadowRange,
            };
            var (mirrored, scale) = (IsMirrored(item.Model), LodSelection.MaxScale(item.Model));
            _runs.Clear();
            // The coarse shadow passes take every instance, whatever its distance.
            if (range is null || ofGpu || multi.Count != multimesh.InstanceCount || (passes & CoarsePasses) != 0
                || !range.Split(pass.Lens.CameraPosition, pass.Lens.Frustum, item.Model, passes != 0, _runs))
            {
                AddInstance(pass, drawn, look.Gpu!, item.Model, bounds, multi, mirrored, inRange, new System.Numerics.Vector2(1f, 0f), scale, item.Given.LodBias);
                continue;
            }

            foreach (var run in _runs)
                AddInstance(pass, run.Casts ? drawn : drawn with { CasterPasses = 0 }, look.Gpu!, item.Model, run.Bounds, multi, mirrored, run.IsDrawn, new System.Numerics.Vector2(1f, 0f), scale,
                    item.Given.LodBias, run: run);
        }
    }

    // An entity's instance that is not in a batch: a blended material, one that fades, or one that faces the camera. colourOnly: its shadow is in one.
    private void AddFromRow(int row, in RenderInstance instance, bool colourOnly, in ViewPass pass)
    {
        var set = _setTable[instance.Set]!;
        var model = Culling.Rows.Model(row);
        var bounds = Culling.Rows.Bounds(row);
        var faces = (instance.Flags & RenderInstanceFlags.FacesCamera) != 0;
        if (faces)
        {
            model = Billboard.Face(model, pass.Entities!.FacesAt(instance.Slot), pass.ViewMatrix);
            bounds = set.Mesh.Bounds.Transform(model);
        }

        ref readonly var range = ref Culling.Rows.Range(row);
        var distance = System.Numerics.Vector3.Distance(pass.Lens.CameraPosition, bounds.Center);
        var inRange = colourOnly || VisibilityRange.Holds(distance, range.Begin, range.End);
        var fades = inRange && !colourOnly && (instance.Flags & RenderInstanceFlags.Fades) != 0;
        var fade = fades ? pass.Entities!.RangeAt(instance.Slot).FadeAt(distance) : new System.Numerics.Vector2(1f, 0f);
        PrepareMaterials(set.Materials, set.Extras, CurrentFrame);
        var look = new InstanceLook
        {
            ObjectId = instance.ObjectId,
            Materials = set.Materials,
            Extras = set.Extras,
            CasterPasses = !colourOnly && pass.Lens.CollectCasters && (instance.Flags & RenderInstanceFlags.CastsShadows) != 0
                ? CasterPasses(instance.CasterLod, inRange)
                : (byte)0,
            FacesCamera = faces,
        };
        AddInstance(pass, look, set.Mesh, model, bounds, null, set.Mirrored, inRange, fade, range.MaxScale, range.LodBias, row);
    }
}
