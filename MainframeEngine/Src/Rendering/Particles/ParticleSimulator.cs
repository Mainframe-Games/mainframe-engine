using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Silk.NET.Vulkan;
using VkBuffer = Silk.NET.Vulkan.Buffer;

namespace MainframeEngine;

/// <summary>One GPU particle slot (<c>include/particles.slang</c>'s <c>GpuParticle</c>, 80 bytes).</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct GpuParticle
{
    public Vector4 PositionAge;
    public Vector4 VelocityLife;   // w < 0: dead; 0: lives until its slot restarts
    public Vector4 PreviousAngle;  // xyz the previous position, w = angle
    public Vector4 Motion;         // previous angle, scale, linear accel, damping
    public uint Spin, Turbulence;  // float bits
    public uint ColorRG, ColorBA;  // RGBA16F

    public const int Size = 80;
}

/// <summary>One GPU particle slot's schedule (8 bytes).</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct GpuSchedule
{
    public float Next;
    public uint Cycle;
}

/// <summary>
/// The process material's constants (<c>GpuParticleParams</c> before its tables, 256 bytes), prepared with the CPU
/// target's own code (<see cref="ParticleSimulation3D"/>'s spread basis, clamps and ring perpendiculars).
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal struct GpuParticleConstants : IEquatable<GpuParticleConstants>
{
    public Vector4 RingAxis, RingU, RingW, BoxExtents, Binormal, Normal, Forward, VelocityAccel, Angles, ScaleDamping,
        Color, HueLife, Turbulence, TurbulenceSpeed, Influence;
    public uint Shape, Flags, Pad0, Pad1;

    public const int Size = 256;
    public const uint ScaleCurve = 1, ColorRamp = 2, InitialRamp = 4, TurbulenceOn = 8;

    public readonly bool Equals(GpuParticleConstants other) =>
        MemoryMarshal.AsBytes(new ReadOnlySpan<GpuParticleConstants>(in this))
            .SequenceEqual(MemoryMarshal.AsBytes(new ReadOnlySpan<GpuParticleConstants>(in other)));

    public override readonly bool Equals(object? obj) => obj is GpuParticleConstants other && Equals(other);

    public override readonly int GetHashCode() => HashCode.Combine(Shape, Flags, Color, Forward);

    /// <summary>The constants of <paramref name="m"/> (null: no material, nothing emits).</summary>
    public static GpuParticleConstants From(ParticleProcessMaterial? m, ParticleCurveTables tables)
    {
        if (m is null)
            return default;
        var c = new GpuParticleConstants();
        var axis = m.EmissionRingAxis.LengthSquared() > 1e-12f ? Vector3.Normalize(m.EmissionRingAxis) : Vector3.UnitZ;
        var (u, w) = ParticleSimulation3D.Perpendiculars(axis);
        var outer = m.EmissionRingRadius;
        c.RingAxis = new Vector4(axis, m.EmissionRingHeight);
        c.RingU = new Vector4(u, outer);
        c.RingW = new Vector4(w, Math.Clamp(m.EmissionRingInnerRadius, 0f, Math.Max(outer, 0f)));
        c.BoxExtents = new Vector4(m.EmissionBoxExtents, m.EmissionSphereRadius);
        var (forward, binormal, normal) = ParticleSimulation3D.SpreadBasis(m.Direction);
        c.Binormal = new Vector4(binormal, m.Spread);
        c.Normal = new Vector4(normal, 1f - Math.Clamp(m.Flatness, 0f, 1f));
        c.Forward = new Vector4(forward, 0f);
        c.VelocityAccel = new Vector4(m.InitialVelocityMin, m.InitialVelocityMax, m.LinearAccelMin, m.LinearAccelMax);
        c.Angles = new Vector4(m.AngleMin, m.AngleMax, m.AngularVelocityMin, m.AngularVelocityMax);
        c.ScaleDamping = new Vector4(m.ScaleMin, m.ScaleMax, m.DampingMin, m.DampingMax);
        c.Color = m.Color;
        c.HueLife = new Vector4(m.HueVariationMin, m.HueVariationMax, m.LifetimeRandomness > 0f ? Math.Clamp(m.LifetimeRandomness, 0f, 1f) : 0f, 0f);
        c.Turbulence = new Vector4(m.TurbulenceNoiseStrength, Math.Max(m.TurbulenceNoiseScale, 1e-3f), m.TurbulenceNoiseSpeedRandom, 0f);
        c.TurbulenceSpeed = new Vector4(m.TurbulenceNoiseSpeed, 0f);
        c.Influence = new Vector4(m.TurbulenceInfluenceMin, m.TurbulenceInfluenceMax, 0f, 0f);
        c.Shape = (uint)m.EmissionShape;
        if (tables.Scale is not null)
            c.Flags |= ScaleCurve;
        if (tables.ColorRamp is not null)
            c.Flags |= ColorRamp;
        if (tables.ColorInitialRamp is not null)
            c.Flags |= InitialRamp;
        if (m.TurbulenceEnabled)
            c.Flags |= TurbulenceOn;
        return c;
    }
}

/// <summary>The push block of both particle kernels (<c>GpuParticlePush</c>, 112 bytes, within the 128-byte minimum): one run of one emitter.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct GpuParticlePush
{
    public Vector4 Row0, Row1, Row2;
    public Vector4 GravityDt;
    public float BaseTime;
    public uint Steps;
    public uint Flags;
    public uint Counter;
    public uint Amount;
    public uint Active;
    public uint Seed;
    public float Lifetime;
    public float Randomness;
    public float OneMinusExplosiveness;
    public float Interpolation;
    public uint Pad;

    public const uint Emitting = 1, Clear = 2, Reconfigure = 4, OneShot = 8, Material = 16, CountLive = 32, Local = 64;
}

/// <summary>A run of equal steps the node asked for this frame.</summary>
internal readonly record struct ParticleRun(int Steps, float Dt, double Start);

/// <summary>
/// A <see cref="GpuParticles3D"/> simulated on the GPU (ADR 0303): its buffers (state, schedule, instances, draw
/// arguments, per-frame-slot constants), descriptor sets, the runs and flags its node queued for the next
/// <see cref="ParticleSimulator.Dispatch"/>, and what came back (the live count, <see cref="IVulkanContext.MaxFramesInFlight"/>
/// frames late). Created and resized by <see cref="ParticleSimulator.Ensure"/>.
/// </summary>
internal sealed class ParticleGpuEmitter
{
    private const int Slots = IVulkanContext.MaxFramesInFlight;
    public const int MaxRuns = 8;

    public int Amount;
    public GpuBuffer? State, Schedule, Instances, Args;
    public readonly GpuBuffer?[] Params = new GpuBuffer?[Slots];
    public readonly DescriptorSet[] SimulateSets = new DescriptorSet[Slots];
    public readonly DescriptorSet[] InstanceSets = new DescriptorSet[Slots];
    public readonly (ulong State, ulong Schedule, ulong Params, ulong Counters, ulong Instances)[] SetBuffers =
        new (ulong, ulong, ulong, ulong, ulong)[Slots];
    public DescriptorPool Pool;
    public int Counter = -1;

    // What the node set for the next dispatch.
    public readonly ParticleRun[] Runs = new ParticleRun[MaxRuns];
    public int RunCount;
    public uint PendingFlags;                // Clear and Reconfigure, consumed by the dispatch that applies them
    public GpuParticlePush Frame;            // the per-run fields the node fills (flags without Clear/Reconfigure/CountLive)
    public double Clock;                     // the emitter clock after the queued runs
    public int Epoch;                        // restarts so far: readbacks of older epochs are ignored
    public GpuParticleConstants Constants;
    public ParticleCurveTables? Tables;
    public World3D? World;
    public Aabb Bounds = Aabb.Empty;         // world space; empty: never culled
    public bool Queued;

    // Written by the dispatch.
    public ulong WrittenFrame = ulong.MaxValue; // the frame whose instances and arguments are current
    public readonly GpuParticleConstants[] WrittenConstants = new GpuParticleConstants[Slots];
    public readonly int[] WrittenTables = [-1, -1];
    public readonly bool[] ParamsValid = new bool[Slots];
    public readonly uint[] ArgsWritten = new uint[60];
    public int ArgsCount = -1;               // surfaces in ArgsWritten; -1: none yet
    public bool ArgsDirty;                   // ArgsWritten not yet in Args
    public readonly ulong[] RecordedFrame = new ulong[Slots];
    public readonly double[] RecordedClock = new double[Slots];
    public readonly int[] RecordedEpoch = new int[Slots];

    // Read back.
    public int LiveCount;
    public double LiveClock;
    public int LiveEpoch = -1;
    public bool HasReadback;

    // Test capture (render-test scenes): the state copied after a dispatch, decoded when its slot comes round.
    public Action<Particle3D[]>? CaptureCallback;
    public GpuBuffer? CaptureBuffer;
    public readonly Action<Particle3D[]>?[] CaptureCallbacks = new Action<Particle3D[]>?[Slots];

    /// <summary>Adds a run (dropped, with its steps, when <see cref="MaxRuns"/> are queued: the frames were not rendered).</summary>
    public void AddRun(int steps, float dt, double start)
    {
        if (steps <= 0 || dt <= 0f || RunCount == MaxRuns)
            return;
        Runs[RunCount++] = new ParticleRun(steps, dt, start);
    }
}

/// <summary>
/// The GPU particle simulation (ADR 0303, docs/design/particles-3d.md#gpu-simulation), built like
/// <see cref="MeshSkinner"/>: emitters queue their runs of fixed steps from <c>OnProcess</c>; after skinning and before
/// the <see cref="ComputeStage.BeforeShadows"/> passes, <see cref="Dispatch"/> records every queued emitter phase by
/// phase with one barrier per phase across all of them: zero the counters and write the draw arguments, simulate
/// (<c>Particles/ParticleSimulate.vk.comp</c>, runs split into chunks of at most <see cref="MaxStepsPerDispatch"/> steps,
/// a barrier between chunk rounds), append the visible emitters' instances (<c>Particles/ParticleInstances.vk.comp</c>),
/// copy each draw count into its emitter's arguments and every count into this frame slot's readback buffer.
/// </summary>
/// <remarks>Render thread only. Steady-state frames allocate nothing.</remarks>
internal sealed unsafe class ParticleSimulator : IDisposable
{
    private const int Slots = IVulkanContext.MaxFramesInFlight;
    private const uint GroupSize = 64;
    public const int MaxStepsPerDispatch = 256;
    public const int ArgsStride = 20; // VkDrawIndexedIndirectCommand
    private const int CountersPerEmitter = 4;
    private static readonly int ParamsSize = GpuParticleConstants.Size + ParticleCurveTables.Size * (4 + 16 + 16);

    private readonly IVulkanContext _ctx;
    private readonly ComputeShader _simulateShader, _instanceShader;
    private readonly ComputeKernel _simulate, _instances;
    private readonly GpuBuffer?[] _readback = new GpuBuffer?[Slots];
    private readonly List<ParticleGpuEmitter> _emitters = [];
    private readonly Stack<int> _freeCounters = new();
    private GpuBuffer? _counters;
    private int _nextCounter;
    private ParticleGpuEmitter?[] _queue = new ParticleGpuEmitter?[16];
    private int _queueCount;
    private World3D?[] _viewWorlds = new World3D?[4];
    private Frustum[] _viewFrustums = new Frustum[4];
    private int _viewCount;
    private bool _disposed;

    public ParticleSimulator(IVulkanContext ctx)
    {
        _ctx = ctx;
        // Built by build/Shaders.targets (no reflection file): the layouts as the kernels declare them.
        _simulateShader = new ComputeShader("Shaders/Particles/ParticleSimulate.vk.comp.spv", new ComputeShaderLayout(
            [new ComputeBufferSlot("particles", 0, ReadOnly: false), new ComputeBufferSlot("params", 1, ReadOnly: true),
             new ComputeBufferSlot("counters", 2, ReadOnly: false), new ComputeBufferSlot("schedule", 3, ReadOnly: false)],
            sizeof(GpuParticlePush), (int)GroupSize, 1, 1), "particle simulation");
        _instanceShader = new ComputeShader("Shaders/Particles/ParticleInstances.vk.comp.spv", new ComputeShaderLayout(
            [new ComputeBufferSlot("particles", 0, ReadOnly: true), new ComputeBufferSlot("params", 1, ReadOnly: true),
             new ComputeBufferSlot("counters", 2, ReadOnly: false), new ComputeBufferSlot("instances", 3, ReadOnly: false)],
            sizeof(GpuParticlePush), (int)GroupSize, 1, 1), "particle instances");
        _simulate = _simulateShader.Kernel(ctx);
        _instances = _instanceShader.Kernel(ctx);
    }

    /// <summary>Emitters simulated by the last <see cref="Dispatch"/> (tests, diagnostics).</summary>
    public int LastSimulated { get; private set; }

    /// <summary>Emitters whose instances the last <see cref="Dispatch"/> wrote.</summary>
    public int LastWritten { get; private set; }

    /// <summary>Simulate and instance dispatches the last <see cref="Dispatch"/> recorded.</summary>
    public int LastDispatches { get; private set; }

    /// <summary>
    /// The GPU state of an emitter of <paramref name="amount"/> slots drawing <paramref name="surfaces"/> surfaces: created,
    /// or replaced when the amount changed (the new slots start cleared). Allocates only then.
    /// </summary>
    public ParticleGpuEmitter Ensure(ParticleGpuEmitter? emitter, int amount, int surfaces)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        amount = Math.Max(amount, 1);
        surfaces = Math.Clamp(surfaces, 1, 12); // ArgsWritten holds 12
        if (emitter is null)
        {
            emitter = new ParticleGpuEmitter { Pool = _simulate.CreatePool(Slots * 2) };
            for (var s = 0; s < Slots; s++)
            {
                emitter.SimulateSets[s] = _simulate.AllocateSet(emitter.Pool);
                emitter.InstanceSets[s] = _instances.AllocateSet(emitter.Pool);
                emitter.Params[s] = GpuBuffer.Create(_ctx, (ulong)ParamsSize, BufferUsageFlags.StorageBufferBit, GpuMemoryUsage.Dynamic);
            }

            emitter.Counter = _freeCounters.Count > 0 ? _freeCounters.Pop() : _nextCounter++;
            _emitters.Add(emitter);
        }

        if (emitter.Amount != amount || emitter.State is null)
        {
            emitter.State?.Dispose();
            emitter.Schedule?.Dispose();
            emitter.Instances?.Dispose();
            emitter.Amount = amount;
            emitter.State = GpuBuffer.Create(_ctx, (ulong)amount * GpuParticle.Size, BufferUsageFlags.StorageBufferBit | BufferUsageFlags.TransferSrcBit,
                GpuMemoryUsage.DeviceLocal);
            emitter.Schedule = GpuBuffer.Create(_ctx, (ulong)amount * 8, BufferUsageFlags.StorageBufferBit, GpuMemoryUsage.DeviceLocal);
            emitter.Instances = GpuBuffer.Create(_ctx, (ulong)amount * ParticleInstance.Size,
                BufferUsageFlags.StorageBufferBit | BufferUsageFlags.VertexBufferBit, GpuMemoryUsage.DeviceLocal);
            emitter.PendingFlags |= GpuParticlePush.Clear | GpuParticlePush.Reconfigure; // new memory holds nothing
            emitter.WrittenFrame = ulong.MaxValue;
            emitter.CaptureBuffer?.Dispose();
            emitter.CaptureBuffer = null;
        }

        if (emitter.Args is null || emitter.Args.Size != (ulong)(surfaces * ArgsStride))
        {
            emitter.Args?.Dispose();
            emitter.Args = GpuBuffer.Create(_ctx, (ulong)(surfaces * ArgsStride),
                BufferUsageFlags.IndirectBufferBit | BufferUsageFlags.TransferDstBit, GpuMemoryUsage.DeviceLocal);
            emitter.ArgsCount = -1; // the next SetArgs writes them
        }

        return emitter;
    }

    /// <summary>Frees an emitter's GPU objects (deferred until frames in flight finish).</summary>
    public void Release(ParticleGpuEmitter emitter)
    {
        emitter.State?.Dispose();
        emitter.Schedule?.Dispose();
        emitter.Instances?.Dispose();
        emitter.Args?.Dispose();
        emitter.CaptureBuffer?.Dispose();
        emitter.State = emitter.Schedule = emitter.Instances = emitter.Args = emitter.CaptureBuffer = null;
        for (var s = 0; s < Slots; s++)
        {
            emitter.Params[s]?.Dispose();
            emitter.Params[s] = null;
        }

        _simulate.ReleasePool(emitter.Pool);
        emitter.Pool = default;
        if (emitter.Counter >= 0)
            _freeCounters.Push(emitter.Counter);
        emitter.Counter = -1;
        _emitters.Remove(emitter);
        for (var i = 0; i < _queueCount; i++)
            if (ReferenceEquals(_queue[i], emitter))
                _queue[i] = null;
    }

    /// <summary>Queues <paramref name="emitter"/> for this frame's dispatch (once per frame; its runs accumulate until then).</summary>
    public void Queue(ParticleGpuEmitter emitter)
    {
        if (emitter.Queued)
            return;
        emitter.Queued = true;
        if (_queueCount == _queue.Length)
            Array.Resize(ref _queue, _queue.Length * 2);
        _queue[_queueCount++] = emitter;
    }

    /// <summary>Starts the frame's list of the views that render (<see cref="RenderServer.PrepareFrame"/>).</summary>
    public void BeginViews() => _viewCount = 0;

    /// <summary>A view of <paramref name="world"/> renders this frame through <paramref name="camera"/>: its emitters there are culled against it.</summary>
    public void AddView(World3D world, ICamera camera)
    {
        if (_viewCount == _viewWorlds.Length)
        {
            Array.Resize(ref _viewWorlds, _viewCount * 2);
            Array.Resize(ref _viewFrustums, _viewCount * 2);
        }

        _viewWorlds[_viewCount] = world;
        _viewFrustums[_viewCount++] = new Frustum(camera.ViewMatrix * camera.ProjectionMatrix);
    }

    private bool IsVisible(ParticleGpuEmitter e)
    {
        for (var v = 0; v < _viewCount; v++)
            if (ReferenceEquals(_viewWorlds[v], e.World) && (e.Bounds.IsEmpty || _viewFrustums[v].Intersects(e.Bounds)))
                return true;
        return false;
    }

    /// <summary>
    /// Requests a copy of <paramref name="emitter"/>'s slots after the next dispatch, decoded into <see cref="Particle3D"/>s
    /// and handed to <paramref name="callback"/> <see cref="IVulkanContext.MaxFramesInFlight"/> frames later (render-test
    /// scenes; allocates).
    /// </summary>
    internal static void Capture(ParticleGpuEmitter emitter, Action<Particle3D[]> callback) => emitter.CaptureCallback = callback;

    /// <summary>Records the frame's particle simulation (no render pass active; after the upload queue's copies). Once per started frame.</summary>
    public void Dispatch(CommandBuffer cb)
    {
        LastSimulated = LastWritten = LastDispatches = 0;
        if (!_ctx.FrameStarted || _disposed)
            return;
        var slot = _ctx.FrameSlot;
        var frame = _ctx.FrameNumber;
        Deliver(slot);
        if (_queueCount == 0)
            return;

        var counters = EnsureCounters();
        var vk = _ctx.Vk;

        // Last frame's draws, copies and readbacks are done with what this frame writes; this frame's uploads are visible.
        ComputeBarriers.Memory(_ctx, cb, PipelineStageFlags.AllCommandsBit, AccessFlags.TransferWriteBit | AccessFlags.ShaderWriteBit,
            PipelineStageFlags.TransferBit | PipelineStageFlags.ComputeShaderBit,
            AccessFlags.TransferReadBit | AccessFlags.TransferWriteBit | AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit);
        vk.CmdFillBuffer(cb, counters.Handle, 0, counters.Size, 0);
        var maxChunks = 0;
        for (var i = 0; i < _queueCount; i++)
        {
            if (_queue[i] is not { State: not null } e)
                continue;
            WriteParams(e, slot);
            WriteSets(e, slot, counters, cb);
            maxChunks = Math.Max(maxChunks, Chunks(e));
        }

        ComputeBarriers.Memory(_ctx, cb, PipelineStageFlags.TransferBit, AccessFlags.TransferWriteBit, PipelineStageFlags.ComputeShaderBit,
            AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit);

        using (_ctx.GpuProfiler.Zone(cb, EngineMarkers.GpuParticlesSimulate))
        {
            _simulate.Bind(cb);
            for (var round = 0; round < maxChunks; round++)
            {
                if (round > 0)
                    ComputeBarriers.ComputeToCompute(_ctx, cb);
                for (var i = 0; i < _queueCount; i++)
                {
                    if (_queue[i] is not { State: not null } e || round >= Chunks(e))
                        continue;
                    var push = ChunkPush(e, round);
                    _simulate.BindSet(cb, e.SimulateSets[slot]);
                    _simulate.Push(cb, push);
                    vk.CmdDispatch(cb, ((uint)e.Amount + GroupSize - 1) / GroupSize, 1, 1);
                    LastDispatches++;
                }
            }
        }

        ComputeBarriers.ComputeToCompute(_ctx, cb);
        using (_ctx.GpuProfiler.Zone(cb, EngineMarkers.GpuParticlesInstances))
        {
            _instances.Bind(cb);
            for (var i = 0; i < _queueCount; i++)
            {
                if (_queue[i] is not { State: not null } e)
                    continue;
                LastSimulated++;
                if (!IsVisible(e))
                    continue;
                var push = e.Frame;
                push.Counter = (uint)(e.Counter * CountersPerEmitter);
                push.Amount = (uint)e.Amount;
                _instances.BindSet(cb, e.InstanceSets[slot]);
                _instances.Push(cb, push);
                vk.CmdDispatch(cb, ((uint)e.Amount + GroupSize - 1) / GroupSize, 1, 1);
                e.WrittenFrame = frame;
                LastWritten++;
                LastDispatches++;
            }
        }

        // The counts into the draw arguments and the readback; the slots into a capture.
        // (The argument updates are transfer writes too: the count copies land on them.)
        ComputeBarriers.Memory(_ctx, cb, PipelineStageFlags.ComputeShaderBit | PipelineStageFlags.TransferBit,
            AccessFlags.ShaderWriteBit | AccessFlags.TransferWriteBit, PipelineStageFlags.TransferBit,
            AccessFlags.TransferReadBit | AccessFlags.TransferWriteBit);
        var readback = EnsureReadback(slot, counters.Size);
        var all = new BufferCopy { SrcOffset = 0, DstOffset = 0, Size = counters.Size };
        vk.CmdCopyBuffer(cb, counters.Handle, readback.Handle, 1, &all);
        for (var i = 0; i < _queueCount; i++)
        {
            if (_queue[i] is not { State: not null } e)
                continue;
            if (e.WrittenFrame == frame)
            {
                var region = new BufferCopy { SrcOffset = (ulong)(e.Counter * CountersPerEmitter + 1) * 4, Size = 4 };
                for (var s = 0; s < e.ArgsCount; s++)
                {
                    region.DstOffset = (ulong)(s * ArgsStride + 4);
                    vk.CmdCopyBuffer(cb, counters.Handle, e.Args!.Handle, 1, &region);
                }
            }

            e.RecordedFrame[slot] = frame;
            e.RecordedClock[slot] = e.Clock;
            e.RecordedEpoch[slot] = e.Epoch;
            if (e.CaptureCallback is { } capture)
                RecordCapture(cb, e, slot, capture);
            e.RunCount = 0;
            e.PendingFlags = 0;
            e.Queued = false;
            _queue[i] = null;
        }

        _queueCount = 0;
        ComputeBarriers.Memory(_ctx, cb, PipelineStageFlags.TransferBit | PipelineStageFlags.ComputeShaderBit,
            AccessFlags.TransferWriteBit | AccessFlags.ShaderWriteBit,
            PipelineStageFlags.DrawIndirectBit | PipelineStageFlags.VertexInputBit | PipelineStageFlags.HostBit,
            AccessFlags.IndirectCommandReadBit | AccessFlags.VertexAttributeReadBit | AccessFlags.HostReadBit);
    }

    /// <summary>
    /// Sets <paramref name="e"/>'s draw arguments, five uints per surface (the instance count is the GPU's): the next
    /// <see cref="Dispatch"/> writes them when they changed.
    /// </summary>
    public static void SetArgs(ParticleGpuEmitter e, ReadOnlySpan<uint> args)
    {
        var surfaces = args.Length / 5;
        if (surfaces * ArgsStride > (int)(e.Args?.Size ?? 0) || args.Length > e.ArgsWritten.Length)
            return;
        if (e.ArgsCount == surfaces && args.SequenceEqual(e.ArgsWritten.AsSpan(0, args.Length)))
            return;
        args.CopyTo(e.ArgsWritten);
        e.ArgsCount = surfaces;
        e.ArgsDirty = true;
    }

    // The number of simulate dispatches this frame: every run in chunks, at least one (it counts the live slots).
    private static int Chunks(ParticleGpuEmitter e)
    {
        var chunks = 0;
        for (var r = 0; r < e.RunCount; r++)
            chunks += (e.Runs[r].Steps + MaxStepsPerDispatch - 1) / MaxStepsPerDispatch;
        return Math.Max(chunks, 1);
    }

    private static GpuParticlePush ChunkPush(ParticleGpuEmitter e, int chunk)
    {
        var push = e.Frame;
        push.Counter = (uint)(e.Counter * CountersPerEmitter);
        push.Amount = (uint)e.Amount;
        var total = Chunks(e);
        if (chunk == 0)
            push.Flags |= e.PendingFlags;
        if (chunk == total - 1)
            push.Flags |= GpuParticlePush.CountLive;
        push.Steps = 0;
        push.BaseTime = (float)e.Clock;
        var index = 0;
        for (var r = 0; r < e.RunCount; r++)
        {
            var run = e.Runs[r];
            for (var done = 0; done < run.Steps; done += MaxStepsPerDispatch, index++)
            {
                if (index != chunk)
                    continue;
                push.Steps = (uint)Math.Min(MaxStepsPerDispatch, run.Steps - done);
                push.GravityDt.W = run.Dt;
                push.BaseTime = (float)(run.Start + (double)done * run.Dt);
                return push;
            }
        }

        return push; // no step due: apply the flags and count
    }

    private static void WriteParams(ParticleGpuEmitter e, int slot)
    {
        var tables = e.Tables;
        var tablesVersion = tables?.Version ?? 0;
        if (e.ParamsValid[slot] && e.WrittenTables[slot] == tablesVersion && e.WrittenConstants[slot].Equals(e.Constants))
            return;
        e.ParamsValid[slot] = true;
        e.WrittenTables[slot] = tablesVersion;
        e.WrittenConstants[slot] = e.Constants;
        var span = e.Params[slot]!.MappedSpan;
        MemoryMarshal.Write(span, in e.Constants);
        var at = GpuParticleConstants.Size;
        var scale = MemoryMarshal.Cast<byte, float>(span.Slice(at, ParticleCurveTables.Size * 4));
        at += ParticleCurveTables.Size * 4;
        var ramp = MemoryMarshal.Cast<byte, Vector4>(span.Slice(at, ParticleCurveTables.Size * 16));
        at += ParticleCurveTables.Size * 16;
        var initial = MemoryMarshal.Cast<byte, Vector4>(span.Slice(at, ParticleCurveTables.Size * 16));
        if (tables?.Scale is { } s)
            s.CopyTo(scale);
        if (tables?.ColorRamp is { } r)
            r.CopyTo(ramp);
        if (tables?.ColorInitialRamp is { } c)
            c.CopyTo(initial);
    }

    private void WriteSets(ParticleGpuEmitter e, int slot, GpuBuffer counters, CommandBuffer cb)
    {
        var key = (e.State!.Handle.Handle, e.Schedule!.Handle.Handle, e.Params[slot]!.Handle.Handle, counters.Handle.Handle,
            e.Instances!.Handle.Handle);
        if (e.ArgsDirty && e.ArgsCount > 0)
        {
            // Draw arguments set since the last dispatch (SetArgs): written in this transfer section.
            e.ArgsDirty = false;
            fixed (uint* p = e.ArgsWritten)
                _ctx.Vk.CmdUpdateBuffer(cb, e.Args!.Handle, 0, (ulong)(e.ArgsCount * ArgsStride), p);
        }

        if (e.SetBuffers[slot] == key)
            return;
        e.SetBuffers[slot] = key;
        ReadOnlySpan<VkBuffer> simulate = [e.State.Handle, e.Params[slot]!.Handle, counters.Handle, e.Schedule.Handle];
        _simulate.WriteSet(e.SimulateSets[slot], simulate);
        ReadOnlySpan<VkBuffer> instances = [e.State.Handle, e.Params[slot]!.Handle, counters.Handle, e.Instances.Handle];
        _instances.WriteSet(e.InstanceSets[slot], instances);
    }

    // The shared counters, doubled when an emitter's index is past them (the old buffer stays valid for frames in flight).
    private GpuBuffer EnsureCounters()
    {
        var needed = (ulong)Math.Max(_nextCounter, 1) * CountersPerEmitter * 4;
        if (_counters is { } current && current.Size >= needed)
            return current;
        var size = Math.Max(needed, Math.Max((_counters?.Size ?? 0) * 2, 64 * CountersPerEmitter * 4));
        _counters?.Dispose();
        return _counters = GpuBuffer.Create(_ctx, size,
            BufferUsageFlags.StorageBufferBit | BufferUsageFlags.TransferSrcBit | BufferUsageFlags.TransferDstBit, GpuMemoryUsage.DeviceLocal);
    }

    private GpuBuffer EnsureReadback(int slot, ulong size)
    {
        if (_readback[slot] is { } current && current.Size >= size)
            return current;
        _readback[slot]?.Dispose();
        return _readback[slot] = GpuBuffer.Create(_ctx, size, BufferUsageFlags.TransferDstBit, GpuMemoryUsage.Readback);
    }

    // This slot's fence was waited: the counts (and captures) it copied MaxFramesInFlight frames ago are in.
    private void Deliver(int slot)
    {
        var readback = _readback[slot];
        foreach (var e in _emitters)
        {
            if (e.RecordedFrame[slot] == 0)
                continue;
            e.RecordedFrame[slot] = 0;
            if (readback is not null && e.Counter >= 0 && (ulong)(e.Counter * CountersPerEmitter + 1) * 4 <= readback.Size)
            {
                e.LiveCount = (int)MemoryMarshal.Read<uint>(readback.MappedSpan[(e.Counter * CountersPerEmitter * 4)..]);
                e.LiveClock = e.RecordedClock[slot];
                e.LiveEpoch = e.RecordedEpoch[slot];
                e.HasReadback = true;
            }

            if (e.CaptureCallbacks[slot] is { } callback && e.CaptureBuffer is { } capture)
            {
                e.CaptureCallbacks[slot] = null;
                var particles = MemoryMarshal.Cast<byte, GpuParticle>(capture.MappedSpan[..(e.Amount * GpuParticle.Size)]);
                var decoded = new Particle3D[particles.Length];
                for (var i = 0; i < particles.Length; i++)
                    decoded[i] = Decode(particles[i]);
                callback(decoded);
            }
        }
    }

    private void RecordCapture(CommandBuffer cb, ParticleGpuEmitter e, int slot, Action<Particle3D[]> callback)
    {
        var size = (ulong)e.Amount * GpuParticle.Size;
        if (e.CaptureBuffer is null || e.CaptureBuffer.Size < size)
        {
            e.CaptureBuffer?.Dispose();
            e.CaptureBuffer = GpuBuffer.Create(_ctx, size, BufferUsageFlags.TransferDstBit, GpuMemoryUsage.Readback);
        }

        var region = new BufferCopy { Size = size };
        _ctx.Vk.CmdCopyBuffer(cb, e.State!.Handle, e.CaptureBuffer.Handle, 1, &region);
        e.CaptureCallbacks[slot] = callback;
        e.CaptureCallback = null;
    }

    /// <summary>A GPU slot as the CPU target's <see cref="Particle3D"/> (tests).</summary>
    internal static Particle3D Decode(in GpuParticle g) => new()
    {
        Alive = g.VelocityLife.W >= 0f,
        Age = g.PositionAge.W,
        Life = Math.Max(g.VelocityLife.W, 0f),
        Position = new Vector3(g.PositionAge.X, g.PositionAge.Y, g.PositionAge.Z),
        Velocity = new Vector3(g.VelocityLife.X, g.VelocityLife.Y, g.VelocityLife.Z),
        PreviousPosition = new Vector3(g.PreviousAngle.X, g.PreviousAngle.Y, g.PreviousAngle.Z),
        Angle = g.PreviousAngle.W,
        PreviousAngle = g.Motion.X,
        Scale = g.Motion.Y,
        Accel = g.Motion.Z,
        Damping = g.Motion.W,
        Spin = BitConverter.UInt32BitsToSingle(g.Spin),
        Turbulence = BitConverter.UInt32BitsToSingle(g.Turbulence),
        Color = new Vector4(Half16(g.ColorRG & 0xffff), Half16(g.ColorRG >> 16), Half16(g.ColorBA & 0xffff), Half16(g.ColorBA >> 16)),
    };

    private static float Half16(uint bits) => (float)BitConverter.UInt16BitsToHalf((ushort)bits);

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        foreach (var e in _emitters.ToArray())
            Release(e);
        _counters?.Dispose();
        _counters = null;
        for (var s = 0; s < Slots; s++)
        {
            _readback[s]?.Dispose();
            _readback[s] = null;
        }

        _simulateShader.Dispose();
        _instanceShader.Dispose();
    }
}
