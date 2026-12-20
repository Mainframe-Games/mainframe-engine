using Silk.NET.Vulkan;

namespace MainframeEngine;

/// <summary>
/// A ring of descriptor sets binding a colour-correction LUT (<see cref="PostProcessSettings.AdjustmentColorCorrection"/>):
/// the colour grade's set 1 (a <see cref="LutSpace.Display"/> LUT) and the post tonemap's set 2 (a
/// <see cref="LutSpace.SceneLog"/> LUT, #307), one ring per pass. <c>MaxFramesInFlight + 1</c> sets, each frame binds one,
/// and a new LUT (another texture, or the same one changed) is written into the slot no frame in flight can still bind, so
/// no set in use is ever rewritten; the previous texture goes through the deletion queue. Without a LUT (or before it
/// uploads) the set binds a 2³ identity volume. Allocates nothing per frame.
/// </summary>
internal sealed unsafe class LutSets : IDisposable
{
    private const int Slots = IVulkanContext.MaxFramesInFlight + 1;

    private readonly IVulkanContext _ctx;
    private readonly DescriptorPool _pool;
    private readonly DescriptorSet[] _sets = new DescriptorSet[Slots];
    private readonly ulong[] _usedFrame = new ulong[Slots];
    private readonly GpuTexture _identity;
    private Texture3DGpu? _lut;
    private int _lutGeneration = -1; // the Texture3DGpu generation _serial counts
    private int _serial;             // bumped on every new LUT upload
    private int _key;                // what the current slot binds: 0 the identity, else a _serial
    private int _slot = -1;

    public LutSets(IVulkanContext ctx, string name)
    {
        _ctx = ctx;
        Layout = PipelineBuilder.CreateSetLayout(ctx,
            [new DescriptorSetLayoutBinding { Binding = 0, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.FragmentBit }],
            name + " lut");
        _pool = PipelineBuilder.CreatePool(ctx, Slots, [new DescriptorPoolSize { Type = DescriptorType.CombinedImageSampler, DescriptorCount = Slots }], name + " lut");
        for (var i = 0; i < Slots; i++)
            _sets[i] = PipelineBuilder.AllocateSet(ctx, _pool, Layout, name + " lut");

        // A 2³ identity volume for frames without a LUT (the set must bind something).
        Span<byte> identity = stackalloc byte[2 * 2 * 2 * 4];
        for (var z = 0; z < 2; z++)
            for (var y = 0; y < 2; y++)
                for (var x = 0; x < 2; x++)
                {
                    var i = ((z * 2 + y) * 2 + x) * 4;
                    identity[i] = (byte)(x * 255);
                    identity[i + 1] = (byte)(y * 255);
                    identity[i + 2] = (byte)(z * 255);
                    identity[i + 3] = 255;
                }

        _identity = GpuTexture.Create3D(ctx, 2, 2, 2, Format.R8G8B8A8Unorm, identity, TextureSampling.LinearClamp);
    }

    /// <summary>The set layout (one combined image sampler at binding 0).</summary>
    public DescriptorSetLayout Layout { get; }

    /// <summary>
    /// The set to bind this frame for <paramref name="texture"/> (null: none). <paramref name="useLut"/> comes in true
    /// when the pass wants the LUT and turns false when it is empty or not uploaded yet (the identity is bound then);
    /// <paramref name="size"/> is the bound volume's width (2 for the identity).
    /// </summary>
    public DescriptorSet For(ulong frame, Texture3D? texture, ref bool useLut, out int size)
    {
        if (!useLut)
            texture = null;
        if (texture is not null)
        {
            if (_lut is null || !ReferenceEquals(_lut.Texture, texture))
            {
                _lut?.Dispose(); // deletion-queued; a slot that binds it is never bound again before it is rewritten
                _lut = new Texture3DGpu(_ctx, texture);
                _lutGeneration = -1;
            }

            if (!_lut.Update())
                useLut = false;
            else if (_lut.Generation != _lutGeneration)
            {
                _lutGeneration = _lut.Generation;
                _serial++;
            }
        }
        else
        {
            useLut = false;
        }

        size = useLut ? texture!.Width : 2;
        var wanted = useLut ? _serial : 0; // 0: the identity volume
        if (_slot >= 0 && _key == wanted)
        {
            _usedFrame[_slot] = frame;
            return _sets[_slot];
        }

        for (var i = 1; i <= Slots; i++)
        {
            var slot = (_slot + i + Slots) % Slots;
            if (_usedFrame[slot] != 0 && frame - _usedFrame[slot] < (ulong)IVulkanContext.MaxFramesInFlight)
                continue;
            PipelineBuilder.WriteImage(_ctx, _sets[slot], 0, useLut ? _lut!.Gpu!.Descriptor : _identity.Descriptor);
            _slot = slot;
            _key = wanted;
            _usedFrame[slot] = frame;
            return _sets[slot];
        }

        throw new InvalidOperationException("Every LUT set is in flight."); // unreachable: one slot per frame
    }

    /// <summary>Hands everything to the deletion queue (sets may still be in flight).</summary>
    public void Retire()
    {
        _lut?.Dispose();
        _identity.Dispose();
        _ctx.Deletions.Enqueue(GpuDeletion.Of(_pool));
        _ctx.Deletions.Enqueue(GpuDeletion.Of(Layout));
    }

    /// <summary>Destroys everything (the caller has waited for the device to be idle).</summary>
    public void Dispose()
    {
        _lut?.Dispose();
        _identity.Dispose();
        _ctx.Vk.DestroyDescriptorPool(_ctx.Device, _pool, null);
        _ctx.Vk.DestroyDescriptorSetLayout(_ctx.Device, Layout, null);
    }
}
