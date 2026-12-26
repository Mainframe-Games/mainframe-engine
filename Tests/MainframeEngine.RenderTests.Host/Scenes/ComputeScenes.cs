using System.Numerics;
using System.Runtime.InteropServices;

namespace MainframeEngine.RenderTests.Host.Scenes;

using MainframeEngine.Upgrade;

/// <summary>Shared setup of the compute scenes (docs/shaders/compute.md): a lit box to render, and the test kernels.</summary>
public abstract class ComputeSceneBase(HostOptions host) : RenderTestGame(host)
{
    public const int Count = 1024;
    protected const string FillKernel = "Assets/Shaders/Compute/fill.comp.slang";
    protected const string DoubleKernel = "Assets/Shaders/Compute/double.comp.slang";

    [StructLayout(LayoutKind.Sequential)]
    protected record struct Push(uint Count, uint Value);

    /// <summary>The frame being updated (the engine's frame count: readbacks are compared against it).</summary>
    protected ulong Frame { get; private set; }

    protected RenderServer Render => Servers.Render!;

    protected static uint Groups => (Count + 63) / 64;

    protected override void LoadScene()
    {
        var scene = new Node3D { Name = GetType().Name };
        var camera = new Camera3D { Name = "Camera", Position = new Vector3(0, 1.2f, 3f) };
        camera.LookAt(Vector3.Zero);
        scene.AddChild(camera);
        var sun = new DirectionalLight3D { Name = "Sun", Position = new Vector3(0, 5, 0) };
        sun.LookAt(new Vector3(0.4f, 0, -0.3f));
        scene.AddChild(sun);
        scene.AddChild(new MeshInstance3D { Name = "Box", Mesh = new BoxMesh() });
        Show(scene);
        Build();
    }

    protected abstract void Build();

    protected abstract void Update();

    protected override void UpdateScene(in GameTime gameTime)
    {
        Frame = gameTime.FrameCount;
        Update();
    }

    protected static ComputePass Fill(GpuStorageBuffer<uint> output, uint seed)
    {
        var pass = new ComputePass("Fill") { Kernel = new ComputeShader(FillKernel), Bindings = { ["output"] = output.ReadWrite() } };
        pass.Dispatch(Groups);
        pass.SetPushData(new Push(Count, seed));
        return pass;
    }

    protected static ComputePass Twice(string name, ComputeShader kernel, GpuStorageBuffer<uint> input, GpuStorageBuffer<uint> output, uint add)
    {
        var pass = new ComputePass(name) { Kernel = kernel, Bindings = { ["input"] = input.Read(), ["output"] = output.ReadWrite() } };
        pass.Dispatch(Groups);
        pass.SetPushData(new Push(Count, add));
        return pass;
    }
}

/// <summary>
/// <c>compute-readback</c> and <c>compute-chain</c>: every frame <c>Fill</c> writes <c>seed + 3 i</c> into 1024 values with
/// the frame number as its push-data seed, and from frame 3 on each frame reads them back. The callback checks the values
/// are that frame's, and arrive <see cref="IVulkanContext.MaxFramesInFlight"/> frames later. <c>compute-chain</c> adds
/// <c>Double</c> (before the shadows) and <c>Double again</c> (after the prepass), each reading what the pass before it wrote,
/// and reads the last one back too: <c>4 (seed + 3 i) + 1</c>. <c>--alloc</c> measures the steady state.
/// </summary>
public sealed class ComputeReadbackScene(HostOptions host, bool chain) : ComputeSceneBase(host)
{
    private const ulong FirstRequest = 3, CheckFrame = 20;

    private readonly GpuStorageBuffer<uint> _a = new(Count), _b = new(Count), _c = new(Count);
    private readonly ulong[] _requested = new ulong[64];
    private ComputeShader _double = null!;
    private ComputePass _fill = null!;
    private ReadbackCallback<uint> _onA = null!, _onC = null!;
    private int _deliveredA, _deliveredC, _requestedA, _requestedC;
    private bool _checked;

    protected override void Build()
    {
        _fill = Fill(_a, 0);
        Render.AddComputePass(_fill, ComputeStage.BeforeShadows);
        if (chain)
        {
            _double = new ComputeShader(DoubleKernel);
            Render.AddComputePass(Twice("Double", _double, _a, _b, 0), ComputeStage.BeforeShadows);
            Render.AddComputePass(Twice("Double again", _double, _b, _c, 1), ComputeStage.AfterPrepass);
        }

        _onA = data => Check(data, ref _deliveredA, "Fill", i => (uint)i * 3);
        _onC = data => Check(data, ref _deliveredC, "Double again", i => 4 * ((uint)i * 3) + 1, scale: 4);
    }

    protected override void Update()
    {
        _fill.SetPushData(new Push(Count, (uint)Frame));
        if (Frame >= FirstRequest)
        {
            _requested[Frame % (ulong)_requested.Length] = Frame;
            _a.ReadbackAsync(0, Count, _onA);
            _requestedA++;
            if (chain)
            {
                _c.ReadbackAsync(0, Count, _onC);
                _requestedC++;
            }
        }

        if (Frame == CheckFrame)
            CheckCounts();
    }

    // The seed of the frame the values were written in: the oldest request not yet delivered.
    private void Check(ReadOnlySpan<uint> data, ref int delivered, string what, Func<int, uint> expectedWithoutSeed, uint scale = 1)
    {
        var requestFrame = FirstRequest + (ulong)delivered;
        delivered++;
        var lag = Frame - requestFrame;
        if (lag != IVulkanContext.MaxFramesInFlight)
            Fail($"{what}: the readback of frame {requestFrame} arrived in frame {Frame}, {lag} frames later (expected {IVulkanContext.MaxFramesInFlight})");
        if (data.Length != Count)
            Fail($"{what}: {data.Length} values, expected {Count}");
        var seed = (uint)requestFrame * scale;
        for (var i = 0; i < data.Length; i++)
            if (data[i] != seed + expectedWithoutSeed(i))
            {
                Fail($"{what}: value {i} of frame {requestFrame} is {data[i]}, expected {seed + expectedWithoutSeed(i)}");
                return;
            }
    }

    private void CheckCounts()
    {
        _checked = true;
        // Checked in the frame's update, before its render delivers: requests up to CheckFrame - MaxFramesInFlight - 1.
        var expected = (int)(CheckFrame - FirstRequest - IVulkanContext.MaxFramesInFlight);
        if (_deliveredA != expected)
            Fail($"Fill: {_deliveredA} readbacks delivered by frame {CheckFrame}, expected {expected} ({_requestedA} requested)");
        if (chain && _deliveredC != expected)
            Fail($"Double again: {_deliveredC} readbacks delivered by frame {CheckFrame}, expected {expected} ({_requestedC} requested)");
        var dispatches = chain ? 3 : 1;
        if (Render.ComputeDispatches != dispatches)
            Fail($"{Render.ComputeDispatches} compute dispatches last frame, expected {dispatches}");
    }

    protected override void DisposeScene()
    {
        if (!_checked)
            Fail($"the compute self-check did not run (frame {CheckFrame})");
        _a.Dispose();
        _b.Dispose();
        _c.Dispose();
        _fill.Kernel?.Dispose();
        _double?.Dispose();
    }
}

/// <summary>
/// <c>compute-dispose</c>: <c>Fill</c> runs; in frame 6 a readback is requested and the pass is removed and its buffer and
/// kernel disposed while frames are in flight. The deletion queue must hold them (no validation error), the readback must
/// never call back, and in frame 8 a new pass on a new buffer runs and reads back correctly. In frame 13 that buffer is
/// disposed while its pass is still added: the pass is skipped (no dispatch, no validation error) from then on.
/// </summary>
public sealed class ComputeDisposeScene(HostOptions host) : ComputeSceneBase(host)
{
    private const ulong DisposeFrame = 6, NewPassFrame = 8, DisposeBoundFrame = 13, CheckFrame = 16;

    private GpuStorageBuffer<uint> _first = new(Count);
    private ComputePass _firstPass = null!;
    private GpuStorageBuffer<uint>? _second;
    private ComputePass? _secondPass;
    private bool _disposedCalledBack, _secondDelivered, _checked;

    protected override void Build()
    {
        _firstPass = Fill(_first, 5);
        Render.AddComputePass(_firstPass, ComputeStage.BeforeShadows);
    }

    protected override void Update()
    {
        if (Frame == DisposeFrame)
        {
            _first.ReadbackAsync(0, Count, _ => _disposedCalledBack = true);
            var pending = Vulkan.Deletions.PendingCount;
            if (!Render.RemoveComputePass(_firstPass))
                Fail("RemoveComputePass returned false for an added pass");
            _first.Dispose();
            _firstPass.Kernel!.Dispose();
            if (Vulkan.Deletions.PendingCount <= pending)
                Fail($"disposing the pass, buffer and kernel queued no deletions ({pending} → {Vulkan.Deletions.PendingCount})");
            if (Render.RemoveComputePass(_firstPass))
                Fail("RemoveComputePass returned true for a removed pass");
        }

        if (Frame == NewPassFrame)
        {
            _second = new GpuStorageBuffer<uint>(Count);
            _secondPass = Fill(_second, 11);
            Render.AddComputePass(_secondPass, ComputeStage.BeforeShadows);
        }

        if (Frame == NewPassFrame + 1)
            _second!.ReadbackAsync(0, Count, data =>
            {
                _secondDelivered = true;
                for (var i = 0; i < data.Length; i++)
                    if (data[i] != 11 + (uint)i * 3)
                    {
                        Fail($"the new pass's value {i} is {data[i]}, expected {11 + i * 3}");
                        return;
                    }
            });

        if (Frame == DisposeBoundFrame)
        {
            if (Render.ComputeDispatches != 1)
                Fail($"{Render.ComputeDispatches} compute dispatches before the bound buffer's disposal, expected 1");
            _second!.Dispose();
        }

        if (Frame == CheckFrame)
        {
            _checked = true;
            if (_disposedCalledBack)
                Fail("a readback of a disposed buffer called back");
            if (!_secondDelivered)
                Fail("the new pass's readback did not arrive");
            if (Render.ComputeDispatches != 0)
                Fail($"{Render.ComputeDispatches} compute dispatches last frame, expected 0 (the removed pass, and the one whose buffer was disposed, still run?)");
        }
    }

    protected override void DisposeScene()
    {
        if (!_checked)
            Fail($"the compute dispose self-check did not run (frame {CheckFrame})");
        _second?.Dispose();
        _secondPass?.Kernel?.Dispose();
        _first.Dispose();
    }
}

/// <summary>
/// <c>compute-resize</c> (docs/shaders/compute.md#resize-and-copy): <c>Fill</c> writes <c>5 + 3 i</c> into 1024 values of
/// <c>state</c> and <c>Double</c> reads them into <c>out</c> (<c>2 state[i] + 1</c>). In frame 6 <c>Fill</c> stops and
/// both buffers grow to 2048 with no rebinding; the new tail of <c>state</c> is set to <c>1000 + i</c>. The readbacks of
/// <c>state</c> (frame 6) and <c>out</c> (frame 7) show the old contents survived and <c>Double</c> ran over the grown
/// buffers; in frame 8 <c>CopyTo</c> copies the tail into a buffer no pass binds, read back the same frame.
/// <c>--alloc</c> measures the frames after.
/// </summary>
public sealed class ComputeResizeScene(HostOptions host) : ComputeSceneBase(host)
{
    private const int Grown = Count * 2;
    private const ulong ResizeFrame = 6, CopyFrame = ResizeFrame + 2, CheckFrame = ResizeFrame + 8;

    private readonly GpuStorageBuffer<uint> _state = new(Count), _out = new(Count), _tail = new(Count);
    private readonly uint[] _tailValues = new uint[Count];
    private ComputePass _fill = null!, _double = null!;
    private ReadbackCallback<uint> _onState = null!, _onOut = null!, _onTail = null!;
    private bool _stateDelivered, _outDelivered, _tailDelivered, _checked;

    private static uint State(int i) => i < Count ? 5 + (uint)i * 3 : 1000 + (uint)(i - Count);

    protected override void Build()
    {
        for (var i = 0; i < Count; i++)
            _tailValues[i] = State(Count + i);
        _fill = Fill(_state, 5);
        _double = Twice("Double", new ComputeShader(DoubleKernel), _state, _out, 1);
        Render.AddComputePass(_fill, ComputeStage.BeforeShadows);
        Render.AddComputePass(_double, ComputeStage.BeforeShadows);
        _onState = data => Check(data, Grown, ref _stateDelivered, "state after the resize", State);
        _onOut = data => Check(data, Grown, ref _outDelivered, "Double over the grown buffers", i => 2 * State(i) + 1);
        _onTail = data => Check(data, Count, ref _tailDelivered, "CopyTo of the tail", i => State(Count + i));
    }

    protected override void Update()
    {
        if (Frame == ResizeFrame)
        {
            _fill.Enabled = false; // from here on only the GPU copy keeps the first 1024 values
            _state.Resize(Grown);
            _state.SetData(_tailValues, Count);
            _out.Resize(Grown);
            _double.Dispatch((Grown + 63) / 64);
            _double.SetPushData(new Push(Grown, 1));
            if (_state.Count != Grown || _state.Size != Grown * 4ul)
                Fail($"state is {_state.Count} elements, {_state.Size} bytes after Resize({Grown})");
            _state.ReadbackAsync(0, Grown, _onState);
        }

        if (Frame == ResizeFrame + 1)
        {
            if (Render.ComputeDispatches != 1)
                Fail($"{Render.ComputeDispatches} compute dispatches in the resize frame, expected 1 (Double, with no rebinding)");
            _out.ReadbackAsync(0, Grown, _onOut);
        }

        if (Frame == CopyFrame)
        {
            _state.CopyTo(_tail, Count, 0, Count);
            _tail.ReadbackAsync(0, Count, _onTail);
        }

        if (Frame == CheckFrame)
        {
            _checked = true;
            if (!_stateDelivered || !_outDelivered || !_tailDelivered)
                Fail($"readbacks delivered: state {_stateDelivered}, out {_outDelivered}, tail {_tailDelivered}; expected all three");
        }
    }

    private void Check(ReadOnlySpan<uint> data, int count, ref bool delivered, string what, Func<int, uint> expected)
    {
        delivered = true;
        if (data.Length != count)
            Fail($"{what}: {data.Length} values, expected {count}");
        for (var i = 0; i < data.Length; i++)
            if (data[i] != expected(i))
            {
                Fail($"{what}: value {i} is {data[i]}, expected {expected(i)}");
                return;
            }
    }

    protected override void DisposeScene()
    {
        if (!_checked)
            Fail($"the compute resize self-check did not run (frame {CheckFrame})");
        Render.RemoveComputePass(_fill);
        Render.RemoveComputePass(_double);
        _state.Dispose();
        _out.Dispose();
        _tail.Dispose();
        _fill.Kernel?.Dispose();
        _double.Kernel?.Dispose();
    }
}

/// <summary>
/// <c>compute-texture</c> (docs/shaders/compute.md#textures): every frame <c>Ripple</c> writes a ring wave of that frame's
/// phase into a <see cref="ComputeTexture"/> and <c>Crest</c> reads it back and marks the crests of its left half; a plane is
/// displaced and coloured by it. Both passes are off before <see cref="FirstWave"/>, when the plane shows the cleared, flat
/// texture. With <c>dispose</c> the passes, the texture and the kernels go in frame <see cref="DisposeFrame"/> while the
/// material still samples it.
/// </summary>
public sealed class ComputeTextureScene(HostOptions host, bool dispose) : RenderTestGame(host)
{
    public const uint FlatFrame = 5, FirstWave = 8, WaveFrame = 20, DisposeFrame = 12;
    private const int Size = 128;

    [StructLayout(LayoutKind.Sequential)]
    private record struct Push(uint Size, float Value);

    private readonly ComputeTexture _surface = new(Size, Size);
    private ComputePass _ripple = null!, _crest = null!;

    protected override void LoadScene()
    {
        var scene = new Node3D { Name = "ComputeTexture" };
        var camera = new Camera3D { Name = "Camera", Position = new Vector3(0, 2.6f, 3.4f) };
        camera.LookAt(new Vector3(0, 0, 0.2f));
        scene.AddChild(camera);
        var sun = new DirectionalLight3D { Name = "Sun", Position = new Vector3(0, 5, 0) };
        sun.LookAt(new Vector3(1.5f, 0, -2f));
        scene.AddChild(sun);
        var material = new ShaderMaterial { Shader = Shader.Load(ContentPaths.Resolve("Assets/Shaders/spatial_ripple.slang")) };
        material.SetShaderParameter("surface", _surface.Texture);
        scene.AddChild(new MeshInstance3D
        {
            Name = "Pool",
            Mesh = new PlaneMesh { Size = new Vector2(4, 4), SubdivideWidth = Size - 1, SubdivideDepth = Size - 1 },
            MaterialOverride = material,
        });
        Show(scene);
        _ripple = Pass("Ripple");
        _crest = Pass("Crest");
        _crest.SetPushData(new Push(Size, 0.04f));
    }

    private ComputePass Pass(string name)
    {
        var pass = new ComputePass(name)
        {
            Kernel = new ComputeShader($"Assets/Shaders/Compute/{name.ToLowerInvariant()}.comp.slang"),
            Bindings = { ["surface"] = _surface.ReadWrite() },
            Enabled = false,
        };
        pass.SetPushData(new Push(Size, 0f));
        pass.Dispatch(Size / 8, Size / 8);
        Servers.Render!.AddComputePass(pass, ComputeStage.BeforeShadows);
        return pass;
    }

    protected override void UpdateScene(in GameTime gameTime)
    {
        var frame = gameTime.FrameCount;
        _ripple.Enabled = _crest.Enabled = frame >= FirstWave;
        _ripple.SetPushData(new Push(Size, frame * 0.5f));
        if (!dispose || frame != DisposeFrame)
            return;
        Servers.Render!.RemoveComputePass(_ripple);
        Servers.Render!.RemoveComputePass(_crest);
        _surface.Dispose();
        _ripple.Kernel!.Dispose();
        _crest.Kernel!.Dispose();
    }

    protected override void DisposeScene()
    {
        _surface.Dispose();
        _ripple.Kernel?.Dispose();
        _crest.Kernel?.Dispose();
    }
}
