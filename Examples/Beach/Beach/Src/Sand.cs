using System.Numerics;
using System.Runtime.InteropServices;
using MainframeEngine;

namespace Beach;

/// <summary>
/// The sand that moves: the bed under the water, which the waves carry and which slides where it is too steep, and a finer layer of tracks
/// on the piece of the beach where one walks (sand.slang).
/// </summary>
internal sealed class Sand : IDisposable
{
    /// <summary>Where the tracks are: x and z of the corner, and metres along each side.</summary>
    public static readonly Vector3 TracksPlace = new(0f, -20f, 32f);

    /// <summary>Metres of loose sand on firm ground.</summary>
    private const float Loose = 0.4f;

    private const int TrackCells = 1024;

    /// <summary>Metres of a cell of the tracks.</summary>
    public const float TrackSize = 32f / TrackCells;

    private const uint GroupSize = 8;

    [StructLayout(LayoutKind.Sequential)]
    private record struct Push(int Cells, float CellSize, float Elapsed, float Transport, Vector2 TracksCorner, float TrackSize, int Tracks, int Pressers, float SeaBand);

    private readonly WaterPatch _patch;
    private readonly float _seaBand;
    private readonly int _pressers;
    private readonly GpuStorageBuffer<Vector2> _ground;
    private readonly GpuStorageBuffer<float> _next;
    private readonly GpuStorageBuffer<float>[] _tracks;
    private readonly ComputeTexture _shape;
    private readonly ComputeTexture _relief = new(TrackCells, TrackCells);
    private readonly ComputeShader _bedKernel = new("Assets/Shaders/sand_bed.comp.slang");
    private readonly ComputeShader _tracksKernel = new("Assets/Shaders/sand_tracks.comp.slang");
    private readonly ComputePass[] _bedPasses;
    private readonly ComputePass[] _trackPasses;
    private int _turn;

    public Sand(in WaterPatch patch, float seaBand, float[] bed, GpuStorageBuffer<Vector4> water, GpuStorageBuffer<float> bedBuffer, GpuStorageBuffer<float> wetness, GpuStorageBuffer<Floating.Body> bodies)
    {
        (_patch, _seaBand, _pressers) = (patch, seaBand, bodies.Count);
        var cells = patch.Cells;
        var ground = new Vector2[bed.Length];
        for (var z = 0; z < cells; z++)
            for (var x = 0; x < cells; x++)
            {
                var place = (new Vector2(x, z) + new Vector2(0.5f)) * patch.Size / cells - new Vector2(patch.Size / 2f);
                var height = bed[z * cells + x];
                ground[z * cells + x] = new Vector2(height, Shores.IsRock(place.X, place.Y) ? height : height - Loose);
            }

        _ground = new GpuStorageBuffer<Vector2>(ground.Length);
        _ground.SetData(ground);
        _next = new GpuStorageBuffer<float>(bed.Length);
        _shape = new ComputeTexture(cells, cells);
        Tracks = new GpuStorageBuffer<float>(TrackCells * TrackCells);
        _tracks = [Tracks, new GpuStorageBuffer<float>(TrackCells * TrackCells)];
        foreach (var tracks in _tracks)
            tracks.SetData(new float[tracks.Count]);

        _bedPasses = [BedPass(bedBuffer, _next), BedPass(_next, bedBuffer)];
        _trackPasses = [TrackPass(0), TrackPass(1)];

        ComputePass BedPass(GpuStorageBuffer<float> from, GpuStorageBuffer<float> to)
        {
            var pass = new ComputePass("Sand bed")
            {
                Kernel = _bedKernel,
                Bindings = { ["water"] = water.Read(), ["ground"] = _ground.Read(), ["bed"] = from.Read(), ["next"] = to.ReadWrite(), ["shape"] = _shape.ReadWrite() },
            };
            pass.Dispatch(((uint)cells + GroupSize - 1) / GroupSize, ((uint)cells + GroupSize - 1) / GroupSize);
            pass.SetPushData(PushAt(0f));
            return pass;
        }

        ComputePass TrackPass(int from)
        {
            var pass = new ComputePass("Sand tracks")
            {
                Kernel = _tracksKernel,
                Bindings =
                {
                    ["bodies"] = bodies.Read(), ["water"] = water.Read(), ["bed"] = bedBuffer.Read(), ["wetness"] = wetness.Read(),
                    ["tracks"] = _tracks[from].Read(), ["next"] = _tracks[1 - from].ReadWrite(), ["relief"] = _relief.ReadWrite(),
                },
                Enabled = from == 0,
            };
            pass.Dispatch(TrackCells / GroupSize, TrackCells / GroupSize);
            pass.SetPushData(PushAt(0f));
            return pass;
        }
    }

    /// <summary>The height of the tracks by cell; every other frame the newest.</summary>
    public GpuStorageBuffer<float> Tracks { get; }

    /// <summary>Which of the cells of <see cref="Tracks"/> a place is in; -1 outside.</summary>
    public static int TrackCell(float x, float z)
    {
        var (column, row) = ((x - TracksPlace.X) / TracksPlace.Z * TrackCells, (z - TracksPlace.Y) / TracksPlace.Z * TrackCells);
        return column is >= 0 and < TrackCells && row is >= 0 and < TrackCells ? (int)row * TrackCells + (int)column : -1;
    }

    public void AddTo(RenderServer render)
    {
        foreach (var pass in _bedPasses.Concat(_trackPasses))
            render.AddComputePass(pass, ComputeStage.BeforeShadows);
    }

    /// <summary>Gives the textures to the shader of the ground.</summary>
    public void Show(ShaderMaterial ground)
    {
        ground.SetShaderParameter("shape", _shape.Texture);
        ground.SetShaderParameter("relief", _relief.Texture);
        ground.SetShaderParameter("tracks", new Vector4(TracksPlace, 1f));
    }

    /// <summary>Once a frame.</summary>
    public void Advance(float elapsed)
    {
        var push = PushAt(elapsed);
        foreach (var pass in _bedPasses)
            pass.SetPushData(push);
        _trackPasses[_turn].Enabled = false;
        _turn = 1 - _turn;
        _trackPasses[_turn].Enabled = true;
        _trackPasses[_turn].SetPushData(push);
    }

    private Push PushAt(float elapsed) => new(_patch.Cells, _patch.Size / _patch.Cells, elapsed, _patch.SandTransport,
        new Vector2(TracksPlace.X, TracksPlace.Y), TracksPlace.Z / TrackCells, TrackCells, _pressers, _seaBand);

    public void RemoveFrom(RenderServer render)
    {
        foreach (var pass in _bedPasses.Concat(_trackPasses))
            render.RemoveComputePass(pass);
        Dispose();
    }

    public void Dispose()
    {
        _ground.Dispose();
        _next.Dispose();
        foreach (var tracks in _tracks)
            tracks.Dispose();
        _shape.Dispose();
        _relief.Dispose();
        _bedKernel.Dispose();
        _tracksKernel.Dispose();
    }
}
