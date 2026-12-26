using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using MainframeEngine.Ecs;
using Silk.NET.Vulkan;

namespace MainframeEngine;

/// <summary>
/// Works out the light probes of a <see cref="VoxelGi"/> on the GPU (docs/rendering/voxel-gi.md). Each frame one of five grids around the camera takes what stands in it, as
/// <see cref="GiPoints"/>, and the sun's and sky's light on it; an eighth of the probes sends rays through the grids; and all go into the texture that lit surfaces sample at
/// <see cref="FrameContext.ProbeVolumeBinding"/>. <see cref="Prepare"/> reads the world on the main thread, <see cref="Record"/> only what that left. Neither allocates once grown.
/// </summary>
internal sealed unsafe class VoxelGiRenderer : IDisposable
{
    public const int Levels = 5, Cascades = 3, Probes = 48, Layers = 8;
    public const int VoxelsX = 64, VoxelsY = 32, VoxelsZ = 64;

    /// <summary>The side of a voxel of the finest level (m).</summary>
    public const float FinestVoxel = 0.5f;

    private const int Voxels = VoxelsX * VoxelsY * VoxelsZ;
    private const int LevelBricks = 2048; // 4 voxels a side
    private const int Ground = 64, Columns = Ground * Ground;
    private const int CascadeProbes = Probes * Probes * Layers;
    private const int Bindings = 10;
    private const int Stride = 8; // a probe is traced every so many frames
    private const int MaxInstances = 32768, MaxBlocks = 131072;
    private const float NoGround = -1e9f;
    private static readonly float[] OutdoorSpacings = [2f, 5f, 10f];
    private static readonly float[] Spacings3 = [1f, 3f, 9f]; // without a ground, where layers are as far apart as columns
    private const float Raised = 0.3f; // of a spacing: no layer lies in a floor at 0
    private static readonly float[] LayerHeights = [0.3f, 1.2f, 3f, 6f, 10f, 15f, 21f, 28f];

    [InlineArray(Levels)]
    private struct Rows5
    {
        private Vector4 _row;
    }

    [InlineArray(Cascades)]
    private struct Rows3
    {
        private Vector4 _row;
    }

    [InlineArray(Cascades * 4)]
    private struct Cells
    {
        private int _cell;
    }

    [InlineArray(4)]
    private struct Rows4
    {
        private Vector4 _row;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Scene
    {
        public Rows5 Level;
        public Rows3 Cascade;
        public Cells Cell;
        public Cells Key;
        public Vector4 Sun;
        public Vector4 SunColor;
        public Rows4 Sky;
        public Vector4 Layers0;
        public Vector4 Layers1;
        public uint Frame, Fresh, Unused0, Unused1;
    }

    // Where the first probe of a cascade is, in probes from the middle of the world.
    private readonly record struct Place(int X, int Y, int Z);

    [StructLayout(LayoutKind.Sequential)]
    private struct Push
    {
        public uint Level, First, Mode, Stride;
    }

    private sealed class Slot
    {
        public required GpuBuffer Scene, Instances, Blocks, NewGround, ProbeGround;
        public DescriptorSet Set;
        public int Written = -1;
    }

    private readonly IVulkanContext _ctx;
    private readonly ComputeShader[] _shaders;
    private readonly ComputeKernel _splat, _resolve, _trace, _publish;
    private readonly DescriptorPool _pool;
    private readonly Slot[] _slots;
    private readonly GpuBuffer _sums, _voxels, _ground, _probes;
    private readonly GpuTexture _volume;
    private readonly VoxelGiScene _scene = new();
    private GpuBuffer? _points;
    private int _uploaded; // of the scene's points
    private long _uploadedWords;
    private int _generation;
    private bool _cleared, _disposed;

    // What Prepare leaves for Record.
    private readonly GiInstanceRow[] _instances = new GiInstanceRow[MaxInstances];
    private readonly (uint Instance, uint First)[] _blocks = new (uint, uint)[MaxBlocks];
    private readonly (float Height, uint Look)[] _newGround = new (float, uint)[Columns * Levels];
    private readonly float[] _probeGround = new float[Probes * Probes * Cascades];
    private readonly (int Level, int FirstBlock, int Blocks)[] _building = new (int, int, int)[Levels];
    private readonly Vector3[] _corners = new Vector3[Levels];
    private readonly Place[] _places = new Place[Cascades];
    private readonly Vector3[] _sky = new Vector3[9];
    private readonly Vector3[] _layerColors = new Vector3[TerrainData.MaxLayers];
    private readonly ProbeBakeSceneBuilder _colors = new();
    private Material? _groundMaterial;
    private int _layerCount;
    private Vector3 _groundColor;
    private int _instanceCount, _blockCount, _buildingCount, _next;
    private Scene _frame;
    private uint _frames;
    private bool _prepared, _started, _hasGround;
    private WorldCell _cell;
    private (TerrainData? Data, int Version, Vector3 Place) _groundOf;
    private (Vector3 Direction, Vector3 Light, Sky? Sky, float Energy, Vector3 Color, AmbientSource Source) _skyOf;

    public VoxelGiRenderer(IVulkanContext ctx)
    {
        _ctx = ctx;
        var slots = new ComputeBufferSlot[Bindings];
        for (var i = 0; i < Bindings; i++)
            slots[i] = new ComputeBufferSlot($"b{i}", i, i is 0 or 1 or 2 or 3 or 7 or 9);
        var layout = new ComputeShaderLayout(slots, sizeof(Push), 64, 1, 1) { Textures = [new ComputeTextureSlot("volume", Bindings, ComputeTextureFormat.Rgba16Float)] };
        _shaders = Array.ConvertAll<string, ComputeShader>(["Splat", "Resolve", "Trace", "Publish"],
            name => new ComputeShader($"Shaders/Gi/VoxelGi{name}.vk.comp.spv", layout, "voxel GI " + name));
        (_splat, _resolve, _trace, _publish) = (_shaders[0].Kernel(ctx), _shaders[1].Kernel(ctx), _shaders[2].Kernel(ctx), _shaders[3].Kernel(ctx));
        _pool = _splat.CreatePool(IVulkanContext.MaxFramesInFlight); // all have the same layout, so one set is for all
        _slots = new Slot[IVulkanContext.MaxFramesInFlight];
        for (var i = 0; i < _slots.Length; i++)
        {
            _slots[i] = new Slot
            {
                Scene = Dynamic(sizeof(Scene)),
                Instances = Dynamic(MaxInstances * sizeof(GiInstanceRow)),
                Blocks = Dynamic(MaxBlocks * 8),
                NewGround = Dynamic(_newGround.Length * 8),
                ProbeGround = Dynamic(_probeGround.Length * sizeof(float)),
                Set = _splat.AllocateSet(_pool),
            };
        }

        _sums = Local(Voxels * 32);
        _voxels = Local((Voxels + LevelBricks) * Levels * 12);
        _ground = Local(Columns * Levels * 12);
        _probes = Local(CascadeProbes * Cascades * 40);
        const int height = ProbeGrid.Slabs * Layers;
        _volume = GpuTexture.Create3D(ctx, Probes, height, Probes * Cascades, Format.R16G16B16A16Sfloat, new byte[Probes * height * Probes * Cascades * 8],
            TextureSampling.LinearClamp, written: true);

        GpuBuffer Dynamic(int size) => GpuBuffer.Create(ctx, (ulong)size, BufferUsageFlags.StorageBufferBit, GpuMemoryUsage.Dynamic);
        GpuBuffer Local(int size) => GpuBuffer.Create(ctx, (ulong)size, BufferUsageFlags.StorageBufferBit | BufferUsageFlags.TransferDstBit, GpuMemoryUsage.DeviceLocal);
    }

    /// <summary>What stands in the world, for tests.</summary>
    public VoxelGiScene World => _scene;

    /// <summary>Points put into voxels by the last <see cref="Prepare"/>.</summary>
    public int Points => _blockCount * GiPoints.Block;

    /// <summary>
    /// Reads what the next frame needs of <paramref name="entities"/>, shown in <paramref name="world"/> and seen from <paramref name="camera"/>: before the frame records, on the
    /// main thread.
    /// </summary>
    public void Prepare(World entities, World3D world, Vector3 camera)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var fresh = !_started || _cell != world.OriginCell;
        _cell = world.OriginCell;
        var ground = FindGround(world);
        var groundIs = (ground?.Data, ground?.Data.Version ?? 0, ground?.Position ?? default);
        var newGround = fresh || groundIs != _groundOf;
        fresh |= (groundIs.Data is null) != (_groundOf.Data is null);
        _groundOf = groundIs;
        _hasGround = ground is not null;
        if (newGround && ground is not null)
            FindGroundColors(ground);

        if (fresh || _next == 0 || _scene.HasNew)
        {
            _scene.Gather(entities, world.OriginCell);
            if (!_started && _scene.IsMaking)
            {
                _scene.Finish(); // the first picture has all light
                _scene.Gather(entities, world.OriginCell);
            }

            UploadPoints();
        }

        (_instanceCount, _blockCount, _buildingCount) = (0, 0, 0);
        if (fresh)
        {
            for (var level = 0; level < Levels; level++)
                Build(level, camera, ground);
            _next = 0;
        }
        else
        {
            Build(_next, camera, ground);
            _next = (_next + 1) % Levels;
        }

        for (var c = 0; c < Cascades; c++)
            Move(c, camera, ground, newGround);
        Light(world);
        _frame.Fresh = fresh ? 1u : 0u;
        _frame.Frame = _frames++;
        _prepared = true;
        _started = true;
    }

    /// <summary>The probes as lit surfaces see them, once <see cref="Prepare"/> ran.</summary>
    public ProbeVolumeBinding Binding(float energy, float skyOcclusion, Vector3 tint)
    {
        var first = Corner(0);
        return new ProbeVolumeBinding(_volume.Descriptor, long.MaxValue,
            new Vector4(first, 1f + Math.Clamp(skyOcclusion, 0f, 1f)),
            new Vector4(new Vector3(1f / Spacings[0]), _hasGround ? 1f : 0f),
            new Vector4(Probes, Layers, Probes, Math.Max(energy, 0f)),
            new Vector4(LayerHeights[0], LayerHeights[1], LayerHeights[2], LayerHeights[3]),
            new Vector4(LayerHeights[4], LayerHeights[5], LayerHeights[6], LayerHeights[7]),
            new Vector4(Vector3.Max(tint, Vector3.Zero), Cascades - 1))
        {
            Cascade1 = new Vector4(Corner(1), 1f / Spacings[1]),
            Cascade2 = new Vector4(Corner(2), 1f / Spacings[2]),
        };
    }

    /// <summary>Runs the kernels, before the frame's first pass that lights surfaces; no render pass is active.</summary>
    public void Record(CommandBuffer cb, Vector3 origin)
    {
        if (!_prepared || _disposed)
            return;
        _prepared = false;
        using var zone = _ctx.GpuProfiler.Zone(cb, EngineMarkers.GpuVoxelGi);
        var slot = _slots[_ctx.FrameSlot];
        Bind(slot);
        for (var l = 0; l < Levels; l++)
            _frame.Level[l] = new Vector4(_corners[l] - origin, FinestVoxel * (1 << l));
        for (var c = 0; c < Cascades; c++)
        {
            _frame.Cascade[c] = new Vector4(Corner(c) - origin, Spacings[c]);
            var place = _places[c];
            (_frame.Key[c * 4], _frame.Key[c * 4 + 1], _frame.Key[c * 4 + 2]) = (place.X, place.Y, place.Z);
            (_frame.Cell[c * 4], _frame.Cell[c * 4 + 1], _frame.Cell[c * 4 + 2]) = (Wrap(place.X, Probes), Wrap(place.Y, Layers), Wrap(place.Z, Probes));
        }

        _frame.Layers0 = new Vector4(LayerHeights[0], LayerHeights[1], LayerHeights[2], LayerHeights[3]);
        _frame.Layers1 = new Vector4(LayerHeights[4], LayerHeights[5], LayerHeights[6], LayerHeights[7]);
        slot.Scene.Write(_frame);
        for (var i = 0; i < _instanceCount; i++)
            _instances[i].Row3 -= new Vector4(origin, 0f);
        slot.Instances.Write<GiInstanceRow>(_instances.AsSpan(0, _instanceCount));
        slot.Blocks.Write<(uint, uint)>(_blocks.AsSpan(0, _blockCount));
        slot.ProbeGround.Write<float>(OnGpu(origin.Y));
        if (_hasGround)
            slot.NewGround.Write<(float, uint)>(_newGround.AsSpan(0, _buildingCount * Columns));

        var vk = _ctx.Vk;
        if (!_cleared)
        {
            _cleared = true;
            foreach (var buffer in (ReadOnlySpan<GpuBuffer>)[_sums, _voxels, _ground, _probes])
                vk.CmdFillBuffer(cb, buffer.Handle, 0, Vk.WholeSize, 0);
        }

        ComputeBarriers.BeforeCompute(_ctx, cb);

        // The levels in work: their points, then their voxels and ground, then the light on both.
        var part = _ctx.GpuProfiler.Zone(cb, EngineMarkers.GpuVoxelGiSplat);
        foreach (var (level, first, count) in _building.AsSpan(0, _buildingCount))
        {
            Use(_splat, slot.Set, cb);
            for (var done = 0; done < count; done += 65535)
                Dispatch(_splat, cb, new Push { Level = (uint)level, First = (uint)(first + done) }, Math.Min(65535, count - done));
            ComputeBarriers.ComputeToCompute(_ctx, cb);
            Use(_resolve, slot.Set, cb);
            Dispatch(_resolve, cb, new Push { Level = (uint)level, Mode = 0 }, Voxels / 64);
            ComputeBarriers.ComputeToCompute(_ctx, cb);
            Dispatch(_resolve, cb, new Push { Level = (uint)level, Mode = 4 }, LevelBricks / 64);
            ComputeBarriers.ComputeToCompute(_ctx, cb);
        }

        if (_hasGround)
        {
            for (var i = 0; i < _buildingCount; i++)
                Dispatch(_resolve, cb, new Push { Level = (uint)_building[i].Level, First = (uint)(i * Columns), Mode = 1 }, Columns / 64);
            ComputeBarriers.ComputeToCompute(_ctx, cb);
        }

        part.Dispose();
        part = _ctx.GpuProfiler.Zone(cb, EngineMarkers.GpuVoxelGiLight);
        foreach (var (level, _, _) in _building.AsSpan(0, _buildingCount))
        {
            Dispatch(_resolve, cb, new Push { Level = (uint)level, Mode = 2 }, Voxels / 64);
            if (_hasGround)
                Dispatch(_resolve, cb, new Push { Level = (uint)level, Mode = 3 }, Columns / 64);
        }

        ComputeBarriers.ComputeToCompute(_ctx, cb);
        part.Dispose();
        part = _ctx.GpuProfiler.Zone(cb, EngineMarkers.GpuVoxelGiTrace);
        Use(_trace, slot.Set, cb);
        var stride = _frame.Fresh != 0 ? 1 : Stride;
        Dispatch(_trace, cb, new Push { First = _frame.Frame * 5 % (uint)stride, Stride = (uint)stride }, (CascadeProbes * Cascades / stride + 7) / 8);
        ComputeBarriers.ComputeToCompute(_ctx, cb);

        part.Dispose();
        part = _ctx.GpuProfiler.Zone(cb, EngineMarkers.GpuVoxelGiPublish);
        const PipelineStageFlags compute = PipelineStageFlags.ComputeShaderBit, all = PipelineStageFlags.AllCommandsBit;
        ComputeBarriers.Layout(_ctx, cb, _volume.Image, ImageLayout.ShaderReadOnlyOptimal, ImageLayout.General, all, AccessFlags.ShaderReadBit, compute, AccessFlags.ShaderWriteBit);
        Use(_publish, slot.Set, cb);
        Dispatch(_publish, cb, default, CascadeProbes * Cascades / 64);
        ComputeBarriers.Layout(_ctx, cb, _volume.Image, ImageLayout.General, ImageLayout.ShaderReadOnlyOptimal, compute, AccessFlags.ShaderWriteBit, all, AccessFlags.ShaderReadBit);
        part.Dispose();
    }

    private static int Wrap(int value, int size) => ((value % size) + size) % size;

    private static void Use(ComputeKernel kernel, DescriptorSet set, CommandBuffer cb)
    {
        kernel.Bind(cb);
        kernel.BindSet(cb, set);
    }

    private void Dispatch(ComputeKernel kernel, CommandBuffer cb, in Push push, int groups)
    {
        kernel.Push(cb, push);
        if (groups > 0)
            _ctx.Vk.CmdDispatch(cb, (uint)groups, 1, 1);
    }

    // Heights are relative to the render origin on the GPU; its y is 0 (docs/rendering/render-origin.md).
    private ReadOnlySpan<float> OnGpu(float y)
    {
        System.Diagnostics.Debug.Assert(y == 0f);
        return _probeGround;
    }

    private float[] Spacings => _hasGround ? OutdoorSpacings : Spacings3;

    private Vector3 Corner(int cascade) => new Vector3(_places[cascade].X, _hasGround ? 0f : _places[cascade].Y + Raised, _places[cascade].Z) * Spacings[cascade];

    private static TerrainGround? FindGround(World3D world)
    {
        foreach (var ground in world.Grounds)
        {
            if (ground.Shown)
                return ground;
        }

        return null;
    }

    private void FindGroundColors(TerrainGround ground)
    {
        if (ReferenceEquals(_groundMaterial, ground.Material) && _groundMaterial is not null)
            return;
        _groundMaterial = ground.Material;
        var layers = ground.Data.Profile == TerrainProfile.Realistic ? _colors.LayerAlbedos(ground.Material) : [];
        _layerCount = Math.Min(layers.Length, _layerColors.Length);
        layers.AsSpan(0, _layerCount).CopyTo(_layerColors);
        _groundColor = _colors.MaterialAlbedo(ground.RenderMaterial).Color;
    }

    // Puts a level around the camera and lists what stands in it.
    private void Build(int level, Vector3 camera, TerrainGround? ground)
    {
        var cell = FinestVoxel * (1 << level);
        var snap = cell * 4f; // it moves in steps, so that voxels stay as they are for longer
        var corner = new Vector3(MathF.Floor(camera.X / snap) * snap, MathF.Floor(camera.Y / snap) * snap, MathF.Floor(camera.Z / snap) * snap)
            - new Vector3(VoxelsX, VoxelsY, VoxelsZ) * (cell * 0.5f);
        if (ground is not null)
        {
            // Trees stand on the ground: most of a level is above it, however high the camera flies.
            corner.Y = MathF.Floor((ground.HeightAt(camera.X, camera.Z) - cell * VoxelsY * 0.25f) / snap) * snap;
        }

        corner.Y -= cell * 0.5f; // a floor at 0 is in the middle of a voxel, so that it does not reach far up
        _corners[level] = corner;
        var first = _blockCount;
        var (low3, high3) = (corner, corner + new Vector3(VoxelsX, VoxelsY, VoxelsZ) * cell);
        foreach (ref readonly var item in _scene.Items)
        {
            var nearest = Vector3.Clamp(item.Middle, low3, high3);
            if ((nearest - item.Middle).LengthSquared() > item.Radius * item.Radius)
                continue;
            var m = item.Model;
            var (x, y, z) = (new Vector3(m.M11, m.M12, m.M13), new Vector3(m.M21, m.M22, m.M23), new Vector3(m.M31, m.M32, m.M33));
            var scale = MathF.Cbrt(MathF.Abs(Vector3.Dot(Vector3.Cross(x, y), z)));
            if (!(scale > 1e-6f))
                continue;
            var points = item.Points.Pick(cell * 0.5f / scale);
            var blocks = points.Count / GiPoints.Block;
            if (_instanceCount == MaxInstances || _blockCount + blocks > MaxBlocks)
                break;
            _instances[_instanceCount] = new GiInstanceRow
            {
                Row0 = new Vector4(x * points.CellSize, points.CellSize * scale),
                Row1 = new Vector4(y * points.CellSize, 0f),
                Row2 = new Vector4(z * points.CellSize, 0f),
                Row3 = new Vector4(Vector3.Transform(item.Points.Origin, m), 0f),
            };
            for (var b = 0; b < blocks; b++)
                _blocks[_blockCount++] = ((uint)_instanceCount, item.First + (uint)(points.First + b * GiPoints.Block));
            _instanceCount++;
        }

        if (ground is not null)
        {
            var into = _newGround.AsSpan(_buildingCount * Columns, Columns);
            for (var z = 0; z < Ground; z++)
            {
                for (var x = 0; x < Ground; x++)
                    into[z * Ground + x] = ColumnAt(ground, corner.X + (x + 0.5f) * cell, corner.Z + (z + 0.5f) * cell);
            }
        }

        _building[_buildingCount++] = (level, first, _blockCount - first);
    }

    private (float, uint) ColumnAt(TerrainGround ground, float x, float z)
    {
        if (!ground.Contains(x, z))
            return (NoGround, 0);
        var color = _groundColor;
        if (ground.WaterDepthAt(x, z) > 0.05f)
        {
            color = new Vector3(0.05f);
        }
        else if (_layerCount > 0)
        {
            var (sum, total) = (Vector3.Zero, 0f);
            for (var l = 0; l < _layerCount; l++)
            {
                var weight = ground.LayerWeightAt(l, x, z);
                (sum, total) = (sum + _layerColors[l] * weight, total + weight);
            }

            if (total > 0f)
                color = sum / total;
        }

        return (ground.HeightAt(x, z), TreeVoxelBaker.Pack(color, ground.SmoothNormalAt(x, z), 1f, leaf: false));
    }

    // Keeps a cascade around the camera. Its probes stay where they are; the ones left behind become those ahead.
    private void Move(int cascade, Vector3 camera, TerrainGround? ground, bool newGround)
    {
        var spacing = Spacings[cascade];
        var place = new Place((int)MathF.Round(camera.X / spacing) - Probes / 2,
            ground is null ? (int)MathF.Round(camera.Y / spacing) - Layers * 3 / 4 : 0, (int)MathF.Round(camera.Z / spacing) - Probes / 2);
        if (place == _places[cascade] && !newGround)
            return;
        _places[cascade] = place;
        if (ground is null)
            return;
        var corner = Corner(cascade);
        for (var z = 0; z < Probes; z++)
        {
            for (var x = 0; x < Probes; x++)
            {
                // Past the edge of the map: the height at the edge.
                var (gx, gz) = (corner.X + x * spacing, corner.Z + z * spacing);
                var (low, size) = (ground.Position, ground.Data.Grid.Size);
                _probeGround[(cascade * Probes + z) * Probes + x] = ground.HeightAt(Math.Clamp(gx, low.X, low.X + size), Math.Clamp(gz, low.Z, low.Z + size));
            }
        }
    }

    private void Light(World3D world)
    {
        var suns = world.Lights.DirectionalLights;
        var sun = suns.Count > 0 ? suns[0] : null;
        var direction = sun is null ? Vector3.UnitY : -Vector3.Normalize(sun.Direction);
        var light = sun is null ? Vector3.Zero : sun.LinearColor * sun.Intensity;
        _frame.Sun = new Vector4(direction, _hasGround ? 1f : 0f);
        _frame.SunColor = new Vector4(light, 0f);
        if (world.ActiveEnvironment is not { } environment)
        {
            for (var i = 0; i < 4; i++)
                _frame.Sky[i] = default;
            return;
        }

        var now = (direction, light, environment.Sky, environment.AmbientEnergy, environment.AmbientColor, environment.AmbientSource);
        if (now == _skyOf && _frames % 32 != 0)
            return;
        _skyOf = now;
        ProbeBakeSceneBuilder.SkyInto(environment, environment.AmbientEnergy, direction, light, _sky);
        for (var i = 0; i < 4; i++)
            _frame.Sky[i] = new Vector4(_sky[i], 0f);
    }

    private void UploadPoints()
    {
        var all = _scene.Uploaded;
        if (_points is null || _uploadedWords < _scene.Words)
        {
            var needed = (ulong)Math.Max(_scene.Words, 2) * sizeof(uint);
            if (_points is null || _points.Size < needed)
            {
                _points?.Dispose();
                _points = GpuBuffer.Create(_ctx, Math.Max(BitOperations.RoundUpToPowerOf2(needed), 1UL << 16), BufferUsageFlags.StorageBufferBit | BufferUsageFlags.TransferDstBit,
                    GpuMemoryUsage.DeviceLocal);
                (_uploaded, _uploadedWords) = (0, 0);
                _generation++;
            }

            for (; _uploaded < all.Count; _uploaded++)
            {
                var data = all[_uploaded].Data;
                _points.Upload(MemoryMarshal.AsBytes<uint>(data), (ulong)_uploadedWords * sizeof(uint));
                _uploadedWords += data.Length;
            }
        }
    }

    // The frame that last used the slot has finished, so its set can be written.
    private void Bind(Slot slot)
    {
        if (slot.Written == _generation)
            return;
        slot.Written = _generation;
        _splat.WriteSet(slot.Set, [slot.Scene.Handle, _points!.Handle, slot.Instances.Handle, slot.Blocks.Handle, _sums.Handle, _voxels.Handle, _ground.Handle,
            slot.NewGround.Handle, _probes.Handle, slot.ProbeGround.Handle]);
        _splat.WriteTextures(slot.Set, [_volume.Image.View]);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _scene.Finish();
        foreach (var slot in _slots)
        {
            slot.Scene.Dispose();
            slot.Instances.Dispose();
            slot.Blocks.Dispose();
            slot.NewGround.Dispose();
            slot.ProbeGround.Dispose();
        }

        _points?.Dispose();
        _sums.Dispose();
        _voxels.Dispose();
        _ground.Dispose();
        _probes.Dispose();
        _volume.Dispose();
        _splat.ReleasePool(_pool);
        foreach (var shader in _shaders)
            shader.Dispose();
    }
}
