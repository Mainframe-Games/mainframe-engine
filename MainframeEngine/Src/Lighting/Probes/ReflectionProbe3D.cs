using System.Numerics;

namespace MainframeEngine;

/// <summary>When a <see cref="ReflectionProbe3D"/> captures the scene again.</summary>
public enum ReflectionProbeUpdateMode
{
    /// <summary>On entering the tree and on every <see cref="ReflectionProbe3D.Update"/>.</summary>
    Once,

    /// <summary>
    /// <see cref="Once"/>, and whenever the probe's <see cref="MainframeEngine.DayNightCycle"/> steps its sun
    /// (<see cref="MainframeEngine.DayNightCycle.SunSteps"/>), so the reflections follow the day.
    /// </summary>
    SunStep,
}

/// <summary>
/// A local reflection source (ADR 0307, issue #308; Godot's <c>ReflectionProbe</c>, Unreal's box reflection capture):
/// the scene around the node, captured into a cube and prefiltered like the sky's radiance, which PBR surfaces, glass and
/// water inside its box reflect instead of the sky wherever screen-space reflections miss. The capture is made at run
/// time, one face a frame, and again on <see cref="Update"/> (or every sun step with <see cref="ReflectionProbeUpdateMode.SunStep"/>);
/// the previous capture shows until the new one is done.
/// </summary>
/// <remarks>
/// <para>A point inside several boxes reflects the smallest one's probe, faded to the sky over
/// <see cref="BlendDistance"/> inside its edge (one probe per point). A world binds up to
/// <see cref="ShaderLimits.MaxReflectionProbes"/> probes; the rest are ignored with a warning.</para>
/// <para>The box is axis-aligned: the node's rotation and scale are ignored, as for <see cref="Ecs.LightProbeBake"/>. The
/// capture leaves out reflection probes (no feedback), post-processing and shadows (lights light it unshadowed); it has
/// the sky, the light probes, every mesh, water, particles and labels. Moving the probe keeps the old capture until the
/// next <see cref="Update"/>.</para>
/// </remarks>
[EditorIcon("sphere")]
public sealed class ReflectionProbe3D : Node3D, IReflectionProbe
{
    private World3D? _world;
    private DayNightCycle? _cycle;
    private long _cycleSteps = -1;

    /// <summary>Half the size of the box the probe applies to, centred on the node (metres).</summary>
    [Export]
    public Vector3 Extents { get; set; } = new(10f, 10f, 10f);

    /// <summary>
    /// Parallax-correct the reflections against the box (Lagarde's box projection): right for a room or a street whose walls
    /// are the box. Off, the capture is treated as infinitely far (right for distant surroundings).
    /// </summary>
    [Export]
    public bool BoxProjection { get; set; }

    /// <summary>How far inside the box's edge the probe fades to the sky (metres; 0: a hard edge).</summary>
    [Export(Range = "0,100,0.01")]
    public float BlendDistance { get; set; } = 1f;

    /// <summary>Multiplies the captured light.</summary>
    [Export(Range = "0,16,0.01")]
    public float Intensity { get; set; } = 1f;

    [Export]
    public ReflectionProbeUpdateMode UpdateMode { get; set; } = ReflectionProbeUpdateMode.Once;

    /// <summary><see cref="ReflectionProbeUpdateMode.SunStep"/>: the cycle to follow (empty: the first in the scene).</summary>
    [Export]
    public NodePath DayNightCycle { get; set; } = "";

    /// <summary>Captures finished since the node was created (one capture is six faces over six frames).</summary>
    public int CaptureCount { get; internal set; }

    /// <summary>True while a capture is queued and not yet started.</summary>
    public bool CapturePending { get; internal set; }

    /// <summary>
    /// Captures the scene again, starting with the next frame that has a view free. A capture in progress finishes first
    /// and the new one follows it. Without a renderer nothing happens until there is one.
    /// </summary>
    public void Update() => CapturePending = true;

    /// <summary>The box in world space (axis-aligned around the global position).</summary>
    public Aabb WorldBounds
    {
        get
        {
            var extents = Vector3.Abs(Extents);
            var center = GlobalPosition;
            return new Aabb(center - extents, center + extents);
        }
    }

    /// <summary>The atlas holding this probe's capture (render server), or null.</summary>
    internal ReflectionProbeAtlas? Atlas { get; set; }

    ReflectionProbeAtlas? IReflectionProbe.Atlas
    {
        get => Atlas;
        set => Atlas = value;
    }

    int IReflectionProbe.AtlasSlot
    {
        get => AtlasSlot;
        set => AtlasSlot = value;
    }

    int IReflectionProbe.CaptureCount
    {
        get => CaptureCount;
        set => CaptureCount = value;
    }

    bool IReflectionProbe.CapturePending
    {
        get => CapturePending;
        set => CapturePending = value;
    }

    Vector3 IReflectionProbe.Center => GlobalPosition;

    bool IReflectionProbe.Shown => IsVisibleInTree();

    bool IReflectionProbe.Placed => IsInsideTree;

    void IReflectionProbe.Poll() => PollSunStep();

    /// <summary>The probe's cube in <see cref="Atlas"/> minus one (cube 0 is the sky), or −1.</summary>
    internal int AtlasSlot { get; set; } = -1;

    /// <summary>
    /// <see cref="ReflectionProbeUpdateMode.SunStep"/>: queues a capture when the cycle's sun stepped since the last call
    /// (the render server calls it once a frame). The first call only records the step count.
    /// </summary>
    internal void PollSunStep()
    {
        if (UpdateMode != ReflectionProbeUpdateMode.SunStep)
            return;
        _cycle ??= MainframeEngine.DayNightCycle.Find(this, DayNightCycle);
        if (_cycle is not { } cycle || cycle.SunSteps == _cycleSteps)
            return;
        if (_cycleSteps >= 0)
            Update();
        _cycleSteps = cycle.SunSteps;
    }

    protected override void OnEnterTree()
    {
        base.OnEnterTree();
        CapturePending = true;
        _world = GetWorld3D();
        _world?.AddReflectionProbe(this);
    }

    protected override void OnExitTree()
    {
        _world?.RemoveReflectionProbe(this);
        _world = null;
        _cycle = null;
        _cycleSteps = -1;
        Atlas = null; // the atlas frees the slot
        AtlasSlot = -1;
        base.OnExitTree();
    }
}
