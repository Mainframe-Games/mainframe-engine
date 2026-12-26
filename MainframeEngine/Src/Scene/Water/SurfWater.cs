using System.Numerics;
using System.Runtime.InteropServices;

namespace MainframeEngine;

/// <summary>How a patch of simulated water is made (<see cref="SurfWater"/>).</summary>
public readonly record struct SurfSettings()
{
    /// <summary>Metres along each side.</summary>
    public float Size { get; init; } = 64f;

    /// <summary>Cells along each side.</summary>
    public int Cells { get; init; } = 512;

    /// <summary>Steps in a 60th of a second. The smaller the cells, the more it takes: 4 for 12.5 cm, 2 for 25 cm.</summary>
    public int StepsPerTick { get; init; } = 4;

    /// <summary>The most steps one frame takes, in 60ths of a second. In a longer frame the water runs slow.</summary>
    public int LongestFrame { get; init; } = 2;

    /// <summary>Manning's roughness of the bed, s/m^(1/3): 0.02 for sand, 0 for none.</summary>
    public float Roughness { get; init; } = 0.02f;

    /// <summary>Metres the highest waves from the sea stand above it when still; 0 for a basin closed on all sides.</summary>
    public float WaveHeight { get; init; }

    /// <summary>Seconds until ground that a wave has reached is dry again.</summary>
    public float DryTime { get; init; } = 45f;
}

/// <summary>The waves of an <see cref="Ecs.Ocean"/> around a patch at <paramref name="Time"/>, the clock of the shaders.</summary>
/// <param name="Waves">The waves.</param>
/// <param name="Middle">The patch's middle in the world, x and z.</param>
/// <param name="Across">Its x axis in the world.</param>
/// <param name="Time">Seconds.</param>
internal readonly record struct OceanFrame(OceanWaves Waves, Vector2 Middle, Vector2 Across, double Time);

/// <summary>Where the ocean of a world draws the simulated water of a <see cref="Ecs.Surf"/> (include/surf_patch.slang) and wets the ground (Terrain/TerrainSplat.vk.frag.slang).</summary>
/// <param name="Cells"><see cref="SurfWater.Shared"/>; null when there is none.</param>
/// <param name="Place">The middle's XZ relative to the render origin, and the x axis of the patch in the world.</param>
/// <param name="Grid">Metres and cells along a side, the metres over which it blends in, and 1; the first is 0 while the water rests, all are when there is none.</param>
/// <param name="Level">The height of the still sea relative to the render origin.</param>
/// <param name="Bed">Of <see cref="SurfWater.SetSurroundings"/>: the XZ of the first height relative to the render origin, heights per metre, and heights along a side.</param>
/// <param name="Ocean">What the ocean is drawn with. Other water, such as a lake above the sea, is not of this patch.</param>
/// <param name="Relief"><see cref="SurfTracks.Buffers"/>; null while nothing has left tracks.</param>
/// <param name="Tracks"><see cref="SurfTracks.Place"/>; 0 without them.</param>
internal readonly record struct SurfPatch(GpuStorageBuffer? Cells, Vector4 Place, Vector4 Grid, float Level, Vector4 Bed, Material? Ocean, GpuStorageBuffer[]? Relief = null, Vector3 Tracks = default);

/// <summary>
/// A square of water that is simulated on the GPU: waves come in at the side of -X, break, run up the ground and drain back (docs/worlds/surf.md). It knows only
/// its own axes, with the middle at 0 and the still sea at height 0; a <see cref="Ecs.Surf"/> puts one on a terrain. Every step is two passes, and there are as many as the
/// longest frame may take, of which <see cref="Advance"/> turns on those that are due.
/// </summary>
public sealed class SurfWater : IDisposable
{
    /// <summary>Metres at the side of the sea in which the water is steered to the waves out there. What is changed there does not last.</summary>
    public const float SeaBand = 9f;

    private const float FoamLife = 3.5f;
    private const float Soaking = 0.002f;
    private const float LeastSeaDepth = 0.5f;
    private const uint GroupSize = 8;

    private static readonly string[] s_waveNames = [.. Enumerable.Range(0, SurfWaves.Count).Select(static i => $"surf_wave{i}")];

    // WaterPush in include/mainframe/shallow_water.slang.
    [StructLayout(LayoutKind.Sequential)]
    private record struct Push(int Cells, float CellSize, float Step, float Manning, float SeaBand, float SeaDepth, float FoamLife, float Soaking, float Elapsed, float DryTime, int FirstWave, int WaveCount,
        int AllSides, float Pad = 0f);

    // ShiftPush in shift.comp.slang.
    [StructLayout(LayoutKind.Sequential)]
    private record struct ShiftPush(int Cells, float CellSize, int MovedX, int MovedZ, int WaveCount, int Pad = 0);

    // ReportPush in report.comp.slang.
    [StructLayout(LayoutKind.Sequential)]
    private record struct ReportPush(int Cells, int Stride, int Side, int Pad, int MovedX, int MovedZ);

    // PressPush in press.comp.slang.
    [StructLayout(LayoutKind.Sequential)]
    private record struct PressPush(int Cells, float CellSize, float Elapsed, int Bodies, int Moved);

    // Frames after the last body until the water has closed behind it.
    private const int Closing = 180;

    private readonly RenderServer _render;
    private readonly float _seaDepth;
    private readonly bool _inOcean;
    private readonly GpuStorageBuffer<Vector4> _waveBuffer;
    private readonly Vector4[] _waves; // of each step of the longest frame
    private readonly GpuStorageBuffer<Vector4> _next;
    private readonly ComputeTexture _surface;
    private readonly ComputeTexture _drift;
    private readonly ComputeShader _flow = new("Assets/Surf/flow.comp.slang");
    private readonly ComputeShader _depth = new("Assets/Surf/depth.comp.slang");
    private readonly ComputeShader _publish = new("Assets/Surf/publish.comp.slang");
    private readonly ComputeShader _carry = new("Assets/Surf/drift.comp.slang");
    private readonly ComputeShader? _share;
    private readonly GpuStorageBuffer<float>? _nextWetness;
    private readonly ComputeShader? _shift;
    private readonly ComputeShader? _settle;
    private readonly ComputePass? _shiftPass;
    private readonly ComputePass? _settlePass;
    private readonly ComputeShader _give = new("Assets/Surf/press.comp.slang");
    private readonly GpuStorageBuffer<SurfPress> _bodyBuffer = new(SurfPress.Most);
    private readonly GpuStorageBuffer<float> _pressed;
    private readonly ComputePass _pressPass;
    private readonly SurfPress[] _bodies = new SurfPress[SurfPress.Most];
    private int _bodyCount;
    private int _closing;
    private readonly ComputeShader _tell = new("Assets/Surf/report.comp.slang");
    private readonly GpuStorageBuffer<Vector4> _reportBuffer;
    private readonly ComputePass _reportPass;
    private readonly ReadbackCallback<Vector4> _takeReport;
    private readonly List<ComputePass> _passes = [];
    private readonly ComputePass _publishPass;
    private StepClock _clock;
    private int _enabled;
    private OceanFrame _ocean;
    private bool _rests;
    private bool _moved; // since the last Advance

    /// <param name="render">Runs the passes. It needs the Vulkan renderer.</param>
    /// <param name="settings">Size and waves.</param>
    /// <param name="ground">The height of the ground in the middle of each cell, row by row from -Z, in metres above the still sea.</param>
    /// <param name="depths">The water at the start in the same order, in metres; empty for a still sea.</param>
    public SurfWater(RenderServer render, in SurfSettings settings, ReadOnlySpan<float> ground, ReadOnlySpan<float> depths = default)
        : this(render, settings, ground, depths, inOcean: false)
    {
    }

    /// <param name="inOcean">An <see cref="Ecs.Ocean"/> sends the waves (<see cref="FollowOcean"/>) from all sides and draws the water, out of <see cref="Shared"/>.</param>
    /// <inheritdoc cref="SurfWater(RenderServer, in SurfSettings, ReadOnlySpan{float}, ReadOnlySpan{float})"/>
    internal SurfWater(RenderServer render, in SurfSettings settings, ReadOnlySpan<float> ground, ReadOnlySpan<float> depths, bool inOcean)
    {
        ArgumentNullException.ThrowIfNull(render);
        ArgumentOutOfRangeException.ThrowIfLessThan(settings.Cells, 8);
        ArgumentOutOfRangeException.ThrowIfLessThan(settings.StepsPerTick, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(settings.LongestFrame, 1);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(settings.Size);
        var (cells, count) = (settings.Cells, settings.Cells * settings.Cells);
        ArgumentOutOfRangeException.ThrowIfNotEqual(ground.Length, count);
        if (!depths.IsEmpty)
            ArgumentOutOfRangeException.ThrowIfNotEqual(depths.Length, count);
        _render = render;
        _inOcean = inOcean;
        Settings = settings;
        StepSeconds = 1f / (60 * settings.StepsPerTick);
        var most = settings.StepsPerTick * settings.LongestFrame;
        _clock = new StepClock(StepSeconds, most);
        _seaDepth = MathF.Max(-(inOcean ? Lowest(ground) : ground[cells / 2 * cells]), LeastSeaDepth);
        _waves = new Vector4[most * WaveCount];
        _waveBuffer = new GpuStorageBuffer<Vector4>(_waves.Length);
        _waveBuffer.SetData(_waves);

        var start = new Vector4[count];
        for (var i = 0; i < count; i++)
            start[i].X = depths.IsEmpty ? MathF.Max(0f, -ground[i]) : depths[i];
        State = new GpuStorageBuffer<Vector4>(count);
        State.SetData(start);
        _next = new GpuStorageBuffer<Vector4>(count);
        Bed = new GpuStorageBuffer<float>(count);
        Bed.SetData(ground);
        Wetness = new GpuStorageBuffer<float>(count);
        Wetness.SetData(new float[count]);
        (_surface, _drift) = (new ComputeTexture(cells, cells), new ComputeTexture(cells, cells));

        if (inOcean)
        {
            _nextWetness = new GpuStorageBuffer<float>(count);
            (_shift, _settle) = (new ComputeShader("Assets/Surf/shift.comp.slang"), new ComputeShader("Assets/Surf/settle.comp.slang"));
            _shiftPass = Launch(new ComputePass("Surf shift") { Kernel = _shift }, new ShiftPush(cells, CellSize, 0, 0, WaveCount), ("water", State.Read()), ("bed", Bed.Read()), ("wetness", Wetness.Read()), ("waves", _waveBuffer.Read()),
                ("next", _next.ReadWrite()), ("nextWetness", _nextWetness.ReadWrite()));
            _settlePass = Launch(new ComputePass("Surf settle") { Kernel = _settle }, cells, ("moved", _next.Read()), ("movedWetness", _nextWetness.Read()), ("water", State.ReadWrite()), ("wetness", Wetness.ReadWrite()));
        }

        _pressed = new GpuStorageBuffer<float>(count);
        _pressed.SetData(new float[count]);
        _bodyBuffer.SetData(_bodies);
        _pressPass = Launch(new ComputePass("Surf press") { Kernel = _give }, new PressPush(cells, CellSize, 0f, 0, 0),
            ("bodies", _bodyBuffer.Read()), ("bed", Bed.Read()), ("water", State.ReadWrite()), ("pressed", _pressed.ReadWrite()));

        for (var i = 0; i < most; i++)
        {
            Add("Surf flow", _flow, State, ("bed", Bed.Read()), ("next", _next.ReadWrite()));
            Add("Surf depth", _depth, _next, ("bed", Bed.Read()), ("waves", _waveBuffer.Read()), ("next", State.ReadWrite()));
        }

        _publishPass = Add("Surf publish", _publish, State, ("bed", Bed.Read()), ("surface", _surface.ReadWrite()), ("wetness", Wetness.ReadWrite()));
        _publishPass.Enabled = true;
        Add("Surf drift", _carry, State, ("wetness", Wetness.Read()), ("drift", _drift.ReadWrite())).Enabled = true;
        if (inOcean)
        {
            Shared = new GpuStorageBuffer<Vector4>(count + SurroundingHeights * SurroundingHeights / 4);
            _share = new ComputeShader("Assets/Surf/share.comp.slang");
            Add("Surf share", _share, null, ("surface", _surface.ReadWrite()), ("drift", _drift.ReadWrite()), ("shared", Shared.ReadWrite())).Enabled = true;
        }

        Report = new SurfReport(cells, CellSize);
        _reportBuffer = new GpuStorageBuffer<Vector4>(Report.Count);
        _takeReport = Report.Take;
        _reportPass = Launch(new ComputePass("Surf report") { Kernel = _tell }, new ReportPush(cells, Report.Stride, Report.Side, 0, 0, 0),
            ("surface", _surface.ReadWrite()), ("drift", _drift.ReadWrite()), ("report", _reportBuffer.ReadWrite()));
        _reportPass.Dispatch(((uint)Report.Side + GroupSize - 1) / GroupSize, ((uint)Report.Side + GroupSize - 1) / GroupSize);

        Material = new ShaderMaterial { Shader = ResourceLoader.Load<Shader>("Assets/Surf/surf.slang") };
        Material.SetShaderParameter("surface", Surface);
        Material.SetShaderParameter("drift", Drift);
        Material.SetShaderParameter("patchSize", settings.Size);
        if (!inOcean)
            SendWaves(0);
    }

    /// <summary>What it was made with.</summary>
    public SurfSettings Settings { get; }

    /// <summary>Metres along each side of a cell.</summary>
    public float CellSize => Settings.Size / Settings.Cells;

    /// <summary>The length of a step.</summary>
    public float StepSeconds { get; }

    /// <summary>Steps taken so far.</summary>
    public long Steps { get; private set; }

    /// <summary>Seconds of the steps that the last <see cref="Advance"/> asked for.</summary>
    public float Elapsed { get; private set; }

    /// <summary>By cell: depth in metres, speed in m/s through the edge towards x + 1 and towards z + 1, foam from 0 to 1. A kernel of a game can read and change it.</summary>
    public GpuStorageBuffer<Vector4> State { get; }

    /// <summary>By cell: the height of the ground. A kernel of a game can change it.</summary>
    public GpuStorageBuffer<float> Bed { get; }

    /// <summary>By cell: 1 under water, then falling to 0 within <see cref="SurfSettings.DryTime"/>.</summary>
    public GpuStorageBuffer<float> Wetness { get; }

    /// <summary>For shaders: the height of the surface, the depth (below 0 where the ground is higher) and the slope along x and z.</summary>
    public Texture2D Surface => _surface.Texture;

    /// <summary>For shaders: foam, the flow along x and z in m/s, and how wet the ground is.</summary>
    public Texture2D Drift => _drift.Texture;

    /// <summary>
    /// The look of the water, for a mesh in the axes of the patch whose UVs run from 0 to 1 over it. Beyond the side of -X, where the UVs go below 0, it draws the waves that come in.
    /// </summary>
    public ShaderMaterial Material { get; }

    /// <summary>What the CPU knows of the water, while <see cref="Tell"/> asks for it.</summary>
    internal SurfReport Report { get; }

    /// <summary>What an ocean draws, packed by share.comp; null without one.</summary>
    internal GpuStorageBuffer<Vector4>? Shared { get; }

    /// <summary>Heights along a side of <see cref="SetSurroundings"/>.</summary>
    internal const int SurroundingHeights = 128;

    /// <summary>Metres from the middle to the middle of the cells with index <paramref name="cell"/>, along either side.</summary>
    public float PlaceOf(int cell) => (cell + 0.5f) * CellSize - Settings.Size / 2f;

    /// <summary>Has a pass of a game that changes the water run in every frame, before the steps. Remove it from the <see cref="RenderServer"/> when done.</summary>
    /// <param name="pass">Not added to the render server before.</param>
    public void AddBeforeSteps(ComputePass pass)
    {
        // Passes run in the order in which they were added.
        foreach (var own in _passes)
            _render.RemoveComputePass(own);
        _render.AddComputePass(pass, ComputeStage.BeforeShadows);
        foreach (var own in _passes)
            _render.AddComputePass(own, ComputeStage.BeforeShadows);
        _render.RemoveComputePass(_reportPass);
        _render.AddComputePass(_reportPass, ComputeStage.BeforeShadows);
    }

    /// <summary>Has the next frame send its water to <see cref="Report"/>, or not. Once a frame.</summary>
    /// <param name="wanted">Whether anything asks for it.</param>
    /// <param name="movedX">Cells along x from the entity to the middle.</param>
    /// <param name="movedZ">Cells along z.</param>
    internal void Tell(bool wanted, int movedX, int movedZ)
    {
        if (_reportPass.Enabled != wanted)
            _reportPass.Enabled = wanted;
        if (!wanted)
        {
            Report.Forget();
            return;
        }

        _reportPass.SetPushData(new ReportPush(Settings.Cells, Report.Stride, Report.Side, 0, movedX, movedZ));
        _reportBuffer.ReadbackAsync(0, _reportBuffer.Count, _takeReport);
    }

    /// <summary>Tells the ocean how deep it is around the patch, coarsely: heights above the still sea on a grid along the world's axes, x first. They lie behind the cells in <see cref="Shared"/>.</summary>
    /// <param name="heights"><see cref="SurroundingHeights"/> squared.</param>
    internal void SetSurroundings(ReadOnlySpan<float> heights) =>
        Shared!.SetData(MemoryMarshal.Cast<float, Vector4>(heights), Settings.Cells * Settings.Cells);

    /// <summary>The waves of the frame that the next <see cref="Advance"/> prepares.</summary>
    internal void FollowOcean(in OceanFrame ocean) => _ocean = ocean;

    /// <summary>
    /// Has the patch cover other ground from the next frame on: the water that is still inside stays where it is in the world, and the rest begins with the ocean's waves. Between
    /// <see cref="FollowOcean"/>, with the new middle, and <see cref="Advance"/>.
    /// </summary>
    /// <param name="x">Cells along x that the middle moved.</param>
    /// <param name="z">Cells along z.</param>
    /// <param name="ground">The heights at the new place, as in the constructor.</param>
    internal void Move(int x, int z, ReadOnlySpan<float> ground)
    {
        Bed.SetData(ground);
        _shiftPass!.SetPushData(new ShiftPush(Settings.Cells, CellSize, x, z, WaveCount));
        (_shiftPass.Enabled, _settlePass!.Enabled) = (true, true);
        _moved = true;
    }

    /// <summary>Has nothing run until the next <see cref="Advance"/>, for a patch without a shore.</summary>
    internal void Rest()
    {
        if (_rests)
            return;
        _rests = true;
        foreach (var pass in _passes)
            pass.Enabled = false;
        if (_shiftPass is not null)
            (_shiftPass.Enabled, _settlePass!.Enabled) = (false, false);
        (_pressPass.Enabled, _closing, _bodyCount) = (false, 0, 0);
        _enabled = 0;
    }

    /// <summary>Has the next frame take the steps that are due after <paramref name="delta"/> seconds. Once a frame.</summary>
    public void Advance(float delta)
    {
        if (_rests)
        {
            for (var i = _waves.Length / WaveCount * 2; i < _passes.Count; i++)
                _passes[i].Enabled = true;
            _rests = false;
        }

        if (_shiftPass is { } shift && shift.Enabled != _moved)
            (shift.Enabled, _settlePass!.Enabled) = (_moved, _moved);
        var moved = _moved;
        _moved = false;
        var due = _clock.Take(delta);
        for (var i = Math.Min(due, _enabled) * 2; i < Math.Max(due, _enabled) * 2; i++)
            _passes[i].Enabled = i < due * 2;
        _enabled = due;
        if (_inOcean)
            SendOcean(due);
        else if (Settings.WaveHeight > 0f)
            SendWaves(due);
        Steps += due;
        Elapsed = due * StepSeconds;
        _publishPass.SetPushData(PushFor(0, Elapsed));
        SendBodies(moved);
    }

    /// <summary>Has the water of the next <see cref="Advance"/> give way to a body, in the axes of the square. More than <see cref="SurfPress.Most"/> are left out.</summary>
    internal void Press(in SurfPress body)
    {
        var half = Settings.Size / 2f + body.Radius;
        if (_bodyCount == SurfPress.Most || MathF.Min(body.From.X, body.To.X) > half || MathF.Max(body.From.X, body.To.X) < -half || MathF.Min(body.From.Z, body.To.Z) > half
            || MathF.Max(body.From.Z, body.To.Z) < -half)
            return;
        _bodies[_bodyCount++] = body;
    }

    private void SendBodies(bool moved)
    {
        _closing = _bodyCount > 0 ? Closing : Math.Max(_closing - 1, 0);
        var needed = _closing > 0;
        if (_pressPass.Enabled != needed)
            _pressPass.Enabled = needed;
        if (needed)
        {
            _bodyBuffer.SetData(_bodies);
            _pressPass.SetPushData(new PressPush(Settings.Cells, CellSize, Elapsed, _bodyCount, moved ? 1 : 0));
        }

        _bodyCount = 0;
    }

    // To the kernels for each step of the frame, and to the shader of the open sea for the last one.
    private void SendWaves(int steps)
    {
        for (var i = 0; i < steps; i++)
        {
            var at = WavesAt(Steps + i + 1);
            for (var wave = 0; wave < WaveCount; wave++)
                _waves[i * WaveCount + wave] = at[wave];
        }

        _waveBuffer.SetData(_waves);
        var last = WavesAt(Steps + steps);
        for (var i = 0; i < WaveCount; i++)
            _render.SetGlobalShaderParameter(s_waveNames[i], last[i]);
        _render.SetGlobalShaderParameter("surf_depth", _seaDepth);
    }

    // The last step of the frame ends at the time that the ocean is drawn at. A move needs the waves in a frame without a step too.
    private void SendOcean(int steps)
    {
        steps = Math.Max(steps, 1);
        for (var i = 0; i < steps; i++)
            _ocean.Waves.CopyTo(_waves.AsSpan(i * WaveCount, WaveCount), _ocean.Middle, _ocean.Across, _ocean.Time - (steps - 1 - i) * (double)StepSeconds);
        _waveBuffer.SetData(_waves);
    }

    private int WaveCount => _inOcean ? OceanWaves.Count : SurfWaves.Count;

    private SurfWaves.Waves WavesAt(long step) => SurfWaves.At(Settings.WaveHeight, _seaDepth, step * (double)StepSeconds);

    private static float Lowest(ReadOnlySpan<float> ground)
    {
        var lowest = float.MaxValue;
        foreach (var height in ground)
            lowest = MathF.Min(lowest, height);
        return lowest;
    }

    private Push PushFor(int step, float elapsed = 0f)
    {
        var (band, depth) = _inOcean || Settings.WaveHeight > 0f ? (SeaBand, _seaDepth) : (0f, 1f);
        return new Push(Settings.Cells, CellSize, StepSeconds, Settings.Roughness, band, depth, FoamLife, band > 0f ? Soaking : 0f, elapsed, Settings.DryTime,
            step * WaveCount, WaveCount, _inOcean ? 1 : 0);
    }

    private ComputePass Add(string name, ComputeShader kernel, GpuStorageBuffer<Vector4>? water, params ReadOnlySpan<(string Name, ComputeBinding Binding)> others)
    {
        var pass = new ComputePass(name) { Kernel = kernel };
        if (water is not null)
            pass.Bindings["water"] = water.Read();
        Launch(pass, PushFor(_passes.Count / 2 < _waves.Length / WaveCount ? _passes.Count / 2 : 0), others);
        _passes.Add(pass);
        return pass;
    }

    // Off, until a frame needs it.
    private ComputePass Launch<T>(ComputePass pass, in T push, params ReadOnlySpan<(string Name, ComputeBinding Binding)> bindings)
        where T : unmanaged
    {
        pass.Enabled = false;
        foreach (var (binding, buffer) in bindings)
            pass.Bindings[binding] = buffer;
        pass.SetPushData(push);
        var groups = ((uint)Settings.Cells + GroupSize - 1) / GroupSize;
        pass.Dispatch(groups, groups);
        _render.AddComputePass(pass, ComputeStage.BeforeShadows);
        return pass;
    }

    /// <summary>Takes its passes out of the frame and gives the memory back. Remove passes of your own that use its buffers first.</summary>
    public void Dispose()
    {
        foreach (var pass in _passes)
            _render.RemoveComputePass(pass);
        _passes.Clear();
        if (_shiftPass is not null)
        {
            _render.RemoveComputePass(_shiftPass);
            _render.RemoveComputePass(_settlePass!);
        }

        _render.RemoveComputePass(_pressPass);
        _bodyBuffer.Dispose();
        _pressed.Dispose();
        _give.Dispose();
        _render.RemoveComputePass(_reportPass);
        _reportBuffer.Dispose();
        _tell.Dispose();
        State.Dispose();
        Wetness.Dispose();
        Bed.Dispose();
        _next.Dispose();
        _waveBuffer.Dispose();
        Shared?.Dispose();
        _share?.Dispose();
        _nextWetness?.Dispose();
        _shift?.Dispose();
        _settle?.Dispose();
        _surface.Dispose();
        _drift.Dispose();
        _flow.Dispose();
        _depth.Dispose();
        _publish.Dispose();
        _carry.Dispose();
    }
}
