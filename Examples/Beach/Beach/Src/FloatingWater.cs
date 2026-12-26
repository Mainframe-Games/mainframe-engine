using System.Numerics;
using System.Runtime.InteropServices;
using MainframeEngine;
using MainframeEngine.Ecs;

namespace Beach;

/// <summary>
/// What passes between the <see cref="Water"/> and the bodies that float in it: where they are goes to the kernels, which press the water
/// aside, and the water at their points comes back some frames later.
/// </summary>
internal sealed class FloatingWater : IDisposable
{
    private readonly Floating.Body[] _bodies;
    private readonly Vector4[] _probes;
    private readonly GpuStorageBuffer<Floating.Body> _bodyBuffer;
    private readonly GpuStorageBuffer<Vector4> _probeBuffer;
    private readonly GpuStorageBuffer<float> _pressed;
    private readonly ComputeShader _bodiesKernel = new("Assets/Shaders/water_bodies.comp.slang");
    private readonly ComputeShader _probeKernel = new("Assets/Shaders/water_probe.comp.slang");
    private readonly ReadbackCallback<Vector4> _read;

    public FloatingWater(int cells, uint groups, int count, GpuStorageBuffer<Vector4> water, GpuStorageBuffer<float> bed)
    {
        _bodies = new Floating.Body[count];
        _probes = new Vector4[count * Floating.Points];
        _bodyBuffer = new GpuStorageBuffer<Floating.Body>(count);
        _probeBuffer = new GpuStorageBuffer<Vector4>(_probes.Length);
        _pressed = new GpuStorageBuffer<float>(cells * cells);
        _pressed.SetData(new float[cells * cells]);
        _read = probes => probes.CopyTo(_probes);
        Bodies = new ComputePass("Water bodies")
        {
            Kernel = _bodiesKernel,
            Bindings = { ["bodies"] = _bodyBuffer.Read(), ["bed"] = bed.Read(), ["water"] = water.ReadWrite(), ["pressed"] = _pressed.ReadWrite() },
        };
        Bodies.Dispatch(groups, groups);
        Probe = new ComputePass("Water probe")
        {
            Kernel = _probeKernel,
            Bindings = { ["bodies"] = _bodyBuffer.Read(), ["water"] = water.Read(), ["bed"] = bed.Read(), ["probes"] = _probeBuffer.ReadWrite() },
        };
        Probe.Dispatch((uint)count);
    }

    /// <summary>Runs before the steps of the water.</summary>
    public ComputePass Bodies { get; }

    /// <summary>Runs after them.</summary>
    public ComputePass Probe { get; }

    public ReadOnlySpan<Vector4> Probes(int body) => _probes.AsSpan(body * Floating.Points, Floating.Points);

    public void Place(in Floater floater, in LocalTransform place, in BodyVelocity3D velocity) =>
        _bodies[floater.Index] = new Floating.Body(
            new Vector4(Floating.At(floater, place.Translation, place.Rotation, 0f), floater.Radius),
            new Vector4(Floating.At(floater, place.Translation, place.Rotation, 1f), 0f),
            new Vector4(velocity.Linear, 0f),
            new Vector4(velocity.Angular, 0f));

    /// <summary>Once a frame, with the push data of the water.</summary>
    public void Exchange<T>(in T push)
        where T : unmanaged
    {
        SetPushData(push);
        _bodyBuffer.SetData(_bodies);
        _probeBuffer.ReadbackAsync(0, _probeBuffer.Count, _read);
    }

    /// <summary>The passes need it before they are added.</summary>
    public void SetPushData<T>(in T push)
        where T : unmanaged
    {
        Bodies.SetPushData(push);
        Probe.SetPushData(push);
    }

    public void RemoveFrom(RenderServer render)
    {
        render.RemoveComputePass(Bodies);
        render.RemoveComputePass(Probe);
        Dispose();
    }

    public void Dispose()
    {
        _bodyBuffer.Dispose();
        _probeBuffer.Dispose();
        _pressed.Dispose();
        _bodiesKernel.Dispose();
        _probeKernel.Dispose();
    }
}
