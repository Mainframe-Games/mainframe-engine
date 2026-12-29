using System.Numerics;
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
/// The water of a <see cref="WaterPatch"/>: the engine's <see cref="SurfWater"/> on a <see cref="Shore"/>, what floats in it, the sand it moves, and the
/// meshes that show it.
/// </summary>
public sealed class Water : IServer
{
    private const int GroupSize = 8;
    private const int MostMeshCells = 256;

    // A frame of twice the usual length still keeps up.
    private const int LongestFrame = 2;

    private readonly RenderServer _render;
    private readonly SurfWater _surf;
    private readonly FloatingWater? _floating;
    private readonly Sand? _sand;
    private readonly Stroll _stroll = new();
    private readonly WaterTrial? _trial;
    private readonly FlotsamTrial? _flotsamTrial;
    private readonly SandTrial? _sandTrial;

    public Water(World world, in WaterPatch patch, RenderServer render)
    {
        _render = render;
        Patch = patch;
        var (count, cells) = (patch.Cells * patch.Cells, patch.Cells);
        Bed = new float[count];
        Start = new float[count];
        for (var z = 0; z < cells; z++)
            for (var x = 0; x < cells; x++)
            {
                var (px, pz) = (Place(x), Place(z));
                var bed = Bed[z * cells + x] = Shores.Bed(patch.Shore, patch.Size, px, pz);
                Start[z * cells + x] = MathF.Max(0f, Shores.Level(patch.Shore, patch.Size, px, pz) - bed);
            }

        var settings = new SurfSettings
        {
            Size = patch.Size,
            Cells = cells,
            StepsPerTick = patch.StepsPerTick,
            LongestFrame = LongestFrame * patch.Speed,
            Roughness = patch.Roughness,
            WaveHeight = patch.WaveHeight,
            DryTime = patch.DryTime,
        };
        _surf = new SurfWater(render, settings, Bed, Start);
        if (patch.Flotsam)
        {
            var groups = (uint)((cells + GroupSize - 1) / GroupSize);
            _floating = new FloatingWater(cells, _surf.CellSize, groups, Flotsam.Count, State, BedNow);
            _surf.AddBeforeSteps(_floating.Bodies);
            _render.AddComputePass(_floating.Probe, ComputeStage.BeforeShadows);
            if (patch.SandTransport > 0f)
            {
                _sand = new Sand(patch, SurfWater.SeaBand, Bed, State, BedNow, Wetness, _floating.BodyBuffer);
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
    public float StepSeconds => _surf.StepSeconds;

    /// <summary>Steps taken so far.</summary>
    public long Steps => _surf.Steps;

    /// <summary>Height of the sand by cell as it is now.</summary>
    internal GpuStorageBuffer<float> BedNow => _surf.Bed;

    /// <summary>Height of the sand by cell at the start.</summary>
    internal float[] Bed { get; }

    /// <summary>Depth of the water by cell at the start.</summary>
    internal float[] Start { get; }

    /// <summary>By cell: depth, speed towards x + 1, speed towards z + 1, foam.</summary>
    internal GpuStorageBuffer<Vector4> State => _surf.State;

    /// <summary>By cell: 1 under water, then falling to 0 within <see cref="WaterPatch.DryTime"/>.</summary>
    internal GpuStorageBuffer<float> Wetness => _surf.Wetness;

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
        _surf.Advance(delta);
        if (_floating is not null)
        {
            _stroll.Advance(_surf.Elapsed, _floating.Feet);
            _floating.Exchange(_surf.Elapsed);
        }

        _sand?.Advance(_surf.Elapsed);
        _trial?.Watch();
        _sandTrial?.Watch(_stroll, Steps * StepSeconds);
        _flotsamTrial?.Report(Steps * StepSeconds);
    }

    private void Show(World world)
    {
        // A trial is about numbers; the full look would only make it slow on a software renderer.
        if (Patch.Shore == Shore.Beach && !Patch.Trial)
        {
            BeachView.Spawn(world, _surf, _sand);
            return;
        }

        var sand = new StandardMaterial3D { AlbedoColor = Color.FromArgb(188, 176, 150), Roughness = 0.9f };
        world.Spawn(new LocalTransform(), new MeshInstance(ResourceHandle.Of<Mesh>(Sand()), ResourceHandle.Of<Material>(sand)));

        var material = new ShaderMaterial { Shader = ResourceLoader.Load<Shader>("Assets/Shaders/sea.slang") };
        material.SetShaderParameter("surface", _surf.Surface);
        material.SetShaderParameter("drift", _surf.Drift);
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
        _sand?.RemoveFrom(_render);
        _floating?.RemoveFrom(_render);
        _surf.Dispose();
    }
}

public static partial class WaterSystems
{
    [System]
    [With(typeof(WaterPatch))]
    private static void Advance(ResMut<Water> water, Res<ScheduleTime> time) => water.Value.Advance((float)time.Value.Delta);
}
