using System.Numerics;
using System.Runtime.InteropServices;
using MainframeEngine.Ecs;
using Silk.NET.Vulkan;

namespace MainframeEngine.RenderTests.Host.Scenes;

using Color = System.Drawing.Color;

/// <summary>
/// #442: <c>--count</c> entities with meshes of one or more surfaces and levels of detail, visibility ranges, mirrored scales and blended
/// materials, culled on the GPU. Every few frames the camera and hundreds of entities change, some come and some go; when that has settled
/// the scene reads back what the GPU draws and compares it with the instances the CPU's culling lists for the same view, bucket by bucket.
/// With <c>--alloc</c> fifty of them move up and down every frame, and nothing is read back.
/// </summary>
public sealed class GpuSceneScene(HostOptions host) : RenderTestGame(host)
{
    private const int Round = 6; // changes in its first frame, drawn from the next on, read back in its fourth

    // One instance for each plane of the frustum may be on the other side of it: the GPU's sums round differently (issue #442).
    private const int Tolerance = 6;

    private readonly Random _random = new(442);
    private readonly List<Entity> _entities = [];
    private readonly MeshViewDraws _reference = new();
    private readonly List<(ulong Key, int Command)> _commands = [];
    private readonly List<(ulong Key, uint ObjectId)> _fromCpu = [];
    private readonly List<(ulong Key, uint ObjectId)> _expected = [];
    private ResourceHandle<Mesh>[] _meshes = [];
    private ResourceHandle<Material>[] _materials = [];
    private Entity _camera;
    private GpuBuffer? _args, _instances;
    private uint _readAt;
    private int _compared, _drawn, _different;
    private float _size;
    private bool _steady;

    protected override void LoadScene()
    {
        _steady = Host.AllocationMeasuredFrames > 0;
        var count = Host.Count > 0 ? Host.Count : 20_000;
        _size = MathF.Sqrt(count) * 1.5f;
        Servers.Render!.GpuCulling = true;

        var levels = new SphereMesh { RadialSegments = 24, Rings = 12 }.GetSurface(0);
        levels.Lods =
        [
            new MeshLod(0.02f, new SphereMesh { RadialSegments = 10, Rings = 5 }.GetSurface(0)),
            new MeshLod(0.08f, new SphereMesh { RadialSegments = 5, Rings = 3 }.GetSurface(0)),
        ];
        var sphere = new ArrayMesh();
        sphere.AddSurface(levels);
        var both = new ArrayMesh(); // a surface with levels and one without
        both.AddSurface(new BoxMesh { Size = new Vector3(0.8f) }.GetSurface(0));
        both.AddSurface(levels);
        _meshes = [ResourceHandle.Of<Mesh>(new BoxMesh()), ResourceHandle.Of<Mesh>(sphere), ResourceHandle.Of<Mesh>(both)];
        _materials =
        [
            default,
            ResourceHandle.Of<Material>(new StandardMaterial3D { AlbedoColor = Color.IndianRed }),
            ResourceHandle.Of<Material>(new StandardMaterial3D { AlbedoColor = Color.SeaGreen, NextPass = new StandardMaterial3D { AlbedoColor = Color.White } }),
            ResourceHandle.Of<Material>(new StandardMaterial3D { AlbedoColor = Color.FromArgb(120, 90, 140, 220), Transparency = AlphaMode.Blend }),
        ];
        World.SetResource(new SceneEnvironment { AmbientEnergy = 0.5f });
        _camera = World.Spawn(new LocalTransform(new Vector3(0f, 3f, 0f)), new CameraView { Fov = 60f, Far = _size });
        World.Spawn(new LocalTransform(new Vector3(0f, 10f, 0f), Quaternion.CreateFromYawPitchRoll(0.5f, -1f, 0f)), new DirectionalLightSource { Shadow = new LightShadow { Casts = false } });
        for (var i = 0; i < count; i++)
            Spawn();
    }

    protected override void UpdateScene(in GameTime gameTime)
    {
        var frame = (uint)gameTime.FrameCount;
        if (_steady)
        {
            for (var i = 0; i < 50; i++) // the same ones, which stay in their chunks: what is in view does not grow
                World.Get<LocalTransform>(_entities[i * 20]).Translation.Y = _random.NextSingle() * 4f;
            return;
        }

        if (_readAt != 0 && frame >= _readAt)
            Compare(frame);
        if (frame % Round == 1 && frame > 1)
            Change();
        if (frame % Round == 4 && frame > Round)
            Reference();
        if (frame == Host.MaxFrames - 1 && (_compared < 5 || _drawn < 1000))
            Fail($"the scene tests nothing: {_compared} comparisons of {_drawn} instances");
    }

    private void Spawn()
    {
        var entity = World.Spawn(Place(), new MeshInstance(_meshes[_random.Next(_meshes.Length)], _materials[Math.Max(_random.Next(-6, _materials.Length), 0)]));
        if (_random.Next(8) == 0)
            World.Add(entity, new VisibilityRange(_random.Next(3) * 10f, 30f + _random.Next(3) * 30f) { EndMargin = _random.Next(3) == 0 ? 5f : 0f });
        _entities.Add(entity);
    }

    private void Change()
    {
        var turn = Quaternion.CreateFromYawPitchRoll(_random.NextSingle() * MathF.Tau, (_random.NextSingle() - 0.6f) * 0.5f, 0f);
        World.Get<LocalTransform>(_camera) = new LocalTransform(RandomPosition() * 0.5f + new Vector3(0f, 3f, 0f), turn);
        for (var i = 0; i < 300; i++)
        {
            var entity = _entities[_random.Next(_entities.Count)];
            ref var mesh = ref World.Get<MeshInstance>(entity);
            switch (_random.Next(6))
            {
                case 0: mesh.Mesh = _meshes[_random.Next(_meshes.Length)]; break;
                case 1: mesh.Material = _materials[_random.Next(_materials.Length)]; break;
                case 2: mesh.Visible = !mesh.Visible; break;
                case 3: mesh.LodBias = 0.1f + _random.NextSingle() * 2f; break;
                default: World.Get<LocalTransform>(entity) = Place(); break;
            }
        }

        for (var i = _random.Next(200); i > 0; i--)
        {
            var index = _random.Next(_entities.Count);
            World.Despawn(_entities[index]);
            _entities[index] = _entities[^1];
            _entities.RemoveAt(_entities.Count - 1);
        }

        for (var i = _random.Next(200); i > 0; i--)
            Spawn();
    }

    private LocalTransform Place()
    {
        var scale = 0.3f + _random.NextSingle() * 1.5f;
        return new LocalTransform(RandomPosition(), Quaternion.CreateFromYawPitchRoll(_random.NextSingle() * 6f, _random.NextSingle(), 0f),
            new Vector3(_random.Next(10) == 0 ? -scale : scale, scale, scale));
    }

    private Vector3 RandomPosition() => new((_random.NextSingle() - 0.5f) * _size, _random.NextSingle() * 4f, (_random.NextSingle() - 0.5f) * _size);

    // What the CPU's culling draws of the view as it is now.
    private void Reference()
    {
        var render = Servers.Render!;
        var meshes = render.Meshes!;
        meshes.BeginPreparation();
        meshes.Prepare(_reference, Tree.Root.World3D, RenderServer.GetRenderCamera(Tree.Root, Vulkan.SwapchainExtent)!, collectCasters: false);
        _expected.Clear();
        List(_reference, _expected, null);
    }

    // The instances of a view by draw, and the commands of those the GPU counts.
    private static void List(MeshViewDraws view, List<(ulong Key, uint ObjectId)> instances, List<(ulong Key, int Command)>? commands)
    {
        var list = view.Opaque;
        for (var i = 0; i < list.Count; i++)
        {
            ref var item = ref list[i];
            if (item.Indirect is not null)
                commands!.Add((list.KeyAt(i), item.IndirectBase + item.Surface));
            else
                for (var k = item.First; k < item.First + item.Count; k++)
                    instances.Add((list.KeyAt(i), view.InstanceAt(k).ObjectId));
        }
    }

#pragma warning disable MF2008 // the hook runs after the culling passes were recorded, with no render pass active
    protected override void OnShadowPass(in GameTime gameTime)
#pragma warning restore MF2008
    {
        var frame = (uint)gameTime.FrameCount;
        if (_steady || frame % Round != 4 || frame < Round)
            return;
        var view = Servers.Render!.MainDraws;
        _commands.Clear();
        _fromCpu.Clear();
        List(view, _fromCpu, _commands);
        if (view.Gpu is not { BucketCount: > 0 } cull)
        {
            Fail($"frame {frame}: the GPU culled nothing");
            return;
        }

        CopyBack(ref _args, cull.Args!);
        CopyBack(ref _instances, cull.Instances!);
        _readAt = frame + IVulkanContext.MaxFramesInFlight + 1;
    }

    private void CopyBack(ref GpuBuffer? target, GpuBuffer source)
    {
        if (target is null || target.Size < source.Size)
        {
            target?.Dispose();
            target = GpuBuffer.Create(Vulkan, source.Size, BufferUsageFlags.TransferDstBit, GpuMemoryUsage.Readback);
        }

        var cb = Vulkan.CurrentCommandBuffer;
        var region = new BufferCopy { Size = source.Size };
        Vulkan.Vk.CmdCopyBuffer(cb, source.Handle, target.Handle, 1, in region);
        ComputeBarriers.Memory(Vulkan, cb, PipelineStageFlags.TransferBit, AccessFlags.TransferWriteBit, PipelineStageFlags.HostBit, AccessFlags.HostReadBit);
    }

    private void Compare(uint frame)
    {
        _readAt = 0;
        var args = MemoryMarshal.Cast<byte, uint>(_args!.MappedSpan);
        var instances = MemoryMarshal.Cast<byte, uint>(_instances!.MappedSpan);
        foreach (var (key, command) in _commands)
        {
            var count = args[command * 5 + 1];
            var first = args[command * 5 + 4];
            for (var i = first; i < first + count; i++)
                _fromCpu.Add((key, instances[(int)i * (MeshInstanceData.Size / 4) + 16]));
        }

        var missing = _expected.Except(_fromCpu).ToList();
        var extra = _fromCpu.Except(_expected).ToList();
        var different = missing.Concat(extra).Select(i => i.ObjectId).Distinct().Count();
        _compared++;
        _drawn += _expected.Count;
        _different += different;
        if (different > Tolerance || _fromCpu.Count != _fromCpu.Distinct().Count())
            Fail($"frame {frame}: {_fromCpu.Count} instances with the GPU against {_expected.Count} from the CPU, {different} differ ({missing.Count} missing, {extra.Count} extra)");
        Console.WriteLine($"[GpuScene] {_expected.Count} instances in {_commands.Count} buckets, {different} differ");
    }

    protected override void DisposeScene()
    {
        _args?.Dispose();
        _instances?.Dispose();
    }
}
