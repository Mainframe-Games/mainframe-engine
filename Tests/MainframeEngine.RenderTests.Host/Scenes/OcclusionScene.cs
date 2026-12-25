using System.Numerics;
using System.Runtime.InteropServices;
using MainframeEngine.Ecs;
using Silk.NET.Vulkan;

namespace MainframeEngine.RenderTests.Host.Scenes;

using Color = System.Drawing.Color;

/// <summary>
/// #444: boxes behind a wall, culled on the GPU against last frame's depth. The scene counts the instances drawn in every frame while the wall goes away and comes
/// back, a ball runs away from the camera and the camera jumps to the other side. With <paramref name="street"/> (<c>occlusion-street</c>) the camera walks round the
/// corners of a small city instead, for pictures that have to be the same with and without <c>RENDER_OCCLUSION_CULLING=1</c>; with <paramref name="fast"/>
/// (<c>occlusion-street-fast</c>) it runs four times as fast and looks about as with a mouse.
/// </summary>
public sealed class OcclusionScene(HostOptions host, bool street = false, bool fast = false) : RenderTestGame(host)
{
    private const int Behind = 400, InFront = 6;
    private const int WallGoes = 20, WallComes = 30, Runs = 40, Stops = 60, Jumps = 70, Last = 72;
    private const int Stands = 220; // OcclusionTests

    private readonly GpuBuffer?[] _args = new GpuBuffer?[Last + 1]; // by frame
    private readonly int[] _draws = new int[Last + 1];
    private Entity _camera, _wall, _runner, _walker;
    private readonly List<Entity> _walkers = []; // of the street
    private uint _runnerIndices, _walkerIndices;

    protected override void LoadScene()
    {
        Servers.Render!.GpuCulling = true;
        World.SetResource(new SceneEnvironment { AmbientEnergy = 0.5f });
        World.Spawn(new LocalTransform(new Vector3(0f, 10f, 0f), Quaternion.CreateFromYawPitchRoll(0.5f, -1f, 0f)), new DirectionalLightSource());
        _camera = World.Spawn(new LocalTransform(new Vector3(0f, 2f, 0f)), new CameraView { Fov = 60f, Far = 300f });
        if (street)
        {
            LoadStreet();
            return;
        }

        Servers.Render.OcclusionCulling = true;
        var box = ResourceHandle.Of<Mesh>(new BoxMesh());
        var wall = ResourceHandle.Of<Mesh>(new BoxMesh { Size = new Vector3(60f, 40f, 1f) });
        _wall = World.Spawn(new LocalTransform(new Vector3(0f, 0f, -20f)), new MeshInstance(wall));
        for (var i = 0; i < Behind; i++) // some of them touch it
            World.Spawn(new LocalTransform(new Vector3((i % 20 - 9.5f) * 0.9f, i / 20 * 0.5f - 3f, -21f - i % 7 * 2f)), new MeshInstance(box));
        for (var i = 0; i < InFront; i++) // the first ones lie flat on it
            World.Spawn(new LocalTransform(new Vector3(i * 2f - 5f, 1f, -19f + i / 3)), new MeshInstance(box));
        AddWalker();
        var sphere = new SphereMesh { RadialSegments = 32, Rings = 16 };
        _runnerIndices = (uint)sphere.GetSurface(0).Indices.Length;
        _runner = World.Spawn(new LocalTransform(new Vector3(0f, 2f, -16f)), new MeshInstance(ResourceHandle.Of<Mesh>(sphere), ResourceHandle.Of<Material>(new StandardMaterial3D { AlbedoColor = Color.IndianRed })));
    }

    private void AddWalker()
    {
        var sphere = new SphereMesh { RadialSegments = 16, Rings = 8 };
        _walkerIndices = (uint)sphere.GetSurface(0).Indices.Length;
        _walker = World.Spawn(new LocalTransform(new Vector3(0f, 8f, -40f)), new MeshInstance(ResourceHandle.Of<Mesh>(sphere)));
    }

    private void LoadStreet()
    {
        var random = new Random(444);
        var box = ResourceHandle.Of<Mesh>(new BoxMesh());
        World.Spawn(new LocalTransform(new Vector3(0f, -0.5f, 0f), Quaternion.Identity, new Vector3(300f, 1f, 300f)), new MeshInstance(box));
        ResourceHandle<Material>[] colors = [.. new[] { Color.IndianRed, Color.SeaGreen, Color.SteelBlue, Color.Goldenrod }
            .Select(c => ResourceHandle.Of<Material>(new StandardMaterial3D { AlbedoColor = c }))];
        for (var x = -5; x <= 5; x++)
            for (var z = -5; z <= 5; z++)
            {
                var height = 5f + random.NextSingle() * 10f;
                var block = new Vector3(x * 14f + 7f, 0f, z * 14f + 7f);
                World.Spawn(new LocalTransform(block + new Vector3(0f, height / 2f, 0f), Quaternion.Identity, new Vector3(9f, height, 9f)), new MeshInstance(box, colors[random.Next(4)]));
                for (var i = 0; i < 25; i++)
                {
                    var size = 0.2f + random.NextSingle();
                    var place = new Vector3(random.NextSingle() - 0.5f, 0f, random.NextSingle() - 0.5f) * 14f;
                    var piece = World.Spawn(new LocalTransform(block + place + new Vector3(0f, size / 2f, 0f), Quaternion.CreateFromYawPitchRoll(i, 0f, 0f), new Vector3(size)),
                        new MeshInstance(box, colors[random.Next(4)]));
                    if (i < 8)
                        _walkers.Add(piece);
                }
            }
    }

    protected override void UpdateScene(in GameTime gameTime)
    {
        var frame = (int)gameTime.FrameCount;
        if (street)
        {
            foreach (var walker in frame < Stands ? _walkers : [])
            {
                ref var place = ref World.Get<LocalTransform>(walker);
                place.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.05f) * place.Rotation;
                place.Translation += Vector3.Transform(Vector3.UnitZ, place.Rotation) * 0.1f;
            }

            // Along one street and round the corner into the next, looking about, and then it stands still.
            frame = Math.Min(frame, Stands);
            if (fast)
            {
                RunAbout(frame);
                return;
            }

            var at = frame * 0.1f;
            World.Get<LocalTransform>(_camera) = new LocalTransform(new Vector3(MathF.Max(at - 14f, 0f), 1.7f, 14f - MathF.Min(at, 14f)),
                Quaternion.CreateFromYawPitchRoll(-MathF.PI / 2f * Math.Clamp((at - 9f) / 8f, 0f, 1f) + 0.3f * MathF.Sin(frame * 0.05f), 0f, 0f));
            return;
        }

        World.Get<LocalTransform>(_walker) = new LocalTransform(new Vector3(MathF.Sin(frame * 0.2f) * 3f, 8f, -40f), Quaternion.CreateFromYawPitchRoll(frame * 0.1f, 0f, 0f));
        if (frame is WallGoes or WallComes)
            World.Get<MeshInstance>(_wall).Visible = frame == WallComes;
        if (frame is >= Runs and < Stops) // so fast that each frame it is wholly behind where its own front was, then back
            World.Get<LocalTransform>(_runner).Translation.Z = -2f * (1 << (frame - Runs) % 4);
        if (frame == Jumps)
            World.Get<LocalTransform>(_camera) = new LocalTransform(new Vector3(0f, 2f, -60f), Quaternion.CreateFromYawPitchRoll(MathF.PI, 0f, 0f));
        if (frame == Host.MaxFrames - 1)
            Check();
    }

    // Round a block of houses at 24 m/s (the street between two rows is 5 m wide), with a flick of up to 30 degrees a frame every second.
    private void RunAbout(int frame)
    {
        const float side = 14f;
        var at = frame * 0.4f;
        var (corner, along) = ((int)(at / side) % 4, at % side);
        var place = corner switch
        {
            0 => new Vector3(along, 1.7f, 0f),
            1 => new Vector3(side, 1.7f, along),
            2 => new Vector3(side - along, 1.7f, side),
            _ => new Vector3(0f, 1.7f, side - along),
        };
        var flick = Math.Clamp(frame % 60 - 40, 0, 12) * MathF.PI / 6f; // once round
        var yaw = -MathF.PI / 2f * (corner + 1 + Math.Clamp((along - side + 4f) / 4f, 0f, 1f)) + flick;
        World.Get<LocalTransform>(_camera) = new LocalTransform(place, Quaternion.CreateFromYawPitchRoll(yaw, 0f, 0f));
    }

    private protected override void OnHostShadowPass(in GameTime gameTime)
    {
        var frame = (int)gameTime.FrameCount;
        if (street || frame > Last || Servers.Render!.MainDraws.Gpu is not { DrawCount: > 0 } cull)
            return;
        var size = (ulong)cull.DrawCount * GpuCull.ArgsStride;
        var target = _args[frame] = GpuBuffer.Create(Vulkan, size, BufferUsageFlags.TransferDstBit, GpuMemoryUsage.Readback);
        _draws[frame] = cull.DrawCount;
        var region = new BufferCopy { Size = size };
        var cb = Vulkan.CurrentCommandBuffer;
        Vulkan.Vk.CmdCopyBuffer(cb, cull.Args!.Handle, target.Handle, 1, in region);
        ComputeBarriers.Memory(Vulkan, cb, PipelineStageFlags.TransferBit, AccessFlags.TransferWriteBit, PipelineStageFlags.HostBit, AccessFlags.HostReadBit);
    }

    private void Check()
    {
        const int others = InFront + 1; // and the runner
        for (var frame = 0; frame <= Last; frame++)
            Console.WriteLine($"[Occlusion] frame {frame}: {Drawn(frame)} drawn");
        Expect(WallGoes - 1, others + 1, "behind the wall nothing is drawn");
        Expect(WallGoes + 1, others + Behind - 10, "a frame after the wall went, what no box hides is drawn", atLeast: true);
        Expect(WallComes + 1, others + 1, "a frame after it came back, nothing behind it is");
        Expect(WallGoes - 1, 0, "what walks behind the wall is not drawn", indices: _walkerIndices);
        Expect(WallGoes + 1, 1, "nor missing when the wall is gone", indices: _walkerIndices);
        for (var frame = Runs; frame < Stops; frame++)
            Expect(frame, 1, "what runs away is not hidden by where it was", indices: _runnerIndices);
        Expect(Jumps, others + Behind + 2, "the first frame from another place hides nothing");
    }

    private void Expect(int frame, int count, string what, bool atLeast = false, uint indices = 0)
    {
        var drawn = Drawn(frame, indices);
        if (atLeast ? drawn < count : drawn != count)
            Fail($"frame {frame}: {drawn} instances drawn instead of {count}: {what}");
    }

    // All of them, or those of the mesh with this many indices.
    private int Drawn(int frame, uint indices = 0)
    {
        if (_args[frame] is not { } buffer)
            return -1;
        var args = MemoryMarshal.Cast<byte, uint>(buffer.MappedSpan);
        var sum = 0u;
        for (var i = 0; i < _draws[frame]; i++)
            if (indices == 0 || args[i * 5] == indices)
                sum += args[i * 5 + 1];
        return (int)sum;
    }

    protected override void DisposeScene()
    {
        foreach (var buffer in _args)
            buffer?.Dispose();
    }
}
