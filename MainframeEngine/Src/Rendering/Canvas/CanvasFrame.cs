using System.Numerics;

namespace MainframeEngine;

/// <summary>The sampler a canvas batch uses: filter × repeat (Godot's canvas texture state).</summary>
public enum CanvasSampler : byte
{
    LinearClamp,
    NearestClamp,
    LinearRepeat,
    NearestRepeat,
    LinearMirror,
    NearestMirror,
}

/// <summary>
/// One draw of the canvas renderer: a run of indices sharing texture, sampler, material, blend, primitive and canvas
/// modulate. Batches of items whose material has a custom vertex function keep local vertices and carry the model
/// (item global) and canvas transforms; all others are pre-transformed to target pixels (identity transforms).
/// </summary>
public struct CanvasBatch
{
    public int FirstIndex;
    public int IndexCount;
    public Texture2D? Texture;
    public CanvasSampler Sampler;
    public CanvasPrimitive Primitive;
    public Material? Material;
    public CanvasBlendMode Blend;
    public Vector4 CanvasModulate;
    public Transform2D Model;
    public Transform2D CanvasTransform;
    public bool LocalVertices;

    /// <summary>The frame lights (<see cref="CanvasFrame.Lights"/> indices, one bit each) that light this batch.</summary>
    public uint LightMask;

    /// <summary>
    /// A GPU particle emitter drawn indirectly (ADR 0303; no indices): its instances in canvas space through
    /// <see cref="CanvasTransform"/>, or the emitter's through <see cref="Model"/> as well, tinted by <see cref="Modulate"/>.
    /// </summary>
    internal ParticleGpuEmitter? Particles;

    /// <summary>The item's modulate (<see cref="Particles"/> batches; other batches bake it into their vertices).</summary>
    internal Vector4 Modulate;
}

/// <summary>One 2D light of the frame in the light block's layout (canvas_lights.slang).</summary>
public struct CanvasLightData
{
    public Vector4 MatrixX;
    public Vector4 MatrixY;
    public Vector4 Color;
    public uint Blend;
    public Texture2D Texture;

    /// <summary>Index of <see cref="Texture"/> in <see cref="CanvasFrame.LightTextures"/> (the shader's texture array).</summary>
    public int TextureSlot;
}

/// <summary>What a 2D light lights: the items that share a bit with the mask and have a z in the range.</summary>
internal readonly record struct CanvasLightRange(uint Mask, int ZMin, int ZMax)
{
    public static CanvasLightRange Of(PointLight2D light) => new(light.RangeItemCullMask, light.RangeZMin, light.RangeZMax);

    public bool Affects(uint lightMask, int z) => (lightMask & Mask) != 0 && z >= ZMin && z <= ZMax;
}

/// <summary>
/// One render target's share of a <see cref="CanvasFrame"/>: a 2D <see cref="SubViewport"/>'s target (drawn first, in
/// order) or the main canvas layer (<see cref="Viewport"/> null, always last).
/// </summary>
public struct CanvasPass
{
    public SubViewport? Viewport;

    /// <summary>A clip-children group's pass (its own target the canvas's size), drawn before the main canvas.</summary>
    public CanvasItem? ClipOwner;

    /// <summary>Whose group this is: the <see cref="ClipOwner"/>, or what an <see cref="Ecs.SpriteGroup"/> has. Null for another pass.</summary>
    internal object? Group;
    public int FirstBatch;
    public int BatchCount;
    public Vector2 Size;
    public Vector4? ClearColor;

    /// <summary>
    /// The main pass with post-processing (ADR 0185): the first batch of the layers above
    /// <see cref="CanvasPostSettings.MaxLayer"/>, drawn after the post-process (−1: every batch is post-processed).
    /// </summary>
    public int PostSplit;
}

/// <summary>
/// The canvas server's output for one frame: every visible canvas of a viewport flattened into one vertex/index stream
/// and an ordered batch list, in target pixels (origin top-left, Y down). Reused frame to frame; no allocation once
/// warmed up.
/// </summary>
public sealed class CanvasFrame
{
    private readonly List<CanvasPass> _passes = new(8);
    private int _passStart;
    private CanvasVertex[] _vertices = new CanvasVertex[4096];
    private uint[] _indices = new uint[8192];
    private readonly List<CanvasBatch> _batches = new(256);

    public int VertexCount { get; private set; }

    public int IndexCount { get; private set; }

    public ReadOnlySpan<CanvasVertex> Vertices => _vertices.AsSpan(0, VertexCount);

    public ReadOnlySpan<uint> Indices => _indices.AsSpan(0, IndexCount);

    public List<CanvasBatch> Batches => _batches;

    /// <summary>Most lights one frame carries (the shader's light block; <c>limits.json</c>, ADR 0186).</summary>
    public const int MaxLights = ShaderLimits.MaxCanvasLights;

    /// <summary>Most distinct light textures one frame samples (the shader's light texture array; ADR 0186).</summary>
    public const int MaxLightTextures = ShaderLimits.MaxCanvasLightTextures;

    private readonly List<CanvasLightData> _lights = new(MaxLights);

    /// <summary>The frame's 2D lights; batches refer to them by bit.</summary>
    public List<CanvasLightData> Lights => _lights;

    private readonly List<Texture2D> _lightTextures = new(MaxLightTextures);

    /// <summary>The distinct textures of <see cref="Lights"/>, in slot order (lights share a slot per texture).</summary>
    public List<Texture2D> LightTextures => _lightTextures;

    /// <summary>The frame's targets in draw order: the 2D sub-viewports, then the main canvas.</summary>
    public List<CanvasPass> Passes => _passes;

    /// <summary>Starts a pass: batches appended until <see cref="EndPass"/> draw into it (and never merge across passes).</summary>
    public void BeginPass(SubViewport? viewport, Vector2 size, Vector4? clearColor, CanvasItem? clipOwner = null)
    {
        _passStart = _batches.Count;
        _passes.Add(new CanvasPass { Viewport = viewport, ClipOwner = clipOwner, Group = clipOwner, FirstBatch = _passStart, Size = size, ClearColor = clearColor, PostSplit = -1 });
    }

    /// <summary>Starts the pass of a group of entities, on a target of its own.</summary>
    internal void BeginGroup(object group, Vector2 size)
    {
        BeginPass(null, size, Vector4.Zero);
        System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_passes)[^1].Group = group;
    }

    /// <summary>
    /// Marks where the open pass's post-processed batches end (ADR 0185): batches appended from here draw over the
    /// post-processed canvas. Batches never merge across the mark. Only the first mark of a pass counts.
    /// </summary>
    public void MarkPostSplit()
    {
        var pass = _passes[^1];
        if (pass.PostSplit >= 0)
            return;
        pass.PostSplit = _batches.Count;
        _passes[^1] = pass;
        _passStart = _batches.Count;
    }

    /// <summary>The root viewport's 2D post-processing this frame (<see cref="CanvasEnvironment"/>).</summary>
    public CanvasPostSettings Post { get; set; }

    /// <summary>Closes the pass started by <see cref="BeginPass"/>.</summary>
    public void EndPass()
    {
        var pass = _passes[^1];
        pass.BatchCount = _batches.Count - pass.FirstBatch;
        _passes[^1] = pass;
        _passStart = _batches.Count;
    }

    /// <summary>The target size in pixels this frame was built for.</summary>
    public Vector2 TargetSize { get; set; }

    /// <summary>Opaque background the canvas layer is cleared to, or null for transparent (draw over the 3D scene).</summary>
    public Vector4? ClearColor { get; set; }

    /// <summary>Canvas items culled into this frame (statistics).</summary>
    public int ItemCount { get; private set; }

    public void Clear()
    {
        VertexCount = 0;
        IndexCount = 0;
        ItemCount = 0;
        _batches.Clear();
        _passes.Clear();
        _passStart = 0;
        _lights.Clear();
        _lightTextures.Clear();
        Post = default;
    }

    /// <summary>Appends the commands of every culled item (in order) under one canvas's modulate and transform.</summary>
    public void Append(List<CulledCanvasItem> items, Vector4 canvasModulate, in Transform2D canvasTransform, in Transform2D canvasInverse) =>
        Append(items, canvasModulate, canvasTransform, canvasInverse, (List<CanvasLightRange>?)null, 0);

    /// <summary>
    /// As above, with the canvas's <paramref name="lights"/> (frame light indices <paramref name="lightBase"/> onwards): each
    /// item gets the bits of the lights that affect its light mask and z.
    /// </summary>
    public void Append(List<CulledCanvasItem> items, Vector4 canvasModulate, in Transform2D canvasTransform, in Transform2D canvasInverse,
        IReadOnlyList<PointLight2D>? lights, int lightBase) =>
        Append(items, canvasModulate, canvasTransform, canvasInverse, lights?.Select(CanvasLightRange.Of).ToList(), lightBase);

    internal void Append(List<CulledCanvasItem> items, Vector4 canvasModulate, in Transform2D canvasTransform, in Transform2D canvasInverse,
        List<CanvasLightRange>? lights, int lightBase)
    {
        for (var i = 0; i < items.Count; i++)
        {
            var culled = items[i];
            var list = culled.DrawList;
            var commands = list.Commands;
            if (culled.ClipComposite && culled.Item is CanvasGroup group)
            {
                ItemCount++;
                AppendGroupComposite(culled, group, canvasModulate);
                continue;
            }

            if (commands.IsEmpty)
                continue;
            ItemCount++;
            if (culled.ClipComposite)
            {
                AppendClipComposite(culled, list, canvasModulate);
                continue;
            }
            var local = culled.Material is ShaderMaterial { Shader.HasVertexFunction: true };
            var model = local ? canvasInverse * culled.Transform : Transform2D.Identity;
            var baseVertex = VertexCount;

            // Vertices: transformed to target pixels (or kept local) and modulated, once per item.
            var src = list.Vertices;
            EnsureVertices(VertexCount + src.Length);
            var transform = culled.Transform;
            var modulate = culled.Modulate;
            for (var v = 0; v < src.Length; v++)
            {
                var vertex = src[v];
                if (!local)
                    vertex.Position = transform.TransformPoint(vertex.Position);
                vertex.Color *= modulate;
                _vertices[VertexCount + v] = vertex;
            }

            VertexCount += src.Length;

            var blend = BlendOf(culled.Material);
            if (culled.ClipGroup is { } owner && owner is not CanvasGroup && !ReferenceEquals(owner, culled.Item))
                blend = CanvasBlendMode.Atop;   // inside a clip-children group: only where the owner drew
            var lightMask = lights is null ? 0u : LightsOf(lights, lightBase, culled.Item.LightMask, culled.Z);
            var indices = list.Indices;
            for (var c = 0; c < commands.Length; c++)
            {
                var command = commands[c];
                var sampler = SamplerFor(culled.Filter, command.Tile ? CanvasTextureRepeat.Enabled : culled.Repeat);
                if (command.Particles is { } particles)
                {
                    // Its own batch, never merged: local particles go through the item's canvas transform, world ones not.
                    var localParticles = (particles.CanvasFlags & ParticleGpuEmitter.CanvasLocal) != 0;
                    _batches.Add(new CanvasBatch
                    {
                        FirstIndex = IndexCount,
                        Texture = command.Texture,
                        Sampler = sampler,
                        Primitive = CanvasPrimitive.Triangles,
                        Material = culled.Material,
                        Blend = blend,
                        CanvasModulate = canvasModulate,
                        Model = localParticles ? canvasInverse * culled.Transform : Transform2D.Identity,
                        CanvasTransform = canvasTransform,
                        LocalVertices = true,
                        LightMask = lightMask,
                        Particles = particles,
                        Modulate = modulate,
                    });
                    continue;
                }

                var firstIndex = IndexCount;
                EnsureIndices(IndexCount + command.IndexCount);
                for (var k = 0; k < command.IndexCount; k++)
                    _indices[IndexCount + k] = (uint)baseVertex + indices[command.FirstIndex + k];
                IndexCount += command.IndexCount;

                if (!local && _batches.Count > _passStart)
                {
                    var last = _batches[^1];
                    if (!last.LocalVertices && ReferenceEquals(last.Texture, command.Texture) && last.Sampler == sampler &&
                        last.Primitive == command.Primitive && ReferenceEquals(last.Material, culled.Material) && last.Blend == blend &&
                        last.CanvasModulate == canvasModulate && last.LightMask == lightMask && last.FirstIndex + last.IndexCount == firstIndex)
                    {
                        last.IndexCount += command.IndexCount;
                        _batches[^1] = last;
                        continue;
                    }
                }

                _batches.Add(new CanvasBatch
                {
                    FirstIndex = firstIndex,
                    IndexCount = command.IndexCount,
                    Texture = command.Texture,
                    Sampler = sampler,
                    Primitive = command.Primitive,
                    Material = culled.Material,
                    Blend = blend,
                    CanvasModulate = canvasModulate,
                    Model = model,
                    CanvasTransform = local ? canvasTransform : Transform2D.Identity,
                    LocalVertices = local,
                    LightMask = lightMask,
                });
            }
        }
    }

    internal static CanvasBlendMode BlendOf(Material? material) => material switch
    {
        CanvasItemMaterial item => item.BlendMode,
        ShaderMaterial { Shader: { } shader } => shader.BlendMode,
        _ => CanvasBlendMode.Mix,
    };

    /// <summary>The bits of the <paramref name="lights"/> that light what has a light mask and a z.</summary>
    internal static uint LightsOf(List<CanvasLightRange> lights, int lightBase, uint lightMask, int z)
    {
        var mask = 0u;
        for (var l = 0; l < lights.Count && lightBase + l < MaxLights; l++)
            if (lights[l].Affects(lightMask, z))
                mask |= 1u << (lightBase + l);
        return mask;
    }

    /// <summary>Makes room for <paramref name="items"/> items that are written from several threads. Returns the first vertex and index.</summary>
    internal (int Vertex, int Index) Reserve(int vertices, int indices, int items)
    {
        var first = (VertexCount, IndexCount);
        EnsureVertices(VertexCount + vertices);
        EnsureIndices(IndexCount + indices);
        VertexCount += vertices;
        IndexCount += indices;
        ItemCount += items;
        return first;
    }

    internal Span<CanvasVertex> VerticesFrom(int first) => _vertices.AsSpan(first, VertexCount - first);

    internal Span<uint> IndicesFrom(int first) => _indices.AsSpan(first, IndexCount - first);

    // The group target is already modulated and lit; the composite only places it (Godot's clip_children material keeps the
    // group's colours under the owner's alpha; the target holds premultiplied owner + clipped children).
    internal static readonly CanvasItemMaterial ClipCompositeMaterial = new() { BlendMode = CanvasBlendMode.PremultAlpha, LightMode = CanvasLightMode.Unshaded };

    /// <summary>A clip-children owner's composite: its drawn bounds (target pixels) textured with its group target.</summary>
    private void AppendClipComposite(in CulledCanvasItem culled, CanvasDrawList list, Vector4 canvasModulate) =>
        AppendGroupQuad(culled.Item, list.Bounds.Transformed(culled.Transform), Vector4.One, canvasModulate);

    /// <summary>
    /// A <see cref="CanvasGroup"/>'s composite (Godot's default canvas group shader: the group image, un-premultiplied, times
    /// the item's colour, mix-blended): its children's bounds grown by the fit margin, with the group's modulate and self
    /// modulate (premultiplied for the premultiplied blend).
    /// </summary>
    private void AppendGroupComposite(in CulledCanvasItem culled, CanvasGroup group, Vector4 canvasModulate)
    {
        if (group.GroupRect.Size is not { X: > 0, Y: > 0 })
            return; // no child drew
        var m = culled.Modulate;
        AppendGroupQuad(group, group.GroupRect.Grow(group.FitMargin), new Vector4(m.X * m.W, m.Y * m.W, m.Z * m.W, m.W), canvasModulate);
    }

    private void AppendGroupQuad(CanvasItem owner, Rect2 rect, Vector4 color, Vector4 canvasModulate)
    {
        var size = _passes[^1].Size;
        if (size.X <= 0 || size.Y <= 0 || rect.Size.X <= 0 || rect.Size.Y <= 0)
            return;
        var texture = Texture2D.ForClipGroup(owner, size);
        EnsureVertices(VertexCount + 4);
        EnsureIndices(IndexCount + 6);
        var baseVertex = (uint)VertexCount;
        var p0 = rect.Position;
        var p1 = rect.Position + rect.Size;
        ReadOnlySpan<Vector2> corners = [p0, new Vector2(p1.X, p0.Y), p1, new Vector2(p0.X, p1.Y)];
        for (var v = 0; v < 4; v++)
            _vertices[VertexCount + v] = new CanvasVertex { Position = corners[v], Uv = corners[v] / size, Color = color };
        VertexCount += 4;
        ReadOnlySpan<uint> quad = [0, 1, 2, 2, 3, 0];
        var firstIndex = IndexCount;
        for (var k = 0; k < 6; k++)
            _indices[IndexCount + k] = baseVertex + quad[k];
        IndexCount += 6;
        _batches.Add(new CanvasBatch
        {
            FirstIndex = firstIndex,
            IndexCount = 6,
            Texture = texture,
            Sampler = CanvasSampler.LinearClamp,
            Primitive = CanvasPrimitive.Triangles,
            Material = ClipCompositeMaterial,
            Blend = CanvasBlendMode.PremultAlpha,
            CanvasModulate = canvasModulate,
            Model = Transform2D.Identity,
            CanvasTransform = Transform2D.Identity,
        });
    }

    /// <summary>
    /// Debug line segments (world positions; z ignored) as one unshaded line-list batch in target pixels, through
    /// <paramref name="transform"/> (canvas → target).
    /// </summary>
    internal void AppendLines(ReadOnlySpan<DebugLineVertex> vertices, in Transform2D transform)
    {
        if (vertices.Length < 2)
            return;
        var count = vertices.Length & ~1;
        EnsureVertices(VertexCount + count);
        EnsureIndices(IndexCount + count);
        var baseVertex = (uint)VertexCount;
        var firstIndex = IndexCount;
        for (var i = 0; i < count; i++)
        {
            var p = vertices[i].Position;
            _vertices[VertexCount + i] = new CanvasVertex { Position = transform.TransformPoint(new Vector2(p.X, p.Y)), Color = vertices[i].Color };
            _indices[IndexCount + i] = baseVertex + (uint)i;
        }

        VertexCount += count;
        IndexCount += count;
        _batches.Add(new CanvasBatch
        {
            FirstIndex = firstIndex,
            IndexCount = count,
            Sampler = CanvasSampler.LinearClamp,
            Primitive = CanvasPrimitive.Lines,
            Material = LinesMaterial,
            Blend = CanvasBlendMode.Mix,
            CanvasModulate = Vector4.One,
            Model = Transform2D.Identity,
            CanvasTransform = Transform2D.Identity,
        });
    }

    /// <summary>
    /// A <see cref="GizmoDrawList"/> (world positions; z ignored) as one unshaded triangle batch in target pixels, through
    /// <paramref name="transform"/>: triangles as they are, lines expanded here to their width in pixels with a 1-pixel
    /// faded edge and square caps (the 3D views expand them on the GPU). Icons are not drawn in 2D.
    /// </summary>
    internal void AppendGizmos(ReadOnlySpan<GizmoVertex> vertices, in Transform2D transform)
    {
        if (vertices.Length < 3)
            return;
        var firstIndex = IndexCount;
        var i = 0;
        while (i + 2 < vertices.Length)
        {
            var v = vertices[i];
            if (v.Line.Y <= 0f)
            {
                EnsureVertices(VertexCount + 3);
                EnsureIndices(IndexCount + 3);
                for (var k = 0; k < 3; k++)
                {
                    var p = vertices[i + k].Position;
                    _indices[IndexCount++] = (uint)VertexCount;
                    _vertices[VertexCount++] = new CanvasVertex { Position = transform.TransformPoint(new Vector2(p.X, p.Y)), Color = vertices[i + k].Color };
                }

                i += 3;
                continue;
            }

            // A segment: six vertices, the first at its start with the end as its other point.
            var a = transform.TransformPoint(new Vector2(v.Position.X, v.Position.Y));
            var b = transform.TransformPoint(new Vector2(v.Other.X, v.Other.Y));
            i += 6;
            var delta = b - a;
            var length = delta.Length();
            if (length < 1e-4f)
                continue;
            var dir = delta / length;
            // A width in metres is in the list's own units (canvas units in 2D), scaled like the points.
            var half = v.Line.Y * 0.5f * (v.Line.Z > 0f ? MathF.Sqrt(MathF.Abs(transform.Determinant())) : 1f);
            a -= dir * half;
            b += dir * half;
            var normal = new Vector2(-dir.Y, dir.X);
            var inner = normal * MathF.Max(half - 0.5f, 0f);
            var outer = normal * (half + 0.5f);
            var color = v.Color;
            var clear = color with { W = 0f };
            GizmoQuad(a + inner, b + inner, b - inner, a - inner, color, color);
            GizmoQuad(a + outer, b + outer, b + inner, a + inner, clear, color);
            GizmoQuad(a - inner, b - inner, b - outer, a - outer, color, clear);
        }

        if (IndexCount == firstIndex)
            return;
        _batches.Add(new CanvasBatch
        {
            FirstIndex = firstIndex,
            IndexCount = IndexCount - firstIndex,
            Sampler = CanvasSampler.LinearClamp,
            Primitive = CanvasPrimitive.Triangles,
            Material = LinesMaterial,
            Blend = CanvasBlendMode.Mix,
            CanvasModulate = Vector4.One,
            Model = Transform2D.Identity,
            CanvasTransform = Transform2D.Identity,
        });
    }

    // Corners a, b (first edge, colour first) and c, d (second edge, colour second).
    private void GizmoQuad(Vector2 a, Vector2 b, Vector2 c, Vector2 d, Vector4 first, Vector4 second)
    {
        EnsureVertices(VertexCount + 4);
        EnsureIndices(IndexCount + 6);
        var baseVertex = (uint)VertexCount;
        _vertices[VertexCount++] = new CanvasVertex { Position = a, Color = first };
        _vertices[VertexCount++] = new CanvasVertex { Position = b, Color = first };
        _vertices[VertexCount++] = new CanvasVertex { Position = c, Color = second };
        _vertices[VertexCount++] = new CanvasVertex { Position = d, Color = second };
        ReadOnlySpan<uint> quad = [0, 1, 2, 2, 3, 0];
        foreach (var k in quad)
            _indices[IndexCount++] = baseVertex + k;
    }

    private static readonly CanvasItemMaterial LinesMaterial = new() { LightMode = CanvasLightMode.Unshaded };

    /// <summary>The sampler for a resolved filter and repeat (ParentNode resolves to linear / disabled).</summary>
    public static CanvasSampler SamplerFor(CanvasTextureFilter filter, CanvasTextureRepeat repeat)
    {
        var nearest = filter == CanvasTextureFilter.Nearest;
        return repeat switch
        {
            CanvasTextureRepeat.Enabled => nearest ? CanvasSampler.NearestRepeat : CanvasSampler.LinearRepeat,
            CanvasTextureRepeat.Mirror => nearest ? CanvasSampler.NearestMirror : CanvasSampler.LinearMirror,
            _ => nearest ? CanvasSampler.NearestClamp : CanvasSampler.LinearClamp,
        };
    }

    private void EnsureVertices(int count)
    {
        if (_vertices.Length < count)
            Array.Resize(ref _vertices, Math.Max(count, _vertices.Length * 2));
    }

    private void EnsureIndices(int count)
    {
        if (_indices.Length < count)
            Array.Resize(ref _indices, Math.Max(count, _indices.Length * 2));
    }
}
