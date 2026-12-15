using Silk.NET.Vulkan;

namespace MainframeEngine;

/// <summary>
/// <see cref="TerrainSplatMaterial3D"/> in the mesh renderer (ADR 0156): a second set-2 layout (UBO, two samplers, three
/// layer arrays, the weight-map array) and a second pipeline layout sharing sets 0 and 1, so the frame and shadow sets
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
    /// Images in the terrain splat set: three layer arrays and one weight-map array (the two or three maps are its
    /// layers, so twelve layers stay within the fragment stage's 16 sampled images).
    /// </summary>
    internal const int SplatSetImages = 4;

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
        ];
        _splatLayout = PipelineBuilder.CreateSetLayout(_ctx, bindings, "terrain splat set 2");
        _splatPipelineLayout = _ctx.Frame.CreatePipelineLayout(_shadowDescriptors, [_splatLayout], "mesh (terrain splat)");
        _splatSets = new MaterialDescriptorAllocator(_ctx, _splatLayout, SplatSetSamplers, SplatSetImages);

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
        var data = (gpu.Terrain ?? material.Terrain)?.Data;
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

    // Re-packs the layer arrays when their textures changed and re-uploads the parameters when the material changed.
    private void PrepareSplatArrays(TerrainSplatArrays arrays, TerrainSplatMaterial3D material)
    {
        var stamp = TerrainLayerPacker.ContentStamp(material);
        if (arrays.PackedStamp != stamp)
        {
            arrays.PackedStamp = stamp;
            var packed = TerrainLayerPacker.Pack(material);
            arrays.Albedo?.Dispose();
            arrays.Normal?.Dispose();
            arrays.Orm?.Dispose();
            arrays.Albedo = new Texture2DArrayGpu(_ctx, packed.Albedo, TextureColorSpace.Srgb);
            arrays.Normal = new Texture2DArrayGpu(_ctx, packed.Normal, TextureColorSpace.Linear);
            arrays.Orm = new Texture2DArrayGpu(_ctx, packed.Orm, TextureColorSpace.Linear);
            arrays.Packs++;
        }

        arrays.Albedo!.Update();
        arrays.Normal!.Update();
        arrays.Orm!.Update();

        if (arrays.UploadedVersion != material.Version || arrays.Params is null)
        {
            arrays.UploadedVersion = material.Version;
            arrays.Params ??= GpuBuffer.Create(_ctx, TerrainSplatParams.Size, BufferUsageFlags.UniformBufferBit, GpuMemoryUsage.DeviceLocal);
            var parameters = TerrainSplatParams.From(material);
            arrays.Params.Upload(new ReadOnlySpan<byte>(&parameters, TerrainSplatParams.Size));
        }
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

    private void WriteSplatSet(TerrainSplatGpu splat)
    {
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

        var writes = stackalloc WriteDescriptorSet[3];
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
        _ctx.Vk.UpdateDescriptorSets(_ctx.Device, 3, writes, 0, null);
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
