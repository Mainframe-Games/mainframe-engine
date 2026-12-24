using System.Numerics;
using System.Runtime.InteropServices;
using Silk.NET.Vulkan;

namespace MainframeEngine;

/// <summary>
/// One decal in the decal UBO (set 0 binding 8, <c>include/decals.slang</c>), std140, 192 bytes: the world → unit-box
/// transform as three columns (local = dot(column.xyz, p) + column.w), the four textures' atlas tiles (zero: none), the
/// linear modulate colour, the fades, the emission energy and distance fade, and the box's X and Y axes in world space.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal struct DecalGpu
{
    public Vector4 ToLocalX, ToLocalY, ToLocalZ;
    public Vector4 AlbedoRect, NormalRect, OrmRect, EmissionRect;
    public Vector4 Modulate;

    /// <summary>x = albedo mix, y = normal fade, z = upper fade, w = lower fade.</summary>
    public Vector4 Fade;

    /// <summary>x = emission energy, y = distance fade (opacity), zw unused.</summary>
    public Vector4 Extra;
    public Vector4 AxisX, AxisY;

    public const int Size = 192;
}

/// <summary>
/// G6.5: the decals one view applies this frame. <see cref="Select"/> keeps the visible decals with something to draw
/// (frustum, distance fade, a texture in the atlas), the <see cref="ShaderLimits.MaxDecals"/> nearest when there are more;
/// <see cref="MaskFor"/> gives an instance the bits of the decals its bounds touch; <see cref="Upload"/> writes the UBO
/// of the frame slot. Every view (main viewport, each sub-viewport) owns one, through its <see cref="MeshViewDraws"/>.
/// </summary>
/// <remarks>Render thread only; allocation-free once its arrays have grown (the GPU buffers are created on first use).</remarks>
internal sealed class DecalSelection
{
    /// <summary>The UBO: a 16-byte header (x = count) and <see cref="ShaderLimits.MaxDecals"/> decals.</summary>
    public const int UboSize = 16 + ShaderLimits.MaxDecals * DecalGpu.Size;

    private readonly Candidate[] _selected = new Candidate[ShaderLimits.MaxDecals];
    private readonly Aabb[] _bounds = new Aabb[ShaderLimits.MaxDecals];
    private Candidate[] _candidates = new Candidate[ShaderLimits.MaxDecals];
    private float[] _candidateDistances = new float[ShaderLimits.MaxDecals];
    private int[] _order = new int[ShaderLimits.MaxDecals];
    private readonly GpuBuffer?[] _buffers = new GpuBuffer?[IVulkanContext.MaxFramesInFlight];

    // A decal of a node or an entity that the view sees.
    private struct Candidate
    {
        public IDecalSettings Settings;
        public Matrix4x4 Box;
        public Aabb Bounds;
        public Vector4 Modulate; // sRGB
        public float Fade;
    }

    /// <summary>Decals selected for the view this frame.</summary>
    public int Count { get; private set; }

    /// <summary>Selected decal <paramref name="k"/> (its node, or its entity's settings): nearest first when the view had more than the limit, else in world order.</summary>
    public IDecalSettings Selected(int k) => _selected[k].Settings;

    /// <summary>The atlas the selection's tiles refer to (bound at set 0 binding 9 with this view).</summary>
    public DecalAtlas? Atlas { get; private set; }

    /// <summary>
    /// Picks the view's decals among <paramref name="decals"/>: visible in the tree, inside the frustum, not faded out, with
    /// a texture; the nearest <see cref="ShaderLimits.MaxDecals"/> (by distance from the camera to the box) when more.
    /// </summary>
    /// <param name="decals">The world's nodes.</param>
    /// <param name="frustum">The view's.</param>
    /// <param name="cameraPosition">Where it looks from.</param>
    /// <param name="atlas">The atlas with their textures.</param>
    /// <param name="entities">The decals of the world's entities, after the nodes.</param>
    public void Select(List<Decal> decals, in Frustum frustum, Vector3 cameraPosition, DecalAtlas? atlas, List<EntityDecal>? entities = null)
    {
        Count = 0;
        Atlas = atlas;
        var candidates = 0;
        foreach (var decal in decals)
        {
            if (!decal.IsVisibleInTree() || !HasTexture(decal))
                continue;
            var box = decal.BoxMatrix;
            var bounds = Decal.BoundsOf(box);
            if (!Sees(decal, bounds, frustum, cameraPosition, out var distance, out var fade))
                continue;
            var modulate = decal.Modulate;
            Add(ref candidates, distance, new Candidate
            {
                Settings = decal,
                Box = box,
                Bounds = bounds,
                Modulate = new Vector4(modulate.R / 255f, modulate.G / 255f, modulate.B / 255f, modulate.A / 255f),
                Fade = fade,
            });
        }

        foreach (ref readonly var decal in CollectionsMarshal.AsSpan(entities))
        {
            if (Sees(decal.Settings, decal.Bounds, frustum, cameraPosition, out var distance, out var fade) && HasTexture(decal.Settings))
                Add(ref candidates, distance, new Candidate { Settings = decal.Settings, Box = decal.Box, Bounds = decal.Bounds, Modulate = decal.Modulate, Fade = fade });
        }

        if (candidates > ShaderLimits.MaxDecals)
        {
            // Nearest first (the order of exactly equal distances is unspecified).
            _candidateDistances.AsSpan(0, candidates).Sort(_order.AsSpan(0, candidates));
        }

        Count = Math.Min(candidates, ShaderLimits.MaxDecals);
        for (var k = 0; k < Count; k++)
        {
            _selected[k] = _candidates[_order[k]];
            _bounds[k] = _selected[k].Bounds;
        }

        Array.Clear(_candidates, 0, candidates); // drop the references
    }

    private static bool Sees(IDecalSettings settings, in Aabb bounds, in Frustum frustum, Vector3 cameraPosition, out float distance, out float fade)
    {
        distance = LodSelection.Distance(cameraPosition, bounds);
        fade = Decal.DistanceFadeOf(settings, distance);
        return fade > 0f && frustum.Intersects(bounds);
    }

    private void Add(ref int candidates, float distance, in Candidate candidate)
    {
        if (candidates == _candidates.Length)
            Grow();
        _candidates[candidates] = candidate;
        _candidateDistances[candidates] = distance;
        _order[candidates] = candidates;
        candidates++;
    }

    private static bool HasTexture(IDecalSettings decal) =>
        decal.TextureAlbedo is not null || decal.TextureNormal is not null || decal.TextureOrm is not null || decal.TextureEmission is not null;

    private void Grow()
    {
        var size = _candidates.Length * 2;
        Array.Resize(ref _candidates, size);
        Array.Resize(ref _candidateDistances, size);
        Array.Resize(ref _order, size);
    }

    /// <summary>World bounds of selected decal <paramref name="k"/>'s box.</summary>
    public ref readonly Aabb BoundsOf(int k) => ref _bounds[k];

    /// <summary>Bits of the selected decals whose boxes' world bounds overlap <paramref name="bounds"/>.</summary>
    public uint MaskFor(in Aabb bounds)
    {
        uint mask = 0;
        for (var k = 0; k < Count; k++)
        {
            ref readonly var d = ref _bounds[k];
            if (d.Min.X <= bounds.Max.X && d.Max.X >= bounds.Min.X && d.Min.Y <= bounds.Max.Y && d.Max.Y >= bounds.Min.Y &&
                d.Min.Z <= bounds.Max.Z && d.Max.Z >= bounds.Min.Z)
                mask |= 1u << k;
        }

        return mask;
    }

    /// <summary>The UBO entry of selected decal <paramref name="k"/>, for positions relative to <paramref name="origin"/>.</summary>
    public DecalGpu Pack(int k, Vector3 origin = default)
    {
        ref readonly var selected = ref _selected[k];
        var decal = selected.Settings;
        var box = RenderOrigin.Model(selected.Box, origin);
        Matrix4x4.Invert(box, out var toLocal);
        var modulate = selected.Modulate;
        return new DecalGpu
        {
            ToLocalX = new Vector4(toLocal.M11, toLocal.M21, toLocal.M31, toLocal.M41),
            ToLocalY = new Vector4(toLocal.M12, toLocal.M22, toLocal.M32, toLocal.M42),
            ToLocalZ = new Vector4(toLocal.M13, toLocal.M23, toLocal.M33, toLocal.M43),
            AlbedoRect = Atlas?.RectOf(decal.TextureAlbedo) ?? default,
            NormalRect = Atlas?.RectOf(decal.TextureNormal) ?? default,
            OrmRect = Atlas?.RectOf(decal.TextureOrm) ?? default,
            EmissionRect = Atlas?.RectOf(decal.TextureEmission) ?? default,
            Modulate = new Vector4(ColorSpace.SrgbToLinear(modulate.X), ColorSpace.SrgbToLinear(modulate.Y),
                ColorSpace.SrgbToLinear(modulate.Z), modulate.W),
            Fade = new Vector4(Math.Clamp(decal.AlbedoMix, 0f, 1f), Math.Clamp(decal.NormalFade, 0f, 0.999f),
                Math.Max(decal.UpperFade, 0f), Math.Max(decal.LowerFade, 0f)),
            Extra = new Vector4(Math.Max(decal.EmissionEnergy, 0f), selected.Fade, 0f, 0f),
            AxisX = new Vector4(SafeNormalize(new Vector3(box.M11, box.M12, box.M13)), 0f),
            AxisY = new Vector4(SafeNormalize(new Vector3(box.M21, box.M22, box.M23)), 0f),
        };
    }

    private static Vector3 SafeNormalize(Vector3 v) => v.LengthSquared() > 0f ? Vector3.Normalize(v) : Vector3.UnitY;

    /// <summary>The frame slot's UBO (created on first use).</summary>
    public GpuBuffer BufferFor(IVulkanContext ctx, int slot)
    {
        if (_buffers[slot] is { } buffer)
            return buffer;
        buffer = GpuBuffer.Create(ctx, UboSize, BufferUsageFlags.UniformBufferBit, GpuMemoryUsage.Dynamic);
        buffer.MappedSpan.Clear();
        _buffers[slot] = buffer;
        return buffer;
    }

    /// <summary>Writes the selection into the current frame slot's UBO, relative to <paramref name="origin"/>.</summary>
    public void Upload(IVulkanContext ctx, Vector3 origin)
    {
        var span = BufferFor(ctx, ctx.FrameSlot).MappedSpan;
        MemoryMarshal.Write(span, new Vector4(BitConverter.Int32BitsToSingle(Count), 0f, 0f, 0f));
        var entries = MemoryMarshal.Cast<byte, DecalGpu>(span[16..]);
        for (var k = 0; k < Count; k++)
            entries[k] = Pack(k, origin);
    }

    /// <summary>Releases the UBOs (the mesh renderer does, when it is disposed).</summary>
    public void ReleaseBuffers()
    {
        for (var i = 0; i < _buffers.Length; i++)
        {
            _buffers[i]?.Dispose();
            _buffers[i] = null;
        }
    }
}
