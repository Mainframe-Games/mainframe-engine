using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine;

/// <summary>
/// The 2D canvas server (Godot's <c>RendererCanvasCull</c> + the viewport's canvas pass; docs/2d/canvas.md, ADR 0111).
/// Each frame, after the tree's process step: runs the queued <see cref="CanvasItem"/> draws, then culls and orders the
/// root viewport's canvases — the root canvas (layer 0) and every visible <see cref="CanvasLayer"/>, by layer — into one
/// <see cref="CanvasFrame"/> in target pixels. The renderer (<see cref="VulkanCanvasRenderer"/>) draws that frame into an
/// RGBA8 layer in gamma space, as Godot does with <c>hdr_2d</c> off, and composites it after the tonemap, below the game
/// UI. Headless (no renderer) the frame is still built, so tests and tools can inspect it.
/// </summary>
public sealed class CanvasServer : IFrameServer
{
    /// <summary>Godot's default clear colour (<c>rendering/environment/defaults/default_clear_color</c>).</summary>
    public static readonly Vector4 GodotDefaultClearColor = new(0.3f, 0.3f, 0.3f, 1f);

    private readonly SceneTree _tree;
    private readonly Func<Vector2> _targetSize;
    private readonly CanvasCuller _culler = new();
    private readonly List<CulledCanvasItem> _culled = new(1024);
    private readonly List<(Canvas? Canvas, int Layer, int Order)> _canvases = new(8);
    private double _time;
    private bool _disposed;

    /// <param name="tree">The tree whose root viewport is drawn.</param>
    /// <param name="targetSize">The size of the target in pixels (the framebuffer), read each frame.</param>
    /// <param name="renderer">The device renderer, or null headless.</param>
    public CanvasServer(SceneTree tree, Func<Vector2> targetSize, IRenderer? renderer = null)
    {
        ArgumentNullException.ThrowIfNull(tree);
        ArgumentNullException.ThrowIfNull(targetSize);
        _tree = tree;
        _targetSize = targetSize;
        if (renderer is IVulkanContext vk)
            Renderer = new VulkanCanvasRenderer(vk, this);
    }

    /// <summary>The frame built by the last <see cref="Process"/>.</summary>
    public CanvasFrame Frame { get; } = new();

    /// <summary>The device renderer (null headless).</summary>
    public VulkanCanvasRenderer? Renderer { get; }

    /// <summary>
    /// Opaque colour the canvas is cleared to (a 2D game: Godot's viewport clear colour, which also hides the 3D
    /// scene), or null (default) to draw the canvas over the 3D scene with a transparent background.
    /// </summary>
    public Vector4? ClearColor { get; set; }

    /// <summary>Godot's shader <c>TIME</c>: seconds since start, wrapping every <see cref="TimeRolloverSeconds"/>.</summary>
    public float Time => (float)_time;

    /// <summary>Godot's <c>rendering/limits/time/time_rollover_secs</c>.</summary>
    public double TimeRolloverSeconds { get; set; } = 3600.0;

    /// <summary>Canvas item draws run by the last <see cref="Process"/>.</summary>
    public int LastRedraws { get; private set; }

    public void Process(in GameTime gameTime)
    {
        if (_disposed)
            return;
        _time = (_time + gameTime.DeltaTime) % TimeRolloverSeconds;
        LastRedraws = _tree.PendingCanvasRedraws;
        _tree.FlushCanvasRedraws();
        var size = _targetSize();
        _tree.Root.SetSize(size);
        BuildFrame(_tree.Root, size);
        Renderer?.PrepareTextures(Frame);
    }

    private static Vector4 Rgba(System.Drawing.Color color) => new Vector4(color.R, color.G, color.B, color.A) / 255f;

    // The 2D sub-viewports (Disable3D) that draw this frame, each into its own target. Views register on entering the
    // tree (parents before children), so walking them backwards draws a nested view before the view that samples it.
    private void AppendSubViewports(CanvasFrame frame)
    {
        if (_tree.Servers.Render is not { } render)
            return;
        var subs = render.SubViewports;
        for (var i = subs.Count - 1; i >= 0; i--)
        {
            var sub = subs[i];
            if (!sub.Disable3D || !sub.IsLive || sub.HasNoCamera || sub.UpdateMode == SubViewportUpdateMode.Disabled || sub.Width <= 0 || sub.Height <= 0)
                continue;
            var size = new Vector2(sub.Width, sub.Height);
            sub.SetSize(size);
            _view = i + 1;
            AppendViewport(frame, sub, size, sub, sub.TransparentBg ? Vector4.Zero : sub.DrawnFor is not null ? Rgba(sub.ClearColor) : ClearColor ?? GodotDefaultClearColor);
            if (sub.UpdateMode == SubViewportUpdateMode.Once)
                sub.UpdateMode = SubViewportUpdateMode.Disabled; // Godot's UPDATE_ONCE: draw on the next frame, then keep it
        }
    }

    /// <summary>
    /// Forgets the last frame and every per-node cache (culled items, sub-viewport and clip-group targets), so the canvas
    /// keeps no scene object alive: the editor calls this before a code reload unloads the game's types.
    /// </summary>
    public void ReleaseSceneReferences()
    {
        Frame.Clear();
        _culled.Clear();
        _groupItems.Clear();
        _groupsDone.Clear();
        _canvases.Clear();
        foreach (var entry in _canvasEntries)
        {
            entry.Items.Clear();
            entry.Lights.Clear();
        }

        _canvasCount = 0;
        _lights = null;
        _tree.ForgetCanvas();
        Renderer?.ReleaseSceneTargets();
    }

    /// <summary>Culls and batches every canvas of <paramref name="viewport"/> into <see cref="Frame"/>.</summary>
    public void BuildFrame(SceneViewport viewport, Vector2 targetSize)
    {
        ArgumentNullException.ThrowIfNull(viewport);
        var frame = Frame;
        frame.Clear();
        frame.TargetSize = targetSize;
        frame.ClearColor = ClearColor;
        AppendSubViewports(frame);
        _view = 0;
        frame.Post = viewport.CanvasEnvironment is { Enabled: true } environment ? environment.Settings
            : viewport.CanvasEnvironment is null && ProfileOf(viewport) is { Enabled: true } profile ? profile.Settings : CanvasPostSettings.Disabled;
        AppendViewport(frame, viewport, targetSize, null, ClearColor);
    }

    // One viewport's passes: its clip-children groups and canvas groups (each owner and its subtree on the group's own
    // target, which the viewport's pass samples), then the viewport's pass with everything else.
    private void AppendViewport(CanvasFrame frame, SceneViewport viewport, Vector2 targetSize, SubViewport? sub, Vector4? clear)
    {
        var entities = EntitiesOf(viewport, targetSize);
        CullViewport(frame, viewport, targetSize, entities);
        for (var c = 0; c < _canvasCount; c++)
            foreach (var item in _canvasEntries[c].Items)
                if (item.ClipComposite && item.Item is CanvasGroup emptied)
                    emptied.GroupRect = default; // set again below when a child draws this frame
        for (var c = 0; c < _canvasCount; c++)
        {
            var entry = _canvasEntries[c];
            foreach (var item in entry.Items)
            {
                if (item.ClipGroup is not { } owner || item.ClipComposite || _groupsDone.Contains(owner))
                    continue;
                _groupsDone.Add(owner);
                _groupItems.Clear();
                var bounds = default(Rect2);
                var any = false;
                foreach (var member in entry.Items)
                {
                    if (!ReferenceEquals(member.ClipGroup, owner) || member.ClipComposite)
                        continue;
                    _groupItems.Add(member);
                    if (member.DrawList.IsEmpty)
                        continue;
                    var rect = member.DrawList.Bounds.Transformed(member.Transform);
                    bounds = any ? bounds.Merge(rect) : rect;
                    any = true;
                }

                if (owner is CanvasGroup group)
                    group.GroupRect = bounds; // the composite's rect (target pixels), before the fit margin
                frame.BeginPass(null, targetSize, Vector4.Zero, owner);
                frame.Append(_groupItems, entry.Modulate, entry.Transform, entry.Transform.AffineInverse(), entry.Lights.Count > 0 ? entry.Lights : null, entry.LightBase);
                frame.EndPass();
            }
        }

        for (var g = 0; g < (entities?.GroupCount ?? 0); g++)
        {
            if (entities!.LayerOf(g) is not { } on)
                continue;
            for (var c = 0; c < _canvasCount; c++)
            {
                var entry = _canvasEntries[c];
                if (entry.Layer != on)
                    continue;
                entities.AppendGroup(frame, g, targetSize, entry.Modulate, entry.Transform, entry.Lights.Count > 0 ? entry.Lights : null, entry.LightBase);
                break;
            }
        }

        frame.BeginPass(sub, targetSize, clear);
        for (var c = 0; c < _canvasCount; c++)
        {
            var entry = _canvasEntries[c];
            EnterLayer(frame, sub, entry.Layer);
            var lights = entry.Lights.Count > 0 ? entry.Lights : null;
            _groupItems.Clear();
            foreach (var item in entry.Items)
            {
                if (item.ClipGroup is not null && !item.ClipComposite)
                    continue;
                if (entities is not null && entities.TryPeek(out var layer, out var z) && layer == entry.Layer && z < item.Z)
                {
                    Flush();
                    entities.Append(frame, entry.Layer, item.Z, entry.Modulate, entry.Transform, lights, entry.LightBase);
                }

                _groupItems.Add(item);
            }

            Flush();
            entities?.Append(frame, entry.Layer, int.MaxValue, entry.Modulate, entry.Transform, lights, entry.LightBase);

            void Flush()
            {
                frame.Append(_groupItems, entry.Modulate, entry.Transform, entry.Transform.AffineInverse(), lights, entry.LightBase);
                _groupItems.Clear();
            }
        }

        if (sub is not null || viewport.ViewCamera is null)
        {
            // A 2D sub-viewport's debug lines and gizmos (z ignored) over its canvas, then the overlay lines and gizmos; the render server only
            // draws (and clears) the lines of 3D views. A root viewport without a 3D camera (a 2D game) draws them here
            // too, over its canvas, so collision shapes and navigation show over the sprites they belong to (G3a).
            var lineTransform = viewport.StretchTransform * viewport.RootCanvas.Transform;
            frame.AppendLines(viewport.DebugLines.Vertices, lineTransform);
            frame.AppendGizmos(viewport.Gizmos.Vertices, lineTransform);
            frame.AppendLines(viewport.OverlayLines.Vertices, lineTransform);
            frame.AppendGizmos(viewport.OverlayGizmos.Vertices, lineTransform);
            viewport.ClearDebugVisuals();
        }

        frame.EndPass();
        _groupsDone.Clear();
    }

    // Canvases are in layer order: from the first above it on, nothing is post-processed.
    private static void EnterLayer(CanvasFrame frame, SubViewport? sub, int layer)
    {
        if (sub is null && frame.Post.Enabled && layer > frame.Post.MaxLayer)
            frame.MarkPostSplit();
    }

    // What a game of systems says of its canvas.
    private CanvasProfile? ProfileOf(SceneViewport viewport) =>
        (viewport.CanvasEntities?.World ?? (ReferenceEquals(viewport, _tree.Root) ? _tree.WorldOrNull : null)) is { } world && world.HasResource<SceneEnvironment>() ? world.Resource<SceneEnvironment>()?.Canvas : null;

    private Query? _lights; // of the entities whose canvas is being put together
    private int _view; // which picture that is: 0 is the window

    // What the entities show, culled and in order; null for nothing.
    private EntityCanvas? EntitiesOf(SceneViewport viewport, Vector2 targetSize)
    {
        var shown = viewport.CanvasEntities ?? (ReferenceEquals(viewport, _tree.Root) ? _tree.CanvasEntities : null);
        _lights = shown?.Lights;
        if (shown is null)
            return null;
        var stretch = viewport.StretchTransform;
        shown.Canvas.Gather(stretch * viewport.RootCanvas.Transform, stretch, DrawnArea(viewport, targetSize), view: _view,
            worldOnly: _view > 0 && ReferenceEquals(shown, _tree.CanvasEntities), target: (viewport as SubViewport)?.TextureOrNull);
        return shown.Canvas;
    }

    // The whole target, or the letterboxed rect of the content scale (canvas units × stretch).
    private static Rect2 DrawnArea(SceneViewport viewport, Vector2 targetSize)
    {
        var scale = viewport.ContentScaleResult;
        return scale.RenderSize.X > 0 ? new Rect2(scale.Margin, scale.RenderSize) : new Rect2(Vector2.Zero, targetSize);
    }

    // One canvas's culled items, kept until every pass of the frame is built (pooled: no per-frame allocation).
    private sealed class CanvasEntry
    {
        public readonly List<CulledCanvasItem> Items = new(256);
        public readonly List<CanvasLightRange> Lights = new(CanvasFrame.MaxLights);
        public Vector4 Modulate;
        public Transform2D Transform;
        public int LightBase;
        public int Layer;
    }

    private readonly List<CanvasEntry> _canvasEntries = [];
    private int _canvasCount;
    private readonly List<CulledCanvasItem> _groupItems = new(64);
    private readonly HashSet<CanvasItem> _groupsDone = new(ReferenceEqualityComparer.Instance);

    private void CullViewport(CanvasFrame frame, SceneViewport viewport, Vector2 targetSize, EntityCanvas? entities)
    {
        _canvasCount = 0;
        var clip = DrawnArea(viewport, targetSize);
        var stretch = viewport.StretchTransform;

        // Canvases by layer; the root canvas is layer 0 and draws before layers of equal number.
        _canvases.Clear();
        _canvases.Add((viewport.RootCanvas, 0, -1));
        var layers = viewport.CanvasLayers;
        for (var i = 0; i < layers.Count; i++)
        {
            var layer = layers[i];
            if (layer.Visible)
                _canvases.Add((layer.Canvas, layer.Layer, layer.GetIndex()));
        }

        // Layers that only entities are on.
        for (var next = entities?.NextLayer(int.MinValue); next is { } number; next = entities!.NextLayer(number))
        {
            var known = false;
            foreach (var (_, layer, _) in _canvases)
                known |= layer == number;
            if (!known)
                _canvases.Add((null, number, 0));
        }

        NoAllocSort.Sort(_canvases, CanvasOrder.Instance);
        var tint = ProfileOf(viewport)?.Modulate ?? new Color(1f, 1f, 1f);

        for (var i = 0; i < _canvases.Count; i++)
        {
            var canvas = _canvases[i].Canvas;
            var shared = entities is not null && entities.Any(_canvases[i].Layer); // entities are tinted and lit with what is on the canvas
            if (canvas is not { RootCount: > 0 } && !shared)
                continue;
            var transform = canvas is null ? stretch : stretch * canvas.Transform;
            _culled.Clear();
            if (canvas is not null)
                _culler.Cull(canvas, transform, clip, _culled);
            if (_culled.Count == 0 && !shared)
                continue;
            var lightBase = frame.Lights.Count;
            var lights = CollectLights(frame, canvas, _canvases[i].Layer, transform, clip);
            if (_canvasCount == _canvasEntries.Count)
                _canvasEntries.Add(new CanvasEntry());
            var entry = _canvasEntries[_canvasCount++];
            entry.Items.Clear();
            entry.Items.AddRange(_culled);
            entry.Lights.Clear();
            if (lights is not null)
                entry.Lights.AddRange(lights);
            entry.Modulate = (canvas?.Modulate ?? Vector4.One) * (_canvases[i].Layer == 0 ? new Vector4(tint.R, tint.G, tint.B, tint.A) : Vector4.One);
            entry.Transform = transform;
            entry.LightBase = lightBase;
            entry.Layer = _canvases[i].Layer;
        }
    }

    private readonly List<CanvasLightRange> _canvasLights = new(CanvasFrame.MaxLights);
    private bool _warnedLights;

    // The canvas's enabled, textured, visible lights that reach the drawn area, appended to the frame's light block
    // (Godot's light_shader_xform: canvas transform × light global transform × the texture rect, centred, scaled by
    // texture_scale, moved by offset). Lights share one texture slot per distinct texture (ADR 0186).
    private List<CanvasLightRange>? CollectLights(CanvasFrame frame, Canvas? canvas, int layer, in Transform2D canvasTransform, Rect2 clip)
    {
        _canvasLights.Clear();
        for (var i = 0; i < (canvas?.Lights.Count ?? 0); i++)
        {
            var light = canvas!.Lights[i];
            if (light.Enabled && light.Texture is { } texture && light.IsVisibleInTree())
                AddLight(frame, texture, canvasTransform * light.GlobalTransform, light.TextureScale, light.Offset, light.Color, light.Energy, light.BlendMode, CanvasLightRange.Of(light), clip);
        }

        if (_lights is not null)
        {
            foreach (var chunk in _lights)
            {
                var lights = chunk.ReadColumn<CanvasLight>();
                for (var i = 0; i < lights.Length; i++)
                {
                    ref readonly var light = ref lights[i];
                    if (light.Layer != layer || !light.Enabled || light.Texture.Value is not { } texture)
                        continue;
                    var place = chunk.Has<GlobalTransform2D>() ? chunk.ReadColumn<GlobalTransform2D>()[i] : GlobalTransform2D.From(chunk.ReadColumn<LocalTransform2D>()[i]);
                    var color = new Vector4(light.Color.R, light.Color.G, light.Color.B, light.Color.A);
                    AddLight(frame, texture, canvasTransform * place.Value, light.Scale, light.Offset, color, light.Energy, light.BlendMode, new CanvasLightRange(light.LightMask, light.ZMin, light.ZMax), clip);
                }
            }
        }

        return _canvasLights.Count > 0 ? _canvasLights : null;
    }

    private void AddLight(
        CanvasFrame frame, Texture2D texture, in Transform2D place, float scale, Vector2 offset, Vector4 color, float energy, Light2DBlendMode blend, CanvasLightRange range, Rect2 clip)
    {
        var size = new Vector2(texture.Width, texture.Height) * scale;
        var toTarget = place * new Transform2D(new Vector2(size.X, 0), new Vector2(0, size.Y), -size / 2 + offset);
        if (toTarget.Determinant() == 0f || !Reaches(toTarget, clip))
            return; // off screen: lights nothing drawn, keeps its slot free

        if (frame.Lights.Count >= CanvasFrame.MaxLights)
        {
            WarnLights($"More than {CanvasFrame.MaxLights} 2D lights on screen in one frame; the rest are skipped.");
            return;
        }

        var slot = frame.LightTextures.IndexOf(texture);
        if (slot < 0)
        {
            if (frame.LightTextures.Count >= CanvasFrame.MaxLightTextures)
            {
                WarnLights($"More than {CanvasFrame.MaxLightTextures} distinct 2D light textures in one frame; lights with others are skipped.");
                return;
            }

            slot = frame.LightTextures.Count;
            frame.LightTextures.Add(texture);
        }

        var toTexture = toTarget.AffineInverse();
        frame.Lights.Add(new CanvasLightData
        {
            MatrixX = new Vector4(toTexture.X.X, toTexture.Y.X, toTexture.Origin.X, 0),
            MatrixY = new Vector4(toTexture.X.Y, toTexture.Y.Y, toTexture.Origin.Y, 0),
            Color = color with { W = color.W * energy },
            Blend = (uint)blend,
            Texture = texture,
            TextureSlot = slot,
        });
        _canvasLights.Add(range);
    }

    // Whether the unit square under `toTarget` (a light's texture rect in target pixels) overlaps the drawn area.
    private static bool Reaches(in Transform2D toTarget, Rect2 clip)
    {
        var p0 = toTarget.TransformPoint(Vector2.Zero);
        var p1 = toTarget.TransformPoint(new Vector2(1, 0));
        var p2 = toTarget.TransformPoint(new Vector2(0, 1));
        var p3 = toTarget.TransformPoint(Vector2.One);
        var min = Vector2.Min(Vector2.Min(p0, p1), Vector2.Min(p2, p3));
        var max = Vector2.Max(Vector2.Max(p0, p1), Vector2.Max(p2, p3));
        var end = clip.Position + clip.Size;
        return max.X > clip.Position.X && max.Y > clip.Position.Y && min.X < end.X && min.Y < end.Y;
    }

    private void WarnLights(string message)
    {
        if (!_warnedLights)
            Log.Warning($"[Canvas] {message}");
        _warnedLights = true;
    }

    // By layer, then tree order (the root canvas, order −1, first among layer 0). A singleton for NoAllocSort.
    private sealed class CanvasOrder : IComparer<(Canvas? Canvas, int Layer, int Order)>
    {
        public static readonly CanvasOrder Instance = new();

        public int Compare((Canvas? Canvas, int Layer, int Order) a, (Canvas? Canvas, int Layer, int Order) b) =>
            a.Layer != b.Layer ? a.Layer.CompareTo(b.Layer) : a.Order.CompareTo(b.Order);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        Renderer?.Dispose();
    }
}
