using System.Numerics;
using System.Runtime.InteropServices;
using MainframeEngine.Ecs;
using Silk.NET.Vulkan;

namespace MainframeEngine.RenderTests.Host.Scenes;

using Color = System.Drawing.Color;

/// <summary>
/// #442: <c>--count</c> entities with meshes of one or more surfaces and levels of detail, visibility ranges, mirrored scales and blended
/// materials, culled on the GPU. Every few frames the camera and hundreds of entities change, some come and some go; when that has settled
/// the scene reads back what the GPU draws and compares it with the instances the CPU's culling lists for the same view, bucket by bucket, and in every other round the same for each
/// shadow pass: cascades (two of them coarse), a spot light's and the six faces of a point light's.
/// With <c>--alloc</c> fifty of them move up and down every frame, and nothing is read back; with <c>--profile</c> besides, none is blended, to time
/// the culling (docs/rendering/gpu-scene.md#tests): of what the camera sees from among them, or with <paramref name="all"/> (<c>gpu-scene-all</c>) of all of them from above.
/// </summary>
public sealed class GpuSceneScene(HostOptions host, bool all = false) : RenderTestGame(host)
{
    private const int Moving = 50; // with --alloc
    private const int Round = 6; // changes in its first frame, drawn from the next on, read back in its fourth and fifth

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
    private string _what = "";
    private int _compared, _drawn, _passes, _casters, _tolerance;
    private int _onCpu; // casters with a range that fades, which the CPU culls: only their number is compared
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
        if (_steady && Host.Profile)
        {
            if (all)
            {
                World.Get<LocalTransform>(_camera) = new LocalTransform(new Vector3(0f, _size, 0f), Quaternion.CreateFromYawPitchRoll(0f, -MathF.PI / 2f, 0f));
                World.Get<CameraView>(_camera).Far = _size * 2f;
            }

            Servers.Render.ShadowsEnabled = !Host.NoShadows;
            _materials = _materials[..3]; // blended ones are the CPU's
        }

        World.Spawn(new LocalTransform(new Vector3(0f, 10f, 0f), Quaternion.CreateFromYawPitchRoll(0.5f, -1f, 0f)), new DirectionalLightSource { ShadowCoarseCascades = 2 });
        World.Spawn(new LocalTransform(new Vector3(0f, 8f, 0f), Quaternion.CreateFromYawPitchRoll(0f, -1.2f, 0f)), new SpotLightSource { Range = 25f, Shadow = new LightShadow { Casts = true } });
        World.Spawn(new LocalTransform(new Vector3(6f, 5f, -6f)), new OmniLightSource { Range = 12f, Shadow = new LightShadow { Casts = true } });
        for (var i = 0; i < count; i++)
            Spawn();
    }

    protected override void UpdateScene(in GameTime gameTime)
    {
        var frame = (uint)gameTime.FrameCount;
        if (_steady)
        {
            if (frame > 10 && Servers.Render!.Meshes!.Scene is { UploadedRows: not Moving and var uploaded })
                Fail($"frame {frame}: {uploaded} rows were uploaded instead of the {Moving} that moved");
            for (var i = 0; i < Moving; i++) // the same ones, which stay in their chunks: what is in view does not grow
                World.Get<LocalTransform>(_entities[i * 20]).Translation.Y = _random.NextSingle() * 4f;
            return;
        }

        if (_readAt != 0 && frame >= _readAt)
            Compare(frame);
        if (frame % Round == 1 && frame > 1)
            Change();
        if (frame == Round * 4 + 1)
        {
            for (var i = _entities.Count; i > 0; i--) // more than the GPU's tables have room for: what is in them moves to larger ones
                Spawn();
        }
        else if (frame > Round * 6 && frame % Round == 1)
        {
            for (var i = _entities.Count / 20; i > 0; i--) // and so few that those are made before they are needed
                Spawn();
        }

        if (frame == Host.MaxFrames - 1 && Servers.Render!.Meshes!.Scene is { GrownAhead: 0 })
            Fail("the tables never grew ahead of time");
        if (frame > Round && !IsShadowRound(frame) && frame % Round == 4)
            Reference();
        if (frame > Round && IsShadowRound(frame) && frame % Round == 5)
            ListShadows(Servers.Render!.MainDraws, frame);
        if (frame == Host.MaxFrames - 1 && (_compared < 5 || _drawn < 1000 || _passes < 40 || _casters < 1000))
            Fail($"the scene tests nothing: {_compared} comparisons of {_drawn} instances and {_casters} casters in {_passes} shadow passes");
    }

    private static bool IsShadowRound(uint frame) => frame / Round % 2 == 0;

    private void Spawn()
    {
        var entity = World.Spawn(Place(), new MeshInstance(_meshes[_random.Next(_meshes.Length)], _materials[Math.Max(_random.Next(-6, _materials.Length), 0)])
        {
            ShadowCasterLod = (ShadowCasterLod)Math.Max(_random.Next(-3, 3), 0),
            CastsShadows = _random.Next(5) != 0,
        });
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
                    instances.Add((list.KeyAt(i), view.ObjectIdAt(k)));
        }
    }

    private protected override void OnHostShadowPass(in GameTime gameTime)
    {
        var frame = (uint)gameTime.FrameCount;
        var shadows = IsShadowRound(frame);
        if (_steady || frame < Round || frame % Round != (shadows ? 5 : 4))
            return;
        var view = Servers.Render!.MainDraws;
        _readAt = frame + IVulkanContext.MaxFramesInFlight + 1;
        if (shadows)
        {
            if (_commands.Count > 0)
            {
                CopyBack(ref _args, view.GpuCasters!.Args!); // the last frame's: they are written again after this hook
                CopyBack(ref _instances, view.GpuCasters.Instances!);
            }

            return;
        }

        _commands.Clear();
        _fromCpu.Clear();
        _what = "instances";
        _onCpu = 0;
        _tolerance = Tolerance;
        List(view, _fromCpu, _commands);
        if (view.Gpu is not { BucketCount: > 0 } cull)
        {
            Fail($"frame {frame}: the GPU culled nothing");
            return;
        }

        CopyBack(ref _args, cull.Args!);
        CopyBack(ref _instances, cull.Instances!);
    }

    // What the last frame drew into its shadow maps. Nothing has changed since.
    private void ListShadows(MeshViewDraws view, uint frame)
    {
        _commands.Clear();
        _fromCpu.Clear();
        _what = "casters";
        _onCpu = 0;
        if (view.GpuCasters is not { BucketCount: > 0 })
        {
            Fail($"frame {frame}: the GPU culled no casters");
            return;
        }

        _expected.Clear();
        var meshes = Servers.Render!.Meshes!;
        var reference = meshes.Culling;
        var passes = Servers.Render.ExistingShadows!.Passes;
        _passes += passes.Length;
        _tolerance = Tolerance * passes.Length;
        foreach (ref readonly var pass in passes)
        {
            var (first, count) = view.PassRuns[pass.Index];
            foreach (ref var run in view.ShadowRuns.AsSpan(first, count))
            {
                if (run.OnGpu)
                    _commands.Add((Key(pass.Index, run.Cull, run.Mirrored, run.Cutout, run.Mesh, run.Surface, run.Lod), run.IndirectBase + run.Surface));
                else if (!run.Fades) // one that fades right now is in the view's own list, which the reference leaves out
                    _onCpu += (int)run.InstanceCount;
            }

            reference.CullCasters(view.World!, view.Lens, pass);
            for (var i = 0; i < reference.Batches.Length; i++)
                reference.Order(i, (ulong)i);
            reference.AssignOrdered(out var expected);
            var instances = new MeshInstanceData[expected];
            unsafe
            {
                fixed (MeshInstanceData* target = instances)
                    reference.PlaceCasters(target);
            }

            foreach (ref readonly var batch in reference.Batches)
            {
                var set = meshes.SetAt(batch.Set);
                var draw = set.Casters[batch.Draw];
                var cutout = draw.Material.State.Alpha == AlphaMode.Cutout ? draw.Material : null;
                foreach (ref readonly var instance in instances.AsSpan(batch.First, batch.Count))
                    _expected.Add((Key(pass.Index, draw.Material.State.EffectiveCull, set.Mirrored, cutout, set.Mesh, draw.Surface, batch.Lod), instance.ObjectId));
            }

            reference.Release();
        }
    }

    private static ulong Key(int pass, CullMode cull, bool mirrored, MaterialGpu? cutout, MeshGpu mesh, int surface, int lod) =>
        (ulong)pass << 59 ^ MeshRenderer.CasterKey(cull, mirrored, cutout?.Id ?? 0, mesh.Id, surface, lod);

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
        var different = Math.Abs(missing.Count - _onCpu) + extra.Count;
        _compared++;
        if (_what == "casters")
            _casters += _expected.Count;
        else
            _drawn += _expected.Count;
        if (different > _tolerance || _fromCpu.Count != _fromCpu.Distinct().Count())
            Fail($"frame {frame}: {_fromCpu.Count} {_what} with the GPU against {_expected.Count} from the CPU, {different} differ ({missing.Count} missing, {extra.Count} extra)");
        Console.WriteLine($"[GpuScene] {_expected.Count} {_what} in {_commands.Count} buckets and {_onCpu} from the CPU, {different} differ");
    }

    protected override void DisposeScene()
    {
        _args?.Dispose();
        _instances?.Dispose();
    }
}
