using System.Numerics;

namespace MainframeEngine;

/// <summary>
/// Texture streaming phase 1 (ADR 0302): while <see cref="TextureRequests"/> is on, <see cref="Prepare"/> works out for every
/// drawn surface the finest mip level each of its material's textures needs (<see cref="TextureMipRequest"/>), and for
/// terrain chunks the level of every splat layer painted on them. Nothing streams yet: the dev overlay's Textures panel
/// shows the requests against what is resident (<see cref="CollectTextureReport"/>).
/// </summary>
internal sealed unsafe partial class MeshRenderer
{
    private CameraSpeedTracker _requestCamera;

    /// <summary>Texture streaming phases 2 and 3 (ADR 0302): the streamed textures and terrain arrays and their swaps.</summary>
    public TextureStreamer Streamer { get; }

    /// <summary>
    /// One frame of streaming, after every view was prepared (requests are in): lands reads, plans against the textures
    /// resident whole, starts swaps and schedules reads. 0 B.
    /// </summary>
    public void UpdateStreaming()
    {
        if (Streamer.Entries.Count == 0 && !Streamer.Enabled)
            return;
        ulong unstreamed = 0;
        foreach (var texture in _textures.Values)
            if (texture.Streamed is null && texture.Gpu is { } gpu && texture.Texture.Viewport is null && texture.Texture.GpuSource is null)
                unstreamed += gpu.Image.Allocation.Size;
        foreach (var splat in _splatArrays.Values)
            if (splat.Streamed is null)
                unstreamed += splat.ResidentBytes();
        Streamer.Update(CurrentFrame >> 16, unstreamed);
    }

    /// <summary>Whether <see cref="Prepare"/> records texture requests (off: no cost). The render server sets it every frame.</summary>
    public bool TextureRequests { get; set; }

    /// <summary>The camera speed (m/s) the view being prepared looks ahead with: the main view's, 0 for others.</summary>
    public float TextureRequestSpeed { get; set; }

    /// <summary>Tracks the main view's camera for lookahead and makes its speed the one the next <see cref="Prepare"/> uses.</summary>
    public void BeginTextureRequests(Vector3 cameraPosition, float deltaSeconds)
    {
        _requestCamera.Update(cameraPosition, deltaSeconds);
        TextureRequestSpeed = _requestCamera.Speed;
    }

    /// <summary>Forgets the camera's motion (requests were off, or a camera cut).</summary>
    public void ResetTextureRequestCamera()
    {
        _requestCamera.Reset();
        TextureRequestSpeed = 0f;
    }

    private static float NearPlane(ICamera camera) => camera is PerspectiveCamera perspective ? perspective.Near : 0f;

    // One visible instance: every texture its surfaces' materials sample, at the instance's distance (Prepare, after culling).
    private void RequestTextures(MeshGpu mesh, MaterialGpu?[] materials, in Matrix4x4 model, in Aabb bounds,
        Vector3 cameraPosition, float pixelScale, bool perspective, float near)
    {
        var distance = TextureMipRequest.LookaheadDistance(LodSelection.Distance(cameraPosition, bounds), near, TextureRequestSpeed);
        var pixelsPerMetre = TextureMipRequest.PixelsPerMetre(pixelScale, perspective, distance);
        RequestTextures(mesh, materials, distance, pixelsPerMetre, LodSelection.MaxScale(model), pixelsPerMetre);
    }

    // Terrain layers ask at a distance and its pixels per metre, the other textures for a scale and the pixels per metre where an instance has it.
    private void RequestTextures(MeshGpu mesh, MaterialGpu?[] materials, float distance, float layerPixelsPerMetre, float scale, float pixelsPerMetre)
    {
        var metresPerUv = mesh.MetresPerUv;
        var frame = CurrentFrame;
        for (var s = 0; s < materials.Length; s++)
        {
            if (materials[s] is not { } material)
                continue;
            if (material is { Splat: { } splat, Material: TerrainSplatMaterial3D terrain })
            {
                RequestLayers(splat.Arrays, terrain, material.Terrain ?? terrain.Ground, mesh.Mesh, distance, layerPixelsPerMetre, frame);
                continue;
            }

            if (material.Material is not StandardMaterial3D standard)
            {
                // Other materials do not say how densely they sample: their textures ask for their finest level (ADR 0302).
                RequestFinest(material.Albedo, frame);
                RequestFinest(material.Normal, frame);
                RequestFinest(material.Emission, frame);
                RequestFinest(material.Orm, frame);
                if (material.Spatial is { } spatial)
                    foreach (var texture in spatial.Textures)
                        RequestFinest(texture, frame);
                continue;
            }
            var uvScale = MathF.Max(MathF.Abs(standard.UvScale.X), MathF.Abs(standard.UvScale.Y));
            var density = s < metresPerUv.Length ? metresPerUv[s] : 0f;
            Request(material.Albedo, uvScale, density, scale, pixelsPerMetre, frame);
            Request(material.Normal, uvScale, density, scale, pixelsPerMetre, frame);
            Request(material.Emission, uvScale, density, scale, pixelsPerMetre, frame);
            Request(material.Orm, uvScale, density, scale, pixelsPerMetre, frame);
        }
    }

    private static void Request(TextureGpu? texture, float uvScale, float metresPerUv, float nodeScale, float pixelsPerMetre, ulong frame)
    {
        if (texture?.Gpu is null)
            return;
        var size = Math.Max(texture.FullWidth, texture.FullHeight); // the full chain's, however much of it is resident
        var texels = TextureMipRequest.MeshTexelsPerMetre(size, uvScale, metresPerUv, nodeScale);
        texture.Request(frame, TextureMipRequest.Level(texels, pixelsPerMetre, texture.FullLevels));
    }

    private static void RequestFinest(TextureGpu? texture, ulong frame)
    {
        if (texture?.Gpu is not null)
            texture.Request(frame, 0);
    }

    // A terrain chunk asks for each layer painted on it (its terrain's layer mask; tiles sharing the material, ADR 0296,
    // ask into the same arrays); another mesh with a splat material asks for layer 0 (what it shows without a terrain)
    // or, under a terrain, every layer.
    private static void RequestLayers(TerrainSplatArrays arrays, TerrainSplatMaterial3D material, TerrainData? data, Mesh mesh,
        float distance, float pixelsPerMetre, ulong frame)
    {
        var mask = data is { Profile: TerrainProfile.Realistic } && ReferenceEquals(mesh.Ground, data)
            ? data.ChunkLayerMask(mesh.GroundChunk.X, mesh.GroundChunk.Y)
            : data is null ? 1 : (1 << TerrainData.MaxLayers) - 1;
        var size = arrays.LayerSize > 0 ? arrays.LayerSize : TerrainLayerPacker.WholeSize(material);
        var levels = TextureMipRequest.Levels(size, size);
        var far = distance > material.FarDistance;
        var layers = material.Layers;
        for (var i = 0; i < material.LayerCount; i++)
        {
            if ((mask & (1 << i)) == 0 || layers[i] is not { } layer)
                continue;
            var texels = TextureMipRequest.TerrainTexelsPerMetre(size, layer.TilingMeters, far, material.FarTilingScale);
            arrays.RequestLayer(i, frame, TextureMipRequest.Level(texels, pixelsPerMetre, levels));
        }
    }

    /// <summary>
    /// Fills <paramref name="report"/> from the resident textures and terrain layer arrays and their latest requests
    /// (allocation-free once its rows exist). Requests older than <see cref="TextureMipRequest.RecentFrames"/> count as
    /// none: such a texture would keep only its tail.
    /// </summary>
    public void CollectTextureReport(TextureReport report)
    {
        report.Clear();
        report.Tracking = TextureRequests;
        var now = CurrentFrame >> 16;
        foreach (var texture in _textures.Values)
        {
            if (texture.Gpu is not { } gpu || texture.Texture.Viewport is not null || texture.Texture.GpuSource is not null)
                continue;
            int width = texture.FullWidth, height = texture.FullHeight, levels = texture.FullLevels;
            var requested = Recent(texture.RequestFrame, now) ? texture.RequestedLevel : -1;
            if (texture.Streamed is { } entry)
            {
                report.AddTexture(texture.DisplayName, width, height, levels, entry.ImageBytes(entry.Resident), requested, streamable: true,
                    resident: entry.Resident, fullBytes: entry.ImageBytes(0));
                continue;
            }

            // Phase 1's estimate for textures that would stream with streaming on: KTX2 or block-compressed (stored mips), drawn.
            var streamable = (texture.Texture.IsKtx2 || texture.Texture.ImportSettings.Compression != TextureCompressionMode.None)
                             && texture.Texture.CodePixels is null && levels > 1 && Math.Max(width, height) > TextureMipRequest.TailSize && texture.RequestFrame != 0;
            report.AddTexture(texture.DisplayName, width, height, levels, gpu.Image.Allocation.Size, requested, streamable);
        }

        foreach (var (terrain, splat) in _splatArrays)
        {
            if (splat.Albedo?.Gpu is not { } albedo)
                continue;
            var bytes = splat.ResidentBytes();
            var streamed = splat.Streamed;
            int size = streamed is null ? (int)albedo.Width : splat.LayerSize, levels = streamed?.Levels ?? (int)albedo.Image.MipLevels;
            var resident = streamed?.Resident ?? 0;
            var finest = -1;
            for (var i = 0; i < terrain.LayerCount; i++)
            {
                var layerLevel = Recent(splat.LayerRequestFrames[i], now) ? splat.LayerRequests[i] : -1;
                if (layerLevel >= 0 && (finest < 0 || layerLevel < finest))
                    finest = layerLevel;
                report.AddLayer(terrain.Layers[i], i, size, layerLevel, resident);
            }

            report.AddTerrainArrays(size, levels, bytes, finest, resident, streamed?.ImageBytes(0) ?? 0);
        }

        report.Finish();
    }

    /// <summary>The GPU copy of <paramref name="texture"/> in <paramref name="colorSpace"/>, if a material uploaded it (tests).</summary>
    internal TextureGpu? FindTexture(Texture2D texture, TextureColorSpace colorSpace)
    {
        foreach (var ((t, space, _), gpu) in _textures) // one per slot with block compression (ADR 0301): the first
            if (t == texture && space == colorSpace)
                return gpu;
        return null;
    }

    /// <summary>The shared layer arrays of <paramref name="material"/>, once prepared (tests).</summary>
    internal TerrainSplatArrays? FindSplat(TerrainSplatMaterial3D material) =>
        _splatArrays.TryGetValue(material, out var arrays) ? arrays : null;

    private static bool Recent(ulong frame, ulong now) => frame != 0 && now - (frame >> 16) <= TextureMipRequest.RecentFrames;
}
