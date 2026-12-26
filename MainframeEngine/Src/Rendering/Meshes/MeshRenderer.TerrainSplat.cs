using System.Numerics;
using System.Runtime.InteropServices;
using Silk.NET.Vulkan;

namespace MainframeEngine;

/// <summary>
/// <see cref="TerrainSplatMaterial3D"/> in the mesh renderer (ADR 0156): a second set-2 layout (UBO, two samplers, three
/// layer arrays, the weight-map array, the height array: ADR 0301, the cells of a <see cref="SurfWater"/>) and a second pipeline layout sharing sets 0 and 1, so the frame and shadow sets
/// bound once per list stay valid when a terrain draw rebinds set 2. Splat materials keep a default
/// <see cref="MaterialGpu.Set"/> too, which the object-ID pass binds with the shared layout.
/// </summary>
internal sealed unsafe partial class MeshRenderer
{
    private DescriptorSetLayout _splatLayout;
    private PipelineLayout _splatPipelineLayout;
    private MaterialDescriptorAllocator _splatSets = null!;
    private GpuTexture _splatNoWeights = null!;

    // ADR 0296: one copy of a material's layer arrays and parameters, whatever the number of terrains drawing it.
    private readonly Dictionary<TerrainSplatMaterial3D, TerrainSplatArrays> _splatArrays = new(ReferenceEqualityComparer.Instance);

    /// <summary>Splat materials with packed layer arrays on the GPU (one per material, shared by its terrains; ADR 0296).</summary>
    internal int SplatArrayCount => _splatArrays.Count;

    /// <summary>
    /// Images in the terrain splat set: three layer arrays, one weight-map array (the two or three maps are its layers)
    /// and the height array (ADR 0301: BC4; RGBA8 arrays bind the albedo there and read its alpha): with sets 0 and 1 the
    /// fragment stage samples 15 images on set 0's lean variant, within 16 (docs/rendering/materials-and-meshes.md#binding-budget-adr-0172-0175).
    /// </summary>
    internal const int SplatSetImages = 5;

    /// <summary>Samplers in the terrain splat set: layers (repeat, anisotropic) and maps (clamp).</summary>
    internal const int SplatSetSamplers = 2;

    private void CreateSplatResources()
    {
        ReadOnlySpan<DescriptorSetLayoutBinding> bindings =
        [
            new() { Binding = 0, DescriptorType = DescriptorType.UniformBuffer, DescriptorCount = 1, StageFlags = ShaderStageFlags.FragmentBit },
            new() { Binding = 1, DescriptorType = DescriptorType.Sampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.FragmentBit },
            new() { Binding = 2, DescriptorType = DescriptorType.Sampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.FragmentBit },
            new() { Binding = 3, DescriptorType = DescriptorType.SampledImage, DescriptorCount = 1, StageFlags = ShaderStageFlags.FragmentBit },
            new() { Binding = 4, DescriptorType = DescriptorType.SampledImage, DescriptorCount = 1, StageFlags = ShaderStageFlags.FragmentBit },
            new() { Binding = 5, DescriptorType = DescriptorType.SampledImage, DescriptorCount = 1, StageFlags = ShaderStageFlags.FragmentBit },
            new() { Binding = 6, DescriptorType = DescriptorType.SampledImage, DescriptorCount = 1, StageFlags = ShaderStageFlags.FragmentBit },
            new() { Binding = 7, DescriptorType = DescriptorType.SampledImage, DescriptorCount = 1, StageFlags = ShaderStageFlags.FragmentBit },
            new() { Binding = 8, DescriptorType = DescriptorType.StorageBuffer, DescriptorCount = 1, StageFlags = ShaderStageFlags.FragmentBit },
            new() { Binding = 9, DescriptorType = DescriptorType.StorageBuffer, DescriptorCount = 1, StageFlags = ShaderStageFlags.FragmentBit },
            new() { Binding = 10, DescriptorType = DescriptorType.StorageBuffer, DescriptorCount = 1, StageFlags = ShaderStageFlags.FragmentBit },
        ];
        _splatLayout = PipelineBuilder.CreateSetLayout(_ctx, bindings, "terrain splat set 2");
        _splatPipelineLayout = _ctx.Frame.CreatePipelineLayout(_shadowDescriptors, [_splatLayout], "mesh (terrain splat)",
            lean: true); // ADR 0299: 3 + 5 + 7 = 15 sampled images (the full set 0 would make 17)
        _splatSets = new MaterialDescriptorAllocator(_ctx, _splatLayout, SplatSetSamplers, SplatSetImages, storage: 3);

        // Weight maps of a material without a (Realistic) terrain: one zero layer, which every map reads (layer 0 everywhere).
        ReadOnlySpan<byte> none = [0, 0, 0, 0];
        _splatNoWeights = GpuTexture.Create2DArray(_ctx, 1, 1, 1, none, TextureColorSpace.Linear, TextureSampling.LinearClamp);
    }

    /// <summary>The pipeline layout of a shader set: the terrain splat layout, the water-scene layout (ADR 0173), or the shared mesh layout.</summary>
    private PipelineLayout LayoutFor(ShaderSetId shaders) =>
        shaders == ShaderSetId.MeshTerrainSplat ? _splatPipelineLayout : UsesSceneLayout(shaders) ? _waterScenePipelineLayout : _pipelineLayout;

    /// <summary>
    /// Brings one terrain's splat state up to date: the material's shared arrays and parameters (once per frame), the
    /// terrain's weight maps (<see cref="MaterialGpu.Terrain"/>, else the material's linked terrain) and the set, rewritten
    /// when any image moved. Allocation-free when nothing changed.
    /// </summary>
    private void PrepareSplat(MaterialGpu gpu, TerrainSplatMaterial3D material)
    {
        var splat = gpu.Splat ??= new TerrainSplatGpu(AcquireSplatArrays(material));
        var arrays = splat.Arrays;
        var frame = CurrentFrame;
        if (arrays.PreparedFrame != frame)
        {
            arrays.PreparedFrame = frame;
            PrepareSplatArrays(arrays, material);
        }

        // The terrain's weight maps as one array (painting re-uploads it; a third map, layers 8–11, comes as a new array).
        var rewrite = false;
        var data = gpu.Terrain ?? material.Ground;
        var weights = data is { Profile: TerrainProfile.Realistic } ? data.GetSplatArray() : null;
        if (!ReferenceEquals(splat.Weights?.Texture, weights))
        {
            splat.DisposeWeights();
            if (weights is not null)
                splat.Weights = new Texture2DArrayGpu(_ctx, weights, TextureColorSpace.Linear);
            rewrite = true;
        }

        splat.Weights?.Update();

        if (rewrite || splat.Set.Handle == 0 || splat.SetStamp != splat.CurrentStamp())
            WriteSplatSet(splat);
    }

    // Re-packs the layer arrays when their textures changed (block-compressed ones on the thread pool, the old arrays bound
    // until they are ready, ADR 0301) and re-uploads the parameters when the material changed.
    private void PrepareSplatArrays(TerrainSplatArrays arrays, TerrainSplatMaterial3D material)
    {
        var stamp = TerrainLayerPacker.ContentStamp(material);
        if (arrays.PackedStamp != stamp && !PrepareStreamedArrays(arrays, material, stamp))
        {
            TerrainLayerPacker.Packed? packed = null;
            if (TerrainLayerPacker.UsesCompression(material, _ctx))
            {
                var task = TerrainLayerPacker.PackAsync(material, stamp);
                if (task.IsCompleted || arrays.Albedo is null)
                {
                    if (!task.IsCompleted)
                    {
                        var started = System.Diagnostics.Stopwatch.GetTimestamp();
                        task.Wait();
                        Log.Info($"[Terrain] Waited {System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds:F0} ms for {material}'s compressed layers.");
                    }

                    packed = task.Result;
                    TerrainLayerPacker.Taken(material);
                }
            }
            else
            {
                packed = TerrainLayerPacker.Pack(material);
            }

            if (packed is { } layers)
            {
                arrays.PackedStamp = stamp;
                arrays.DisposeArrays();
                arrays.Albedo = new Texture2DArrayGpu(_ctx, layers.Albedo, TextureColorSpace.Srgb);
                arrays.Normal = new Texture2DArrayGpu(_ctx, layers.Normal, TextureColorSpace.Linear);
                arrays.Orm = new Texture2DArrayGpu(_ctx, layers.Orm, TextureColorSpace.Linear);
                arrays.Height = layers.Height is { } height ? new Texture2DArrayGpu(_ctx, height, TextureColorSpace.Linear) : null;
                arrays.LayerSize = TerrainLayerPacker.WholeSize(material);
                arrays.Packs++;
            }
        }

        arrays.Albedo!.Update();
        arrays.Normal!.Update();
        arrays.Orm!.Update();
        arrays.Height?.Update();

        var heightArray = arrays.Height is not null;
        if (arrays.UploadedVersion != material.Version || arrays.Params is null || arrays.UploadedHeightArray != heightArray)
        {
            arrays.UploadedVersion = material.Version;
            arrays.UploadedHeightArray = heightArray;
            arrays.Params ??= GpuBuffer.Create(_ctx, TerrainSplatParams.Size, BufferUsageFlags.UniformBufferBit, GpuMemoryUsage.DeviceLocal);
            var parameters = TerrainSplatParams.From(material, heightArray);
            arrays.Params.Upload(new ReadOnlySpan<byte>(&parameters, TerrainSplatParams.Size));
        }
    }

    /// <summary>
    /// The layer size <paramref name="material"/>'s arrays stream at (its <see cref="TerrainSplatMaterial3D.LayerTextureSize"/>
    /// within the device's image limit), or 0 when they are packed whole: streaming is off, they are RGBA8, or every level
    /// is in the tail.
    /// </summary>
    internal int StreamedLayerSize(TerrainSplatMaterial3D material)
    {
        if (!Streamer.Enabled || !TerrainLayerPacker.UsesCompression(material, _ctx))
            return 0;
        if (_maxImageDimension == 0)
        {
            _ctx.Vk.GetPhysicalDeviceProperties(_ctx.PhysicalDevice, out var properties);
            _maxImageDimension = (int)properties.Limits.MaxImageDimension2D;
        }

        var size = Math.Min(material.LayerTextureSize, _maxImageDimension);
        return TextureMipRequest.TailLevel(size, size) > 0 ? size : 0;
    }

    private int _maxImageDimension;

    // ADR 0302 phase 3: the arrays stream as one entry. True when handled: built from the sources prepared on the thread
    // pool, or the old arrays stay bound while they are prepared. False: pack them whole (not streamed, or it failed).
    private bool PrepareStreamedArrays(TerrainSplatArrays arrays, TerrainSplatMaterial3D material, int stamp)
    {
        var size = StreamedLayerSize(material);
        if (size == 0)
            return false;
        var task = TerrainLayerPacker.PrepareStreamedAsync(material, stamp, size);
        if (!task.IsCompleted && arrays.Albedo is not null)
            return true;
        if (!task.IsCompleted)
        {
            var started = System.Diagnostics.Stopwatch.GetTimestamp();
            task.Wait();
            Log.Info($"[Terrain] Waited {System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds:F0} ms for {material}'s streamed layers.");
        }

        TerrainLayerPacker.Taken(material);
        if (task.Result is not { } sources || !BuildStreamedArrays(arrays, sources, material))
            return false;
        arrays.PackedStamp = stamp;
        arrays.Packs++;
        return true;
    }

    // The four arrays with only their tails (levels of 256 px or less) read now, registered with the streamer.
    private bool BuildStreamedArrays(TerrainSplatArrays arrays, TerrainLayerPacker.StreamedSources sources, TerrainSplatMaterial3D material)
    {
        var size = sources.Size;
        var levels = MipChain.LevelCount(size, size);
        var tail = TextureMipRequest.TailLevel(size, size);
        var (tailSize, _) = MipChain.LevelSize(size, size, tail);
        var layers = sources.Maps[0].Length;
        var files = new Dictionary<string, (ContentFileHandle File, (long Offset, long Length)[] Levels)>(StringComparer.Ordinal);
        var images = new StreamedImage[sources.Maps.Length];
        var gpus = new GpuTexture?[sources.Maps.Length];
        try
        {
            for (var m = 0; m < images.Length; m++)
            {
                var format = TerrainLayerPacker.StreamedFormats[m];
                var layerSources = new StreamedLayerSource[layers];
                for (var i = 0; i < layers; i++)
                {
                    var layer = sources.Maps[m][i];
                    if (layer.Path is not { } path)
                    {
                        layerSources[i] = new StreamedLayerSource { Solid = layer.Solid };
                        continue;
                    }

                    var owns = !files.TryGetValue(path, out var open);
                    if (owns)
                    {
                        var file = ContentFiles.OpenHandle(path);
                        try
                        {
                            open = (file, TerrainLayerPacker.ReadKtx2Header(file, path).Levels);
                        }
                        catch
                        {
                            file.Dispose();
                            throw;
                        }

                        files.Add(path, open);
                    }

                    if (open.Levels.Length < layer.Skip + levels)
                        throw new InvalidDataException($"'{path}' has {open.Levels.Length} levels, not {layer.Skip + levels}.");
                    layerSources[i] = new StreamedLayerSource { File = open.File, FileLevels = open.Levels, Skip = layer.Skip, OwnsFile = owns };
                }

                // The tail: level-major, every layer within each level.
                long bytes = 0;
                for (var level = tail; level < levels; level++)
                {
                    var (w, h) = MipChain.LevelSize(size, size, level);
                    bytes += (long)FormatInfo.LevelBytes(format, (uint)w, (uint)h) * layers;
                }

                var data = new byte[bytes];
                long at = 0;
                for (var level = tail; level < levels; level++)
                {
                    var (w, h) = MipChain.LevelSize(size, size, level);
                    var layerBytes = (int)FormatInfo.LevelBytes(format, (uint)w, (uint)h);
                    foreach (var source in layerSources)
                    {
                        var span = data.AsSpan((int)at, layerBytes);
                        if (source.Solid is { } block)
                        {
                            for (var b = 0; b < span.Length; b += block.Length)
                                block.CopyTo(span[b..]);
                        }
                        else
                        {
                            var (offset, length) = source.FileLevels[level + source.Skip];
                            if (length != layerBytes)
                                throw new InvalidDataException($"a layer source's level {level + source.Skip} is {length} bytes, not {layerBytes}.");
                            source.File!.Read(offset, span);
                        }

                        at += layerBytes;
                    }
                }

                var srgb = m == 0;
                gpus[m] = GpuTexture.CreateFromLevels(_ctx, new CompressedImage(format, tailSize, tailSize, layers, levels - tail, data),
                    srgb ? TextureColorSpace.Srgb : TextureColorSpace.Linear,
                    srgb ? TerrainLayerPacker.AlbedoSampling : TerrainLayerPacker.DataSampling, arrayView: true, samplerLevels: levels);
                images[m] = new StreamedImage
                {
                    Texture = gpus[m]!,
                    Format = format,
                    Width = size,
                    Height = size,
                    Layers = layers,
                    ViewType = ImageViewType.Type2DArray,
                    Sources = layerSources,
                };
            }
        }
        catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            foreach (var (file, _) in files.Values)
                file.Dispose();
            foreach (var gpu in gpus)
                gpu?.Dispose();
            Log.Warning($"[Terrain] {material}'s layers cannot stream ({e.Message}); they load whole.");
            return false;
        }

        arrays.DisposeArrays();
        arrays.Albedo = new Texture2DArrayGpu(_ctx, gpus[0]!, TextureColorSpace.Srgb);
        arrays.Normal = new Texture2DArrayGpu(_ctx, gpus[1]!, TextureColorSpace.Linear);
        arrays.Orm = new Texture2DArrayGpu(_ctx, gpus[2]!, TextureColorSpace.Linear);
        arrays.Height = new Texture2DArrayGpu(_ctx, gpus[3]!, TextureColorSpace.Linear);
        arrays.LayerSize = size;
        arrays.Streamer = Streamer;
        arrays.Streamed = new StreamedEntry
        {
            Images = images,
            Terrain = arrays,
            Name = "Terrain layer arrays",
            Levels = levels,
            TailLevel = tail,
            Resident = tail,
            Requested = -1,
        };
        Streamer.Register(arrays.Streamed);
        return true;
    }

    private TerrainSplatArrays AcquireSplatArrays(TerrainSplatMaterial3D material)
    {
        if (!_splatArrays.TryGetValue(material, out var arrays))
        {
            arrays = new TerrainSplatArrays();
            _splatArrays.Add(material, arrays);
        }

        arrays.RefCount++;
        return arrays;
    }

    /// <summary>
    /// Binds a terrain's set 2 and pushes where the simulated water is that wets its ground (<see cref="Surf"/>). The set is written here
    /// when the water came or went, for the renderer learns of it only when it draws the world.
    /// </summary>
    private void BindSplat(CommandBuffer cb, TerrainSplatGpu splat)
    {
        if (!ReferenceEquals(splat.SurfCells, SurfCells) || !ReferenceEquals(splat.SurfRelief, SurfRelief(0)))
            WriteSplatSet(splat);
        var set = splat.Set;
        _ctx.Vk.CmdBindDescriptorSets(cb, PipelineBindPoint.Graphics, _splatPipelineLayout, 2, 1, &set, 0, null);
        var push = new SurfPush { Patch = Surf.Place, Grid = Surf.Grid, Sea = Surf.Relief?[0].Buffer is null || Surf.Relief[1].Buffer is null ? new Vector4(Surf.Level, 0f, 0f, 0f) : new Vector4(Surf.Level, Surf.Tracks.X, Surf.Tracks.Y, Surf.Tracks.Z) };
        _ctx.Vk.CmdPushConstants(cb, _splatPipelineLayout, FrameContext.PushConstantStages, 0, (uint)sizeof(SurfPush), &push);
    }

    /// <summary>The push block of <c>Terrain/TerrainSplat.vk.frag</c> (48 bytes).</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct SurfPush
    {
        public Vector4 Patch; // SurfPatch.Place
        public Vector4 Grid;  // SurfPatch.Grid
        public Vector4 Sea;   // SurfPatch.Level, SurfPatch.Tracks
    }

    private void WriteSplatSet(TerrainSplatGpu splat)
    {
        (splat.SurfCells, splat.SurfRelief) = (SurfCells, SurfRelief(0));
        _splatSets.Free(splat.SetPool, splat.Set);
        splat.Set = _splatSets.Allocate(out var pool);
        splat.SetPool = pool;
        splat.SetStamp = splat.CurrentStamp();

        var arrays = splat.Arrays;
        var albedo = arrays.Albedo!.Gpu!;
        var weights = splat.Weights?.Gpu ?? _splatNoWeights;
        var buffer = arrays.Params!.Descriptor(0, TerrainSplatParams.Size);
        var images = stackalloc DescriptorImageInfo[2 + SplatSetImages];
        images[0] = new DescriptorImageInfo { Sampler = albedo.Sampler };
        images[1] = new DescriptorImageInfo { Sampler = _splatNoWeights.Sampler }; // linear clamp (the maps' own sampler is the same)
        images[2] = new DescriptorImageInfo { ImageView = albedo.View, ImageLayout = ImageLayout.ShaderReadOnlyOptimal };
        images[3] = new DescriptorImageInfo { ImageView = arrays.Normal!.Gpu!.View, ImageLayout = ImageLayout.ShaderReadOnlyOptimal };
        images[4] = new DescriptorImageInfo { ImageView = arrays.Orm!.Gpu!.View, ImageLayout = ImageLayout.ShaderReadOnlyOptimal };
        images[5] = new DescriptorImageInfo { ImageView = weights.View, ImageLayout = ImageLayout.ShaderReadOnlyOptimal };
        images[6] = new DescriptorImageInfo { ImageView = arrays.HeightView(), ImageLayout = ImageLayout.ShaderReadOnlyOptimal };

        var surf = stackalloc DescriptorBufferInfo[3];
        surf[0] = new DescriptorBufferInfo(SurfCells.Handle, 0, Vk.WholeSize);
        surf[1] = new DescriptorBufferInfo(SurfRelief(0).Handle, 0, Vk.WholeSize);
        surf[2] = new DescriptorBufferInfo(SurfRelief(1).Handle, 0, Vk.WholeSize);
        var writes = stackalloc WriteDescriptorSet[4];
        writes[0] = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet,
            DstSet = splat.Set,
            DstBinding = 0,
            DescriptorCount = 1,
            DescriptorType = DescriptorType.UniformBuffer,
            PBufferInfo = &buffer,
        };
        writes[1] = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet,
            DstSet = splat.Set,
            DstBinding = 1,
            DescriptorCount = 2,
            DescriptorType = DescriptorType.Sampler,
            PImageInfo = images,
        };
        writes[2] = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet,
            DstSet = splat.Set,
            DstBinding = 3,
            DescriptorCount = SplatSetImages,
            DescriptorType = DescriptorType.SampledImage,
            PImageInfo = images + 2,
        };
        writes[3] = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet,
            DstSet = splat.Set,
            DstBinding = 8,
            DescriptorCount = 3,
            DescriptorType = DescriptorType.StorageBuffer,
            PBufferInfo = surf,
        };
        _ctx.Vk.UpdateDescriptorSets(_ctx.Device, 4, writes, 0, null);
    }

    private void DestroySplat(MaterialGpu gpu)
    {
        if (gpu.Splat is not { } splat)
            return;
        _splatSets.Free(splat.SetPool, splat.Set);
        splat.Set = default;
        splat.DisposeWeights();
        gpu.Splat = null;
        if (--splat.Arrays.RefCount > 0)
            return;
        splat.Arrays.Dispose();
        _splatArrays.Remove((TerrainSplatMaterial3D)gpu.Material);
    }

    private void DisposeSplatResources()
    {
        foreach (var arrays in _splatArrays.Values)
            arrays.Dispose();
        _splatArrays.Clear();
        _splatSets.Dispose();
        _splatNoWeights.Dispose();
        _ctx.Deletions.Enqueue(GpuDeletion.Of(_splatPipelineLayout));
        _ctx.Deletions.Enqueue(GpuDeletion.Of(_splatLayout));
    }
}
