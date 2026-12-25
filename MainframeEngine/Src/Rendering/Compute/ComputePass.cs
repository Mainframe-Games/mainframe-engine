using System.Collections;
using System.Runtime.CompilerServices;

namespace MainframeEngine;

/// <summary>Where in the frame a <see cref="ComputePass"/> runs (docs/shaders/compute.md#stages).</summary>
public enum ComputeStage
{
    /// <summary>After the upload queue and the skinning pass, before the shadow passes: work that draws read.</summary>
    BeforeShadows,

    /// <summary>
    /// After the main view's depth prepass (or where it would be, when the frame has none), before the main pass: work
    /// that reads this frame's depth.
    /// </summary>
    AfterPrepass,
}

/// <summary>
/// The named buffers a <see cref="ComputePass"/> binds, by the kernel's names: <c>Bindings = { ["agents"] = agents.ReadWrite() }</c>.
/// </summary>
public sealed class ComputeBindings : IEnumerable<KeyValuePair<string, ComputeBinding>>
{
    private readonly Dictionary<string, ComputeBinding> _bindings = new(StringComparer.Ordinal);

    /// <summary>Bumped on every change (the pass rewrites its descriptor sets and checks again).</summary>
    internal int Version { get; private set; }

    public ComputeBinding this[string name]
    {
        get => _bindings[name];
        set
        {
            ArgumentNullException.ThrowIfNull(name);
            ArgumentNullException.ThrowIfNull(value.Buffer);
            RenderLane.Join();
            _bindings[name] = value;
            Version++;
        }
    }

    public int Count => _bindings.Count;

    public bool TryGetValue(string name, out ComputeBinding binding) => _bindings.TryGetValue(name, out binding);

    public bool Remove(string name)
    {
        RenderLane.Join();
        var removed = _bindings.Remove(name);
        if (removed)
            Version++;
        return removed;
    }

    public IEnumerator<KeyValuePair<string, ComputeBinding>> GetEnumerator() => _bindings.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

/// <summary>
/// One compute dispatch per frame (docs/shaders/compute.md): a <see cref="Kernel"/>, its <see cref="Bindings"/> with
/// declared access, push data and a dispatch size. Add it with <see cref="RenderServer.AddComputePass"/>; passes run in
/// the order added, each in a GPU profiler zone named <see cref="Name"/>, with the barriers their declared access needs.
/// Setters may be called any time on the main thread; the next frame uses the new values.
/// </summary>
public sealed unsafe class ComputePass
{
    private readonly byte[] _push = new byte[ComputeShaderLayout.MaxPushSize];
    private int _pushSize;

    public ComputePass(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        Name = name;
        Marker = EngineMarkers.Gpu(name);
    }

    /// <summary>The pass's GPU profiler zone name.</summary>
    public string Name { get; }

    public ComputeShader? Kernel
    {
        get;
        set
        {
            RenderLane.Join();
            field = value;
        }
    }

    public ComputeBindings Bindings { get; } = new();

    /// <summary>When false the pass records nothing (its bindings and push data are kept).</summary>
    public bool Enabled
    {
        get;
        set
        {
            RenderLane.Join();
            field = value;
        }
    } = true;

    /// <summary>Thread groups per dispatch (set by <see cref="Dispatch"/>).</summary>
    public (uint X, uint Y, uint Z) Groups { get; private set; } = (1, 1, 1);

    /// <summary>The indirect arguments, when set by <see cref="DispatchIndirect"/>: three <c>uint</c> group counts at the offset.</summary>
    public GpuStorageBuffer? IndirectArgs { get; private set; }

    public ulong IndirectOffset { get; private set; }

    internal ProfilerMarker Marker { get; }

    internal ReadOnlySpan<byte> PushData => _push.AsSpan(0, _pushSize);

    /// <summary>Dispatches <paramref name="groupsX"/> × <paramref name="groupsY"/> × <paramref name="groupsZ"/> thread groups each frame.</summary>
    public void Dispatch(uint groupsX, uint groupsY = 1, uint groupsZ = 1)
    {
        if (groupsX == 0 || groupsY == 0 || groupsZ == 0)
            throw new ArgumentOutOfRangeException(nameof(groupsX), "Every group count is at least 1 (disable the pass to skip it).");
        RenderLane.Join();
        Groups = (groupsX, groupsY, groupsZ);
        IndirectArgs = null;
    }

    /// <summary>
    /// Dispatches the group counts a pass wrote into <paramref name="args"/> at <paramref name="offset"/> (three
    /// <c>uint</c>s; the buffer needs <see cref="GpuBufferUsage.Indirect"/>). An earlier pass may write them this frame.
    /// </summary>
    public void DispatchIndirect(GpuStorageBuffer args, ulong offset = 0)
    {
        ArgumentNullException.ThrowIfNull(args);
        if (!args.Usage.HasFlag(GpuBufferUsage.Indirect))
            throw new ArgumentException("Indirect arguments need a buffer created with GpuBufferUsage.Indirect.", nameof(args));
        if (offset % 4 != 0 || offset + 12 > args.Size)
            throw new ArgumentOutOfRangeException(nameof(offset), $"Three uints at {offset} do not fit the {args.Size}-byte buffer at a 4-byte offset.");
        RenderLane.Join();
        IndirectArgs = args;
        IndirectOffset = offset;
    }

    /// <summary>Sets the push block (≤ 128 bytes; its size must match the kernel's). Copied, so <paramref name="data"/> may change after.</summary>
    public void SetPushData<T>(in T data) where T : unmanaged
    {
        var size = Unsafe.SizeOf<T>();
        if (size > ComputeShaderLayout.MaxPushSize)
            throw new ArgumentException($"Push data is at most {ComputeShaderLayout.MaxPushSize} bytes; {typeof(T).Name} is {size}.", nameof(data));
        RenderLane.Join();
        fixed (T* p = &data)
            new ReadOnlySpan<byte>(p, size).CopyTo(_push);
        _pushSize = size;
    }

    /// <summary>
    /// What would stop the pass from running as set up (empty when it can run): no kernel, a binding the kernel does not
    /// declare, a kernel slot with no binding, push data of the wrong size, or a buffer bound <see cref="ComputeAccess.Read"/>
    /// to a slot the kernel can write (a hazard the engine would not guard).
    /// </summary>
    public IReadOnlyList<string> Problems()
    {
        var problems = new List<string>();
        if (Kernel is not { } kernel)
        {
            problems.Add($"{Name}: no kernel.");
            return problems;
        }

        var layout = kernel.Layout;
        foreach (var (name, binding) in Bindings)
        {
            if (layout.Find(name) is not { } slot)
                problems.Add($"{Name}: '{name}' is not a buffer of {kernel.Name} (it has {string.Join(", ", layout.Buffers.Select(b => b.Name))}).");
            else if (binding.Access == ComputeAccess.Read && !slot.ReadOnly)
                problems.Add($"{Name}: '{name}' is bound Read, but {kernel.Name} declares it writable (RW); bind it ReadWrite or make it read-only in the kernel.");
            if (binding.Buffer.IsDisposed)
                problems.Add($"{Name}: '{name}' is bound to a disposed buffer.");
        }

        if (IndirectArgs is { IsDisposed: true })
            problems.Add($"{Name}: its indirect arguments buffer is disposed.");
        else if (IndirectArgs is { } args && IndirectOffset + 12 > args.Size)
            problems.Add($"{Name}: three uints at {IndirectOffset} do not fit its {args.Size}-byte indirect arguments buffer (resized?).");
        foreach (var slot in layout.Buffers)
            if (!Bindings.TryGetValue(slot.Name, out _))
                problems.Add($"{Name}: {kernel.Name}'s '{slot.Name}' has no binding.");
        if (_pushSize != layout.PushSize)
            problems.Add($"{Name}: push data is {_pushSize} bytes; {kernel.Name}'s push block is {layout.PushSize}.");
        return problems;
    }
}
