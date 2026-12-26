using System.Numerics;
using System.Runtime.InteropServices;
using MainframeEngine;
using MainframeEngine.Ecs;

namespace Beach;

using Color = System.Drawing.Color;

/// <summary>A square of simulated water. The entity called "water" of a scene has one.</summary>
[Component]
public struct WaterPatch()
{
    [Export] public Shore Shore;

    /// <summary>Metres along each side.</summary>
    [Export] public float Size = 64f;

    /// <summary>Cells along each side.</summary>
    [Export] public int Cells = 512;

    /// <summary>Steps in a 60th of a second. The smaller the cells, the more it takes: 4 for 12.5 cm, 2 for 25 cm.</summary>
    [Export] public int StepsPerTick = 4;

    /// <summary>Manning's roughness of the bed, s/m^(1/3): 0.02 for sand, 0 for none.</summary>
    [Export] public float Roughness = 0.02f;

    /// <summary>Metres the highest waves from the sea stand above it when still; 0 for a closed basin.</summary>
    [Export] public float WaveHeight;

    /// <summary>Seconds until sand that a wave has reached is dry again.</summary>
    [Export] public float DryTime = 45f;

    /// <summary>Puts drift logs and coconuts into the water of <see cref="Shore.Beach"/>.</summary>
    [Export] public bool Flotsam;

    /// <summary>How many times faster than in nature the waves carry sand; 0 leaves the bed as it is. Needs <see cref="Flotsam"/>.</summary>
    [Export] public float SandTransport;

    /// <summary>How many times faster than the clock the scene runs.</summary>
    [Export] public int Speed = 1;

    /// <summary>Reads the water back and checks it (<see cref="WaterTrial"/>). For the scenarios.</summary>
    [Export] public bool Trial;
}

/// <summary>
/// The water of a <see cref="WaterPatch"/>: its buffers, the passes that step it and publish its surface, and the meshes that
/// show it. Every step is two passes, and there are as many as the longest frame may take, of which <see cref="Advance"/>
/// turns on those that are due.
/// </summary>
public sealed class Water : IServer
{
    private const float SeaBand = 9f;
    private const float FoamLife = 3.5f;
    private const float Soaking = 0.002f;
    private const int GroupSize = 8;
    private const int MostMeshCells = 256;

    // A frame of twice the usual length still keeps up.
    private const int LongestFrame = 2;

    private static readonly string[] s_waveNames = [.. Enumerable.Range(0, Sea.Count).Select(static i => $"sea_wave{i}")];

    [StructLayout(LayoutKind.Sequential)]
    private record struct Push(int Cells, float CellSize, float Step, float Manning, float SeaBand, float SeaDepth, float FoamLife, float Soaking, Sea.Waves Waves,
        float Elapsed, float DryTime, int Bodies, float Pad = 0f);

    private readonly RenderServer _render;
    private readonly GpuStorageBuffer<Vector4> _next;
    private readonly GpuStorageBuffer<float> _bedBuffer;
    private readonly FloatingWater? _floating;
    private readonly Sand? _sand;
    private readonly Stroll _stroll = new();
    private readonly ComputeTexture _surface;
    private readonly ComputeTexture _drift;
    private readonly ComputeShader _flow = new("Assets/Shaders/water_flow.comp.slang");
    private readonly ComputeShader _depth = new("Assets/Shaders/water_depth.comp.slang");
    private readonly ComputeShader _publish = new("Assets/Shaders/water_publish.comp.slang");
    private readonly List<ComputePass> _passes = [];
    private readonly WaterTrial? _trial;
    private readonly FlotsamTrial? _flotsamTrial;
    private readonly SandTrial? _sandTrial;
    private readonly ComputePass _publishPass;
    private StepClock _clock;
    private int _enabled;

    public Water(World world, in WaterPatch patch, RenderServer render)
    {
        _render = render;
        Patch = patch;
        StepSeconds = 1f / (60 * patch.StepsPerTick);
        var most = patch.StepsPerTick * patch.Speed * LongestFrame;
        _clock = new StepClock(StepSeconds, most);

        var (count, cells) = (patch.Cells * patch.Cells, patch.Cells);
        Bed = new float[count];
        Start = new Vector4[count];
        for (var z = 0; z < cells; z++)
            for (var x = 0; x < cells; x++)
            {
                var (px, pz) = (Place(x), Place(z));
                var bed = Bed[z * cells + x] = Shores.Bed(patch.Shore, patch.Size, px, pz);
                Start[z * cells + x].X = MathF.Max(0f, Shores.Level(patch.Shore, patch.Size, px, pz) - bed);
            }

        State = new GpuStorageBuffer<Vector4>(count);
        _next = new GpuStorageBuffer<Vector4>(count);
        _bedBuffer = new GpuStorageBuffer<float>(count);
        _surface = new ComputeTexture(cells, cells);
        _drift = new ComputeTexture(cells, cells);
        State.SetData(Start);
        _bedBuffer.SetData(Bed);

        Wetness = new GpuStorageBuffer<float>(count);
        Wetness.SetData(new float[count]);
        if (patch.Flotsam)
        {
            _floating = new FloatingWater(cells, Groups, Flotsam.Count, State, _bedBuffer);
            _floating.SetPushData(PushAt(0));
            _render.AddComputePass(_floating.Bodies, ComputeStage.BeforeShadows);
        }

        for (var i = 0; i < most; i++)
        {
            _render.AddComputePass(Add("Water flow", _flow, State, ("next", _next.ReadWrite())), ComputeStage.BeforeShadows);
            _render.AddComputePass(Add("Water depth", _depth, _next, ("next", State.ReadWrite())), ComputeStage.BeforeShadows);
        }

        var publish = Add("Water publish", _publish, State, ("surface", _surface.ReadWrite()));
        publish.Bindings["drift"] = _drift.ReadWrite();
        publish.Bindings["wetness"] = Wetness.ReadWrite();
        _render.AddComputePass(publish, ComputeStage.BeforeShadows);
        publish.Enabled = true;
        _publishPass = publish;
        if (_floating is not null)
        {
            _render.AddComputePass(_floating.Probe, ComputeStage.BeforeShadows);
            if (patch.SandTransport > 0f)
            {
                _sand = new Sand(patch, SeaBand, Bed, State, _bedBuffer, Wetness, _floating.BodyBuffer);
                _sand.AddTo(_render);
            }
        }

        if (patch.Trial)
            _trial = new WaterTrial(this);
        if (patch.Trial && patch.Flotsam)
            _flotsamTrial = new FlotsamTrial(Flotsam.Count);
        if (patch.Trial && _sand is not null)
            _sandTrial = new SandTrial(this, _sand);
        Show(world);
        if (patch.Flotsam)
            Flotsam.Spawn(world, patch.Size);
    }

    public WaterPatch Patch { get; }

    public float CellSize => Patch.Size / Patch.Cells;

    /// <summary>The length of a step.</summary>
    public float StepSeconds { get; }

    /// <summary>Steps taken so far.</summary>
    public long Steps { get; private set; }

    /// <summary>Height of the sand by cell as it is now.</summary>
    internal GpuStorageBuffer<float> BedNow => _bedBuffer;

    /// <summary>Height of the sand by cell at the start.</summary>
    internal float[] Bed { get; }

    /// <summary>The water at the start, as <see cref="State"/> holds it.</summary>
    internal Vector4[] Start { get; }

    /// <summary>By cell: depth, speed towards x + 1, speed towards z + 1, foam (shallow_water.slang).</summary>
    internal GpuStorageBuffer<Vector4> State { get; }

    /// <summary>By cell: 1 under water, then falling to 0 within <see cref="WaterPatch.DryTime"/>.</summary>
    internal GpuStorageBuffer<float> Wetness { get; }

    /// <summary>The water at the points of a floating body, as of some frames ago (water_probe.comp).</summary>
    public ReadOnlySpan<Vector4> Probes(int body) => _floating!.Probes(body);

    /// <summary>Tells the water where a floating body is and how it moves.</summary>
    public void Place(in Floater floater, in LocalTransform place, in BodyVelocity3D velocity, float delta)
    {
        _floating!.Place(floater, place, velocity);
        _flotsamTrial?.Follow(floater, place, Probes(floater.Index), delta);
    }

    /// <summary>Metres from the middle of the patch to the middle of the cells with index <paramref name="cell"/>.</summary>
    internal float Place(int cell) => (cell + 0.5f) * CellSize - Patch.Size / 2f;

    /// <summary>Has the next frame take the steps that are due after <paramref name="delta"/> seconds.</summary>
    public void Advance(float delta)
    {
        var due = _clock.Take(delta);
        for (var i = Math.Min(due, _enabled) * 2; i < Math.Max(due, _enabled) * 2; i++)
            _passes[i].Enabled = i < due * 2;
        _enabled = due;
        if (Patch.WaveHeight > 0f)
            SendWaves(due);
        Steps += due;
        var push = PushAt(Steps, due * StepSeconds);
        _publishPass.SetPushData(push);
        if (_floating is not null)
        {
            _stroll.Advance(due * StepSeconds, _floating.Feet);
            _floating.Exchange(push);
        }

        _sand?.Advance(due * StepSeconds);
        _trial?.Watch();
        _sandTrial?.Watch(_stroll, Steps * StepSeconds);
        _flotsamTrial?.Report(Steps * StepSeconds);
    }

    private uint Groups => (uint)((Patch.Cells + GroupSize - 1) / GroupSize);

    private ComputePass Add(string name, ComputeShader kernel, GpuStorageBuffer<Vector4> water, (string Name, ComputeBinding Binding) output)
    {
        var pass = new ComputePass(name)
        {
            Kernel = kernel,
            Bindings = { ["water"] = water.Read(), ["bed"] = _bedBuffer.Read(), [output.Name] = output.Binding },
            Enabled = false,
        };
        pass.SetPushData(PushAt(0));
        pass.Dispatch(Groups, Groups);
        _passes.Add(pass);
        return pass;
    }

    // To the kernels for each step of the frame, and to the shader of the open sea for the last one.
    private void SendWaves(int steps)
    {
        for (var i = 0; i < steps; i++)
            _passes[i * 2 + 1].SetPushData(PushAt(Steps + i + 1));
        var push = PushAt(Steps + steps);
        for (var i = 0; i < Sea.Count; i++)
            _render.SetGlobalShaderParameter(s_waveNames[i], push.Waves[i]);
        _render.SetGlobalShaderParameter("sea_depth", push.SeaDepth);
    }

    private Push PushAt(long step, float elapsed = 0f)
    {
        var (band, depth) = Patch.WaveHeight > 0f ? (SeaBand, -Shores.Bed(Patch.Shore, Patch.Size, -Patch.Size / 2f, 0f)) : (0f, 1f);
        return new Push(Patch.Cells, CellSize, StepSeconds, Patch.Roughness, band, depth, FoamLife, band > 0f ? Soaking : 0f, Sea.At(Patch.WaveHeight, depth, step * (double)StepSeconds), elapsed, Patch.DryTime,
            Patch.Flotsam ? Flotsam.Count : 0);
    }

    private void Show(World world)
    {
        // A trial is about numbers; the full look would only make it slow on a software renderer.
        if (Patch.Shore == Shore.Beach && !Patch.Trial)
        {
            BeachView.Spawn(world, Patch.Size, Patch.Cells, _surface.Texture, _drift.Texture, _sand);
            return;
        }

        var sand = new StandardMaterial3D { AlbedoColor = Color.FromArgb(188, 176, 150), Roughness = 0.9f };
        world.Spawn(new LocalTransform(), new MeshInstance(ResourceHandle.Of<Mesh>(Sand()), ResourceHandle.Of<Material>(sand)));

        var material = new ShaderMaterial { Shader = ResourceLoader.Load<Shader>("Assets/Shaders/sea.slang") };
        material.SetShaderParameter("surface", _surface.Texture);
        material.SetShaderParameter("drift", _drift.Texture);
        var split = Math.Min(Patch.Cells, MostMeshCells) - 1;
        var sheet = new PlaneMesh { Size = new Vector2(Patch.Size), SubdivideWidth = split, SubdivideDepth = split };
        world.Spawn(new LocalTransform(), new MeshInstance(ResourceHandle.Of<Mesh>(sheet), ResourceHandle.Of<Material>(material)) { CastsShadows = false });
    }

    private ArrayMesh Sand()
    {
        var quads = Math.Min(Patch.Cells, MostMeshCells);
        var side = quads + 1;
        var positions = new Vector3[side * side];
        var normals = new Vector3[side * side];
        var uvs = new Vector2[side * side];
        for (var j = 0; j < side; j++)
            for (var i = 0; i < side; i++)
            {
                var uv = new Vector2(i, j) / quads;
                var place = (uv - new Vector2(0.5f)) * Patch.Size;
                positions[j * side + i] = new Vector3(place.X, BedAt(place.X, place.Y), place.Y);
                var slopeX = BedAt(place.X + CellSize, place.Y) - BedAt(place.X - CellSize, place.Y);
                var slopeZ = BedAt(place.X, place.Y + CellSize) - BedAt(place.X, place.Y - CellSize);
                normals[j * side + i] = Vector3.Normalize(new Vector3(-slopeX, 2f * CellSize, -slopeZ));
                uvs[j * side + i] = uv;
            }

        var indices = new int[quads * quads * 6];
        var next = 0;
        for (var j = 0; j < quads; j++)
            for (var i = 0; i < quads; i++)
            {
                var corner = j * side + i;
                foreach (var offset in (ReadOnlySpan<int>)[0, side, 1, 1, side, side + 1])
                    indices[next++] = corner + offset;
            }

        var mesh = new ArrayMesh();
        mesh.AddSurface(new MeshSurface(positions, normals, uvs, indices));
        return mesh;
    }

    private float BedAt(float x, float z) => Shores.Bed(Patch.Shore, Patch.Size, x, z);

    public void Dispose()
    {
        foreach (var pass in _passes)
            _render.RemoveComputePass(pass);
        _sand?.RemoveFrom(_render);
        _floating?.RemoveFrom(_render);
        State.Dispose();
        Wetness.Dispose();
        _next.Dispose();
        _bedBuffer.Dispose();
        _surface.Dispose();
        _drift.Dispose();
        _flow.Dispose();
        _depth.Dispose();
        _publish.Dispose();
    }
}

public static partial class WaterSystems
{
    [System]
    [With(typeof(WaterPatch))]
    private static void Advance(ResMut<Water> water, Res<ScheduleTime> time) => water.Value.Advance(time.Value.Delta);
}
