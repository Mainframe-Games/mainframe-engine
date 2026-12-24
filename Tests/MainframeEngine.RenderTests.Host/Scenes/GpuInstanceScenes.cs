using System.Numerics;
using System.Runtime.InteropServices;

namespace MainframeEngine.RenderTests.Host.Scenes;

using MainframeEngine.Upgrade;

using Color = System.Drawing.Color;

/// <summary>
/// <c>gpu-instances</c> (docs/shaders/compute.md#gpu-instance-sources): a <see cref="MultiMeshInstance3D"/> whose
/// <see cref="MultiMesh.GpuInstances"/> a compute pass writes. Ten box slots stand in a row; every frame a pass clears the
/// count and <c>instances.comp.slang</c> appends slots 1, 4 and 7 (3 of 10) to the list, moved along X by an offset, and
/// to the previous list by last frame's offset. The scene checks the count read back (3), the indirect draws of the last
/// frame, and picks: a drawn box is the node, an empty slot is the floor.
/// <c>--count</c>: 0 still (the golden); 1 moving with <see cref="GpuInstanceSource.PreviousInstances"/>; 2 moving
/// without; 3 still, with the source's bounds far outside every frustum (no indirect draw); 4 still, with every buffer
/// grown (<see cref="GpuStorageBuffer{T}.Resize"/>) in frame 5 and nothing rebound: the same golden, count and picks.
/// </summary>
public sealed class GpuInstanceScene(HostOptions host) : MeshSceneBase(host)
{
    public const int Slots = 10;
    public const float Spacing = 0.8f, BoxSize = 0.6f, Speed = 0.02f; // m per frame along X
    private const string InstancesKernel = "Assets/Shaders/Compute/instances.comp.slang";
    private const string FillKernel = "Assets/Shaders/Compute/fill.comp.slang";
    private const ulong ResizeFrame = 5, ReadbackFrame = 8, PickFrame = 10, CheckFrame = 16;

    [StructLayout(LayoutKind.Sequential)]
    private record struct Push(uint Count, float Offset, float PreviousOffset, uint Pad);

    [StructLayout(LayoutKind.Sequential)]
    private record struct FillPush(uint Count, uint Value);

    private readonly GpuStorageBuffer<MeshInstanceData> _all = new(Slots);
    private readonly GpuStorageBuffer<MeshInstanceData> _visible = new(Slots, GpuBufferUsage.Vertex);
    private readonly GpuStorageBuffer<MeshInstanceData> _previous = new(Slots, GpuBufferUsage.Vertex);
    private readonly GpuStorageBuffer<uint> _counts = new(1);
    private ComputeShader _fill = null!, _kernel = null!;
    private ComputePass _clear = null!, _append = null!;
    private MultiMeshInstance3D _node = null!;
    private Task<PickResult>? _drawnPick, _emptyPick;
    private int _count = -1;
    private bool _checked;

    private int Mode => Host.Count;
    private bool Moving => Mode is 1 or 2;

    protected override void Build(Node3D scene)
    {
        var material = new StandardMaterial3D { ShadingMode = ShadingMode.BlinnPhong, AlbedoColor = Color.FromArgb(255, 220, 120, 60) };
        var source = new GpuInstanceSource(_visible, _counts)
        {
            Bounds = Mode == 3
                ? new Aabb(new Vector3(1000f, 0f, 1000f), new Vector3(1010f, 1f, 1010f))
                : new Aabb(new Vector3(-5.5f, 0f, -0.5f), new Vector3(7f, BoxSize, 0.5f)),
            PreviousInstances = Mode == 1 ? _previous : null,
        };
        _node = new MultiMeshInstance3D
        {
            Name = "GpuBoxes",
            Multimesh = new MultiMesh { Mesh = new BoxMesh { Size = new Vector3(BoxSize) }, GpuInstances = source },
            MaterialOverride = material,
        };
        scene.AddChild(_node);
        _fill = new ComputeShader(FillKernel);
        _kernel = new ComputeShader(InstancesKernel);
        _clear = new ComputePass("Clear count") { Kernel = _fill, Bindings = { ["output"] = _counts.ReadWrite() } };
        _clear.Dispatch(1);
        _clear.SetPushData(new FillPush(1, 0));
        _append = new ComputePass("Append instances")
        {
            Kernel = _kernel,
            Bindings =
            {
                ["all"] = _all.Read(), ["visible"] = _visible.ReadWrite(), ["previous"] = _previous.ReadWrite(),
                ["counts"] = _counts.ReadWrite(),
            },
        };
        _append.Dispatch(1);
        _append.SetPushData(new Push(Slots, 0f, 0f, 0));
        var render = Servers.Render!;
        render.AddComputePass(_clear, ComputeStage.BeforeShadows);
        render.AddComputePass(_append, ComputeStage.BeforeShadows);
    }

    protected override void LoadScene()
    {
        base.LoadScene();

        // Every slot, world space, with the entity's object id: the kernel copies the kept ones.
        Span<MeshInstanceData> all = stackalloc MeshInstanceData[Slots];
        for (var i = 0; i < Slots; i++)
            all[i] = new MeshInstanceData(Matrix4x4.CreateTranslation(SlotPosition(i)), EntityMeshes.ObjectIdBit | (uint)Shown[_node].Index);
        _all.SetData(all);
    }

    public static Vector3 SlotPosition(int i) => new((i - (Slots - 1) / 2f) * Spacing, BoxSize / 2f, 0f);

    protected override void OnFrame(in GameTime gameTime)
    {
        var frame = gameTime.FrameCount;
        var offset = Moving ? Speed * frame : 0f;
        var previous = Moving ? Speed * Math.Max(frame, 1ul) - Speed : 0f;
        _append.SetPushData(new Push(Slots, offset, previous, 0));

        var render = Servers.Render!;
        if (frame == ResizeFrame && Mode == 4)
        {
            // Only the GPU copy keeps the slots: they were uploaded once, at load.
            _all.Resize(Slots * 2);
            _visible.Resize(Slots * 2);
            _previous.Resize(Slots * 2);
            _counts.Resize(4);
        }

        if (frame == ReadbackFrame)
            _counts.ReadbackAsync(0, 1, data => _count = (int)data[0]);
        if (frame == PickFrame && Mode is 0 or 4)
        {
            _drawnPick = Pick(SlotPosition(4));
            _emptyPick = Pick(SlotPosition(5));
        }

        if (frame == CheckFrame)
            Check(render.MeshStats);
    }

    private Task<PickResult>? Pick(Vector3 world) =>
        Project(world) is { } pixel ? Servers.Render!.PickAsync((int)pixel.X, (int)pixel.Y) : null;

    // Last frame's draws: the colour pass, the forced prepass (when on) and at least one shadow pass each draw the source
    // with one indirect draw (the box has one surface); bounds outside every frustum draw nothing.
    private void Check(in MeshDrawStats stats)
    {
        _checked = true;
        if (_count != 3)
            Fail($"the count read back is {_count}, expected 3 of {Slots}");
        var minimum = 1 + (Host.Prepass || Host.VelocityView ? 1 : 0) + 1;
        if (Mode == 3 && stats.IndirectDrawCalls != 0)
            Fail($"{stats.IndirectDrawCalls} indirect draws with the bounds outside every frustum, expected 0");
        if (Mode != 3 && stats.IndirectDrawCalls < minimum)
            Fail($"{stats.IndirectDrawCalls} indirect draws, expected at least {minimum} (colour, prepass, shadow)");
        if (stats.MultiMeshInstances != 0)
            Fail($"{stats.MultiMeshInstances} CPU multimesh instances counted for a GPU source, expected 0");
        if (Mode is not (0 or 4))
            return;
        Expect("a drawn box", _drawnPick, _node);
        Expect("an empty slot", _emptyPick, Scene.GetNode<Node>("Floor"));
    }

    private void Expect(string what, Task<PickResult>? pick, Node expected)
    {
        if (pick is not { IsCompletedSuccessfully: true })
        {
            Fail($"the pick of {what} did not complete ({pick?.Status.ToString() ?? "off screen"})");
            return;
        }

        if (pick.Result.Entity != Shown[expected])
            Fail($"the pick of {what}: expected {expected.Name}, got {pick.Result.Entity} (id {pick.Result.ObjectId})");
    }

    protected override void DisposeScene()
    {
        if (!_checked)
            Fail($"the GPU instance self-check did not run (frame {CheckFrame})");
        Servers.Render?.RemoveComputePass(_clear);
        Servers.Render?.RemoveComputePass(_append);
        _all.Dispose();
        _visible.Dispose();
        _previous.Dispose();
        _counts.Dispose();
        _fill.Dispose();
        _kernel.Dispose();
    }
}

/// <summary>
/// <c>multimesh-motion</c> (#300): a CPU <see cref="MultiMesh"/> of ten boxes in a row, all moved along X every frame
/// with <see cref="MultiMesh.SetTransforms"/>, as a crowd or traffic is. <c>--count</c>: 1 with
/// <see cref="MultiMesh.KeepPreviousTransforms"/> (the boxes write their own motion); 2 without (drawn as still: no
/// velocity); 3 with the flag, moved on even frames only (an odd frame sets nothing and writes no velocity).
/// </summary>
public sealed class MultiMeshMotionScene(HostOptions host) : MeshSceneBase(host)
{
    private readonly Transform3D[] _transforms = new Transform3D[GpuInstanceScene.Slots];
    private MultiMesh _multimesh = null!;

    private int Mode => Host.Count;

    protected override void Build(Node3D scene)
    {
        _multimesh = new MultiMesh
        {
            Mesh = new BoxMesh { Size = new Vector3(GpuInstanceScene.BoxSize) },
            InstanceCount = GpuInstanceScene.Slots,
            KeepPreviousTransforms = Mode is 1 or 3,
        };
        Move(0);
        scene.AddChild(new MultiMeshInstance3D
        {
            Name = "MovingBoxes",
            Multimesh = _multimesh,
            MaterialOverride = new StandardMaterial3D { ShadingMode = ShadingMode.BlinnPhong, AlbedoColor = Color.FromArgb(255, 220, 120, 60) },
        });
    }

    protected override void OnFrame(in GameTime gameTime)
    {
        var frame = gameTime.FrameCount;
        if (Mode == 3 && frame % 2 == 1)
            return; // mode 3 moves on even frames only: odd frames set nothing
        Move(frame);
    }

    private void Move(ulong frame)
    {
        var offset = new Vector3(GpuInstanceScene.Speed * frame, 0f, 0f);
        for (var i = 0; i < _transforms.Length; i++)
            _transforms[i] = new Transform3D(Basis.Identity, GpuInstanceScene.SlotPosition(i) + offset);
        _multimesh.SetTransforms(_transforms);
    }
}
