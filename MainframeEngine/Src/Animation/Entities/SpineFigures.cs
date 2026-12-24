using System.Numerics;
using System.Runtime.InteropServices;
using Silk.NET.Vulkan;
using Spine;

namespace MainframeEngine.Ecs;

/// <summary>
/// The skeletons of a world's <see cref="SpineFigure"/>s (docs/2d/spine-of-entities.md). A system takes it as <c>Res&lt;SpineFigures&gt;</c>; it is in every world of
/// a scene tree. Animations go on just before <see cref="Schedule.PostUpdate"/>, and once transforms are final the vertices are made, both on the job workers.
/// </summary>
public sealed class SpineFigures : IJobChunk, IRenderResourceOwner
{
    private const int PerChunk = 4; // a skeleton takes some 20 microseconds
    private const int VertexCapacity = 1024; // to begin with; SpineBoy has about 500
    private const int KeptFrames = 600; // that an export stays in memory after its last figure

    private static readonly ProfilerMarker s_marker = new("Spine figures");

    private readonly World _world;
    private readonly Query _figures;
    private readonly EntitySlots<Figure> _slots = new();
    private readonly Dictionary<object, SpineExport> _exports = []; // by folder, or by SpineSkeletonDataResource
    private readonly HashSet<(string Folder, StringName Name)> _reported = [];
    private readonly Action<Figure> _release;
    private readonly List<Row> _rows = [];
    private Figure[] _running = new Figure[16];
    private int _runningCount;
    private bool _builds;
    private bool _advanced; // in this frame
    private int _casters;
    private long _frame;
    private RenderServer? _server;
    private World3D? _world3D;

    internal SpineFigures(World world)
    {
        _world = world;
        _figures = world.Query<SpineFigure>();
        _release = Release;
    }

    /// <summary>One entity's skeleton and what it plays.</summary>
    private sealed class Figure
    {
        public Entity Owner;
        public SpineExport? Export;
        public Spine.Skeleton Skeleton = null!;
        public AnimationState State = null!;
        public SpineRenderer? Renderer;
        public SpineCanvas? Canvas; // instead of a renderer, in 2D
        public CanvasDrawList? List;
        public TrackEntry? Entry; // of the component's clip, on track 0
        public StringName Name;
        public StringName Skin;
        public float Delta;
        public bool Completes;
        public readonly List<string> Events = [];

        // For the vertices.
        public float ZSpacing;
        public float Threshold;
        public Spine.Physics Physics;
        public Matrix4x4 Model;
        public float Scale; // on the canvas
    }

    /// <summary>A figure in one frame.</summary>
    private struct Row
    {
        public SpineRenderer Renderer;
        public Matrix4x4 Model;
        public Matrix4x4 ShadowModel;
        public BillboardMode Billboard;
        public float Distance;
        public bool Casts;
    }

    /// <summary>Exports in memory, for tests.</summary>
    internal int ExportCount => _exports.Count;

    /// <summary>Entities with a skeleton, for tests.</summary>
    internal int Count => _slots.InUse;

    /// <summary>Whether anything is drawn.</summary>
    internal bool Any => _rows.Count > 0;

    /// <summary>Whether anything casts a shadow.</summary>
    internal bool HasCasters => _casters > 0;

    /// <summary>
    /// The Spine skeleton of an entity: its bones, slots and attachments. A system in <see cref="Schedule.PostUpdate"/> can turn bones after the animations; where the
    /// bones are is worked out after it. Each skeleton may be used by one thread at a time.
    /// </summary>
    /// <param name="entity">The entity with the <see cref="SpineFigure"/>.</param>
    /// <returns>Null when it has none, its export could not be loaded, or it was spawned since the last frame.</returns>
    public Spine.Skeleton? SkeletonOf(Entity entity) => Find(entity)?.Skeleton;

    /// <summary>
    /// What an entity plays, for what the component does not say: more tracks, mix times. Track 0 is the component's, so set <see cref="SpineFigure.Clip"/> for it.
    /// Its listeners are called on a job worker.
    /// </summary>
    /// <param name="entity">The entity with the <see cref="SpineFigure"/>.</param>
    /// <returns>Null as for <see cref="SkeletonOf"/>.</returns>
    public AnimationState? StateOf(Entity entity) => Find(entity)?.State;

    /// <summary>The vertices of an entity as they are drawn, for tests.</summary>
    internal SpineRenderer? RendererOf(Entity entity) => Find(entity)?.Renderer;

    private Figure? Find(Entity entity) =>
        _world.TryGet<SpineFigure>(entity, out var figure) && _slots.IsOf(figure.Slot, entity) && _slots[figure.Slot] is { Export: not null } found ? found : null;

    // ── The animations, before PostUpdate ──────────────────────────────────────

    /// <summary>Plays on by <paramref name="delta"/> seconds.</summary>
    /// <param name="delta">Seconds.</param>
    /// <param name="jobs">The workers; null for the shared ones.</param>
    internal void Advance(float delta, JobScheduler? jobs = null)
    {
        _advanced = true;
        _runningCount = 0;
        _slots.Begin();
        foreach (var chunk in _figures)
        {
            var figures = chunk.ReadColumn<SpineFigure>();
            for (var i = 0; i < figures.Length; i++)
            {
                if (!_slots.Meet(figures[i].Slot, chunk.Entities[i]))
                {
                    var slot = _slots.Give(chunk.Entities[i], static () => new Figure());
                    chunk.Column<SpineFigure>()[i].Slot = slot;
                    _slots[slot].Owner = chunk.Entities[i];
                }

                var running = _slots[figures[i].Slot];
                if (!Load(running, figures[i].Model.Value is not { } model ? null : model.Data ?? (object)model.Folder))
                    continue;
                if (NeedsWrite(running, figures[i]))
                    Start(running, ref chunk.Column<SpineFigure>()[i]);
                Set(running, figures[i], delta);
                if (_runningCount == _running.Length)
                    Array.Resize(ref _running, _runningCount * 2);
                _running[_runningCount++] = running;
            }
        }

        _slots.TakeBack(_release);
        if (_runningCount == 0)
            return;
        Run(jobs, builds: false);
        for (var i = 0; i < _runningCount; i++)
            Report(_running[i]);
        Array.Clear(_running, 0, _runningCount);
    }

    // Has the skeleton of the export in a folder or a resource; false when there is none.
    private bool Load(Figure figure, object? source)
    {
        if (figure.Export is { } known && known.Source.Equals(source))
            return true;
        Release(figure);
        if (source is null or "")
            return false;
        if (!_exports.TryGetValue(source, out var export))
        {
            export = SpineExport.Load(source);
            _exports.Add(source, export);
        }

        export.UsedIn = _frame;
        if (export.Data is null)
            return false; // it was said when it was loaded
        export.Figures++;
        Create(figure, export);
        return true;
    }

    // Apart from Load, as a method with lambdas over its arguments allocates each time it is called.
    private static void Create(Figure figure, SpineExport export)
    {
        figure.Export = export;
        figure.Skeleton = new Spine.Skeleton(export.Data!);
        figure.Skeleton.SetSkin(export.Data!.DefaultSkin);
        figure.State = new AnimationState(export.Mixes!);
        figure.State.Event += (_, e) => figure.Events.Add(e.Data.Name);
        figure.State.Complete += entry => figure.Completes |= entry == figure.Entry && !entry.Loop;
    }

    private void Release(Figure figure)
    {
        if (figure.Export is { } export)
        {
            export.Figures--;
            export.UsedIn = _frame;
        }

        figure.Renderer?.Dispose();
        figure.List?.Clear();
        (figure.Export, figure.Renderer, figure.Entry, figure.Skeleton, figure.State) = (null, null, null, null!, null!);
        (figure.Name, figure.Skin, figure.Completes) = (default, default, false);
        figure.Events.Clear();
    }

    private static bool NeedsWrite(Figure figure, in SpineFigure component) =>
        component.Restarts || component.Seeks || component.Clip != figure.Name || component.Skin != figure.Skin;

    // Starts what is to start.
    private void Start(Figure figure, ref SpineFigure component)
    {
        var data = figure.Export!.Data!;
        if (component.Skin != figure.Skin)
        {
            figure.Skin = component.Skin;
            var skin = component.Skin.IsEmpty ? data.DefaultSkin : data.FindSkin(component.Skin.Value);
            if (skin is null && !component.Skin.IsEmpty)
                Report(figure, component.Skin, "skin");
            figure.Skeleton.SetSkin(skin ?? data.DefaultSkin);
            figure.Skeleton.SetupPoseSlots(); // the attachments of the skin
        }

        if (component.Restarts || component.Clip != figure.Name)
        {
            (figure.Name, component.Restarts) = (component.Clip, false);
            (component.Finished, component.Position, figure.Completes) = (false, 0f, false);
            var animation = component.Clip.IsEmpty ? null : data.FindAnimation(component.Clip.Value);
            if (animation is null && !component.Clip.IsEmpty)
                Report(figure, component.Clip, "animation");
            if (animation is null)
            {
                figure.State.ClearTrack(0);
                figure.Entry = null;
            }
            else
            {
                figure.Entry = figure.State.SetAnimation(0, animation, component.Loops);
                figure.Entry.MixDuration = MathF.Max(component.Blend, 0f);
            }
        }

        if (component.Seeks && figure.Entry is { } entry)
        {
            entry.TrackTime = Math.Clamp(component.SeekTo, 0f, entry.AnimationEnd);
            entry.AnimationLast = entry.TrackTime; // no events on the way
            component.Finished = figure.Completes = false;
        }

        component.Seeks = false;
    }

    private static void Set(Figure figure, in SpineFigure component, float delta)
    {
        figure.Delta = component.Paused ? 0f : delta;
        figure.Skeleton.ScaleX = component.Flipped ? -1f : 1f;
        figure.Skeleton.ScaleY = component.Model.Value!.Scale < 0f ? -1f : 1f;
        figure.Skeleton.SetColor(component.Color.R, component.Color.G, component.Color.B, component.Color.A);
        if (figure.Entry is { } entry)
            (entry.TimeScale, entry.Reverse, entry.Loop) = (MathF.Abs(component.Speed), component.Speed < 0f, component.Loops);
    }

    // What the step came to: into the component, and to those that read events.
    private void Report(Figure figure)
    {
        foreach (var name in figure.Events)
            _world.SendEvent(new ClipEvent(figure.Owner, figure.Name, name));
        figure.Events.Clear();
        if (figure.Entry is not { } entry)
            return;
        ref var component = ref _world.Get<SpineFigure>(figure.Owner);
        component.Position = entry.Reverse ? entry.AnimationEnd - entry.AnimationTime : entry.AnimationTime;
        if (!figure.Completes)
            return;
        figure.Completes = false;
        component.Finished = true;
        _world.SendEvent(new ClipFinished(figure.Owner, figure.Name));
        if (component.Next.IsEmpty)
            return;
        component.Restarts |= component.Next == component.Clip;
        (component.Clip, component.Next, component.Loops) = (component.Next, default, true);
    }

    private void Report(Figure figure, StringName name, string kind)
    {
        if (_reported.Add((figure.Export!.Folder, name)))
            Log.Error($"[Spine] '{figure.Export.Folder}' has no {kind} '{name}'.");
    }

    // ── The vertices, once transforms are final ────────────────────────────────

    /// <summary>Makes what the frame draws in <paramref name="world3D"/>.</summary>
    /// <param name="world3D">The world of the tree's root.</param>
    /// <param name="server">The render server; null on a server without a window, which draws nothing.</param>
    /// <param name="jobs">The workers; null for the shared ones.</param>
    internal void Gather(World3D world3D, RenderServer? server, JobScheduler? jobs = null)
    {
        _frame++;
        if (!_advanced)
            Advance(0f, jobs); // the game stands still, and new figures are to be seen
        _advanced = false;
        _rows.Clear();
        _casters = 0;
        if (_exports.Count == 0)
            return;
        ForgetTheUnused();
        if (_slots.InUse == 0)
            return;
        _runningCount = 0;
        GatherCanvas();
        if (server is not null)
            GatherScene(world3D, server);
        Run(jobs, builds: true);
        Array.Clear(_running, 0, _runningCount);
    }

    /// <summary>What an entity on the 2D canvas looks like in this frame, in its own coordinates; null for one that is not there. On any thread.</summary>
    internal CanvasDrawList? ListOf(int slot, Entity entity) => _slots.IsOf(slot, entity) && _slots[slot] is { Export: not null } figure ? figure.List : null;

    /// <summary>Where a bone of a figure on the 2D canvas is on that canvas, as of the last frame: what <see cref="SpineSprite.GetGlobalBoneTransform"/> is for a node.</summary>
    /// <param name="entity">The entity with the <see cref="SpineFigure"/>.</param>
    /// <param name="bone">Its name in the skeleton.</param>
    /// <returns>Null without such a figure or bone.</returns>
    public Transform2D? PlaceOnCanvas(Entity entity, string bone)
    {
        if (Find(entity) is not { List: not null } figure || figure.Skeleton.FindBone(bone) is not { } found || !_world.TryGet<LocalTransform2D>(entity, out var local))
            return null;
        var place = _world.TryGet<GlobalTransform2D>(entity, out var global) ? global.Value : GlobalTransform2D.From(local).Value;
        return place * SpineCanvas.PlaceOf(found, figure.Scale);
    }

    private void Build(Figure figure)
    {
        if (_runningCount == _running.Length)
            Array.Resize(ref _running, _runningCount * 2);
        _running[_runningCount++] = figure;
    }

    private void GatherCanvas()
    {
        foreach (var chunk in _figures)
        {
            if (!chunk.Has<LocalTransform2D>() || chunk.Has<LocalTransform>())
                continue;
            var figures = chunk.ReadColumn<SpineFigure>();
            for (var i = 0; i < figures.Length; i++)
            {
                ref readonly var component = ref figures[i];
                if (!component.Visible || component.Color.A <= 0f || component.Model.Value is not { } model || !_slots.IsOf(component.Slot, chunk.Entities[i])
                    || _slots[component.Slot] is not { Export: { } export } figure)
                    continue;
                export.LoadPages();
                figure.Canvas ??= new SpineCanvas();
                figure.List ??= new CanvasDrawList();
                (figure.Physics, figure.Scale) = (model.Physics, MathF.Abs(model.Scale));
                Build(figure);
            }
        }
    }

    private void GatherScene(World3D world3D, RenderServer server)
    {
        if (!ReferenceEquals(_server, server))
        {
            _server?.Untrack(this);
            _server = server;
            server.Track(this);
        }

        if (!ReferenceEquals(_world3D, world3D))
        {
            if (_world3D is not null)
                _world3D.SpineFigures = null;
            _world3D = world3D;
            world3D.SpineFigures = this;
        }

        foreach (var chunk in _figures)
        {
            if (!chunk.Has<LocalTransform>())
                continue;
            var figures = chunk.ReadColumn<SpineFigure>();
            for (var i = 0; i < figures.Length; i++)
            {
                ref readonly var component = ref figures[i];
                if (!component.Visible || component.Color.A <= 0f || component.Model.Value is not { } model || !_slots.IsOf(component.Slot, chunk.Entities[i])
                    || _slots[component.Slot] is not { Export: { } export } figure)
                    continue;
                figure.Renderer ??= new SpineRenderer(server.Renderer, figure.Skeleton, export.Share(server), VertexCapacity);
                (figure.ZSpacing, figure.Threshold, figure.Physics) = (model.ZSpacing, model.ShadowAlphaThreshold, model.Physics);
                var scale = MathF.Abs(model.Scale);
                figure.Model = Matrix4x4.CreateScale(scale, scale, 1f) * EntityPlace.Model(chunk, i, world3D.OriginCell);
                _rows.Add(new Row { Renderer = figure.Renderer, Model = figure.Model, ShadowModel = figure.Model, Billboard = model.Billboard, Casts = model.CastsShadows });
                _casters += model.CastsShadows ? 1 : 0;
                Build(figure);
            }
        }
    }

    private void ForgetTheUnused()
    {
        foreach (var (source, export) in _exports)
        {
            if (export.Figures > 0 || _frame - export.UsedIn < KeptFrames)
                continue;
            export.Dispose();
            _exports.Remove(source);
        }
    }

    /// <summary>Turns the figures that cast shadows to the view the shadows are for.</summary>
    /// <param name="camera">Its camera; null without one.</param>
    internal void PrepareShadowCasting(ICamera? camera)
    {
        foreach (ref var row in CollectionsMarshal.AsSpan(_rows))
            row.ShadowModel = camera is null ? row.Model : Billboard.Face(row.Model, row.Billboard, camera.ViewMatrix);
    }

    /// <summary>Draws the figures into one shadow map.</summary>
    /// <param name="cb">The command buffer.</param>
    /// <param name="pass">The map.</param>
    internal void DrawShadow(CommandBuffer cb, in ShadowPass pass)
    {
        foreach (ref readonly var row in CollectionsMarshal.AsSpan(_rows))
        {
            if (!row.Casts)
                continue;
            if (pass.IsPoint)
                row.Renderer.DrawShadowPoint(cb, row.ShadowModel, pass.LightPosition, pass.LightRange);
            else
                row.Renderer.DrawShadow2D(cb, row.ShadowModel);
        }
    }

    /// <summary>Draws the figures that a view sees, the far ones first, as their edges blend.</summary>
    /// <param name="camera">The view's camera.</param>
    /// <param name="lights">The lights of the world.</param>
    internal void Draw(ICamera camera, LightEnvironment lights)
    {
        var rows = CollectionsMarshal.AsSpan(_rows);
        var view = camera.ViewMatrix;
        foreach (ref var row in rows)
            row.Distance = Vector3.Transform(row.Model.Translation, view).Z;
        rows.Sort(static (a, b) => a.Distance.CompareTo(b.Distance)); // the camera looks along -Z
        var frustum = new Frustum(view * camera.ProjectionMatrix);
        foreach (ref readonly var row in rows)
        {
            var model = Billboard.Face(row.Model, row.Billboard, view);
            if (frustum.Intersects(row.Renderer.PreparedBounds.Transform(model)))
                row.Renderer.Draw(model, view, camera.ProjectionMatrix, lights, camera.Position);
        }
    }

    // ── On any thread ──────────────────────────────────────────────────────────

    private void Run(JobScheduler? jobs, bool builds)
    {
        using var scope = s_marker.Auto();
        _builds = builds;
        var chunks = (_runningCount + PerChunk - 1) / PerChunk;
        if (chunks > 1)
            (jobs ?? Jobs.Shared).Schedule(chunks, this, default, s_marker).Complete();
        else if (chunks == 1)
            ((IJobChunk)this).Execute(0, 0);
    }

    void IJobChunk.Execute(int chunk, int thread)
    {
        var end = Math.Min(_runningCount, (chunk + 1) * PerChunk);
        for (var i = chunk * PerChunk; i < end; i++)
        {
            var figure = _running[i];
            if (_builds)
            {
                figure.Skeleton.UpdateWorldTransform(figure.Physics);
                if (figure.List is { } list)
                {
                    list.Clear();
                    figure.Canvas!.Build(figure.Skeleton, list, figure.Scale, figure.Export!.PageOf);
                    continue;
                }

                figure.Renderer!.BuildVertices(figure.ZSpacing, figure.Model, figure.Threshold);
            }
            else
            {
                figure.State.Update(figure.Delta);
                figure.State.Apply(figure.Skeleton);
                figure.Skeleton.Update(figure.Delta);
            }
        }
    }

    // ── The end ────────────────────────────────────────────────────────────────

    void IRenderResourceOwner.ReleaseRenderResourcesForShutdown()
    {
        _server = null;
        Clear();
    }

    /// <summary>Lets go of all skeletons and of what is on the GPU.</summary>
    internal void Clear()
    {
        _rows.Clear();
        _casters = 0;
        _slots.Clear(_release);
        foreach (var export in _exports.Values)
            export.Dispose();
        _exports.Clear();
        _server?.Untrack(this);
        _server = null;
        if (_world3D is not null)
            _world3D.SpineFigures = null;
        _world3D = null;
    }
}

/// <summary>A Spine export in memory, once for all figures: the skeleton data and the atlas pages.</summary>
internal sealed class SpineExport : IDisposable
{
    private readonly SpineTextureLoader _pages = new();
    private bool _premultiplied;
    private SpineAtlasTextures? _textures;

    private readonly List<Texture2D> _onCanvas = [];

    private SpineExport(object source)
    {
        Source = source;
        PageOf = page => _onCanvas[(int)page.rendererObject];
    }

    /// <summary>The folder, or the <see cref="SpineSkeletonDataResource"/>.</summary>
    public object Source { get; }

    /// <summary>For messages.</summary>
    public string Folder => Source is SpineSkeletonDataResource data ? data.SkeletonFileRes : (string)Source;

    /// <summary>The picture of an atlas page on the 2D canvas, after <see cref="LoadPages"/>.</summary>
    public Func<AtlasPage, Texture2D?> PageOf { get; }

    /// <summary>Null when it could not be loaded.</summary>
    public SkeletonData? Data { get; private set; }

    public AnimationStateData? Mixes { get; private set; }

    /// <summary>How many figures have it.</summary>
    public int Figures { get; set; }

    /// <summary>The last frame in which a figure took it or let go of it.</summary>
    public long UsedIn { get; set; }

    /// <summary>Loads the pages for the 2D canvas, which has textures of its own.</summary>
    public void LoadPages()
    {
        for (var i = _onCanvas.Count; i < _pages.Paths.Count; i++)
            _onCanvas.Add(SpineCanvas.LoadPage(_pages.Paths[i]));
    }

    public static SpineExport Load(object source)
    {
        var export = new SpineExport(source);
        try
        {
            if (source is SpineSkeletonDataResource files)
            {
                var project = AssetDatabase.Current;
                var pages = SpineContent.ReadAtlas(project.ToAbsolutePath(files.AtlasRes), export._pages);
                export._premultiplied = pages.Pages[0].pma;
                export.Data = SpineContent.ReadSkeletonData(project.ToAbsolutePath(files.SkeletonFileRes), pages);
                export.Mixes = files.MixesOf(export.Data);
                return export;
            }

            var folder = new SpineFolder((string)source);
            var atlas = SpineContent.ReadAtlas(folder.AtlasPath, export._pages);
            export._premultiplied = atlas.Pages[0].pma;
            export.Data = folder.ReadSkeletonData(atlas);
            export.Mixes = new AnimationStateData(export.Data);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            Log.Error($"[Spine] '{export.Folder}' cannot be loaded: {e.Message}");
        }

        return export;
    }

    /// <summary>The atlas pages on the GPU.</summary>
    public SpineAtlasTextures Share(RenderServer server) => _textures ??= new SpineAtlasTextures(server.Renderer, _pages, _premultiplied, server.Shadows);

    public void Dispose()
    {
        _textures?.Dispose();
        _textures = null;
    }
}
