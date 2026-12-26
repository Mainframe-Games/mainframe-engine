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
    private record struct Push(int Cells, float CellSize, float Step, float Manning, float SeaBand, float SeaDepth, float FoamLife, float Soaking, SurfWaves.Waves Waves, float Elapsed, float DryTime, Vector2 Pad = default);

    private readonly RenderServer _render;
    private readonly float _seaDepth;
    private readonly GpuStorageBuffer<Vector4> _next;
    private readonly ComputeTexture _surface;
    private readonly ComputeTexture _drift;
    private readonly ComputeShader _flow = new("Assets/Surf/flow.comp.slang");
    private readonly ComputeShader _depth = new("Assets/Surf/depth.comp.slang");
    private readonly ComputeShader _publish = new("Assets/Surf/publish.comp.slang");
    private readonly ComputeShader _carry = new("Assets/Surf/drift.comp.slang");
    private readonly List<ComputePass> _passes = [];
    private readonly ComputePass _publishPass;
    private StepClock _clock;
    private int _enabled;

    /// <param name="render">Runs the passes. It needs the Vulkan renderer.</param>
    /// <param name="settings">Size and waves.</param>
    /// <param name="ground">The height of the ground in the middle of each cell, row by row from -Z, in metres above the still sea.</param>
    /// <param name="depths">The water at the start in the same order, in metres; empty for a still sea.</param>
    public SurfWater(RenderServer render, in SurfSettings settings, ReadOnlySpan<float> ground, ReadOnlySpan<float> depths = default)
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
        Settings = settings;
        StepSeconds = 1f / (60 * settings.StepsPerTick);
        var most = settings.StepsPerTick * settings.LongestFrame;
        _clock = new StepClock(StepSeconds, most);
        _seaDepth = MathF.Max(-ground[cells / 2 * cells], LeastSeaDepth);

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

        for (var i = 0; i < most; i++)
        {
            Add("Surf flow", _flow, State, ("bed", Bed.Read()), ("next", _next.ReadWrite()));
            Add("Surf depth", _depth, _next, ("bed", Bed.Read()), ("next", State.ReadWrite()));
        }

        _publishPass = Add("Surf publish", _publish, State, ("bed", Bed.Read()), ("surface", _surface.ReadWrite()), ("wetness", Wetness.ReadWrite()));
        _publishPass.Enabled = true;
        Add("Surf drift", _carry, State, ("wetness", Wetness.Read()), ("drift", _drift.ReadWrite())).Enabled = true;

        Material = new ShaderMaterial { Shader = ResourceLoader.Load<Shader>("Assets/Surf/surf.slang") };
        Material.SetShaderParameter("surface", Surface);
        Material.SetShaderParameter("drift", Drift);
        Material.SetShaderParameter("patchSize", settings.Size);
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
    }

    /// <summary>Has the next frame take the steps that are due after <paramref name="delta"/> seconds. Once a frame.</summary>
    public void Advance(float delta)
    {
        var due = _clock.Take(delta);
        for (var i = Math.Min(due, _enabled) * 2; i < Math.Max(due, _enabled) * 2; i++)
            _passes[i].Enabled = i < due * 2;
        _enabled = due;
        if (Settings.WaveHeight > 0f)
            SendWaves(due);
        Steps += due;
        Elapsed = due * StepSeconds;
        _publishPass.SetPushData(PushAt(Steps, Elapsed));
    }

    // To the kernels for each step of the frame, and to the shader of the open sea for the last one.
    private void SendWaves(int steps)
    {
        for (var i = 0; i < steps; i++)
            _passes[i * 2 + 1].SetPushData(PushAt(Steps + i + 1));
        var push = PushAt(Steps + steps);
        for (var i = 0; i < SurfWaves.Count; i++)
            _render.SetGlobalShaderParameter(s_waveNames[i], push.Waves[i]);
        _render.SetGlobalShaderParameter("surf_depth", push.SeaDepth);
    }

    private Push PushAt(long step, float elapsed = 0f)
    {
        var (band, depth) = Settings.WaveHeight > 0f ? (SeaBand, _seaDepth) : (0f, 1f);
        return new Push(Settings.Cells, CellSize, StepSeconds, Settings.Roughness, band, depth, FoamLife, band > 0f ? Soaking : 0f,
            SurfWaves.At(Settings.WaveHeight, depth, step * (double)StepSeconds), elapsed, Settings.DryTime);
    }

    private ComputePass Add(string name, ComputeShader kernel, GpuStorageBuffer<Vector4> water, params ReadOnlySpan<(string Name, ComputeBinding Binding)> others)
    {
        var pass = new ComputePass(name) { Kernel = kernel, Bindings = { ["water"] = water.Read() }, Enabled = false };
        foreach (var (other, binding) in others)
            pass.Bindings[other] = binding;
        pass.SetPushData(PushAt(0));
        var groups = ((uint)Settings.Cells + GroupSize - 1) / GroupSize;
        pass.Dispatch(groups, groups);
        _render.AddComputePass(pass, ComputeStage.BeforeShadows);
        _passes.Add(pass);
        return pass;
    }

    /// <summary>Takes its passes out of the frame and gives the memory back. Remove passes of your own that use its buffers first.</summary>
    public void Dispose()
    {
        foreach (var pass in _passes)
            _render.RemoveComputePass(pass);
        _passes.Clear();
        State.Dispose();
        Wetness.Dispose();
        Bed.Dispose();
        _next.Dispose();
        _surface.Dispose();
        _drift.Dispose();
        _flow.Dispose();
        _depth.Dispose();
        _publish.Dispose();
        _carry.Dispose();
    }
}
