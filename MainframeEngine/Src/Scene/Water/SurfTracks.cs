using System.Numerics;
using System.Runtime.InteropServices;

namespace MainframeEngine;

/// <summary>
/// The tracks in the sand around the camera of a <see cref="Ecs.Surf"/> (docs/worlds/surf.md#tracks): a square of heights finer than any terrain has, on the GPU, which bodies
/// press down and waves wash out. The terrain's material draws them where its layers are porous. It takes memory and time from the first body on.
/// </summary>
internal sealed class SurfTracks : IDisposable
{
    /// <summary>Along each side; a power of two that a <see cref="Ecs.WorldCell"/> is a multiple of, so that a place keeps its cell when the origin moves.</summary>
    public const int Cells = 2048;

    /// <summary>In a metre.</summary>
    public const int PerMetre = 64;

    /// <summary>The most bodies that press in a frame.</summary>
    public const int Most = 64;

    private const uint GroupSize = 8;
    private const int Snap = PerMetre; // the square moves by whole metres

    // Presser in tracks.comp.slang.
    [StructLayout(LayoutKind.Sequential)]
    internal record struct Presser(Vector2 From, float Height, float Radius, Vector2 To, float HeightTo, float Pad = 0f);

    // TracksPush in tracks.comp.slang.
    [StructLayout(LayoutKind.Sequential)]
    private record struct Push(int CornerX, int CornerZ, int BeforeX, int BeforeZ, Vector2 WaterFrom, Vector2 WaterAcross, float Elapsed, float WaterCell, int WaterCells, int Bodies);

    private readonly RenderServer _render;
    private readonly ComputeShader _kernel = new("Assets/Surf/tracks.comp.slang");
    private readonly GpuStorageBuffer<Presser> _bodyBuffer = new(Most);
    private readonly GpuStorageBuffer<float>[] _heights = [new(Cells * Cells), new(Cells * Cells)];
    private readonly ComputePass[] _passes;
    private readonly Presser[] _bodies = new Presser[Most];
    private int _count;
    private int _turn;
    private (int X, int Z) _corner; // in cells of the whole world
    private (int X, int Z)? _before; // of the last frame
    private Vector2 _origin; // the corner in the world of the frame

    /// <param name="render">Runs the pass.</param>
    /// <param name="water">Washes them out.</param>
    public SurfTracks(RenderServer render, SurfWater water)
    {
        _render = render;
        var flat = new float[Cells * Cells];
        foreach (var heights in _heights)
            heights.SetData(flat);
        _bodyBuffer.SetData(_bodies);
        _passes = [Pass(0), Pass(1)];

        ComputePass Pass(int from)
        {
            var pass = new ComputePass("Surf tracks")
            {
                Kernel = _kernel,
                Bindings =
                {
                    ["bodies"] = _bodyBuffer.Read(), ["water"] = water.State.Read(), ["wetness"] = water.Wetness.Read(),
                    ["tracks"] = _heights[from].Read(), ["next"] = _heights[1 - from].ReadWrite(),
                },
                Enabled = false,
            };
            pass.SetPushData(default(Push));
            pass.Dispatch(Cells / GroupSize, Cells / GroupSize);
            render.AddComputePass(pass, ComputeStage.BeforeShadows);
            return pass;
        }
    }

    /// <summary>The two that <see cref="Heights"/> changes between.</summary>
    public GpuStorageBuffer[] Buffers => _heights;

    /// <summary>The heights that the frame writes, in metres above the ground of the terrain.</summary>
    public GpuStorageBuffer<float> Heights => _heights[1 - _turn];

    /// <summary>The index of a place in <see cref="Heights"/>.</summary>
    /// <param name="x">In the world.</param>
    /// <param name="z">In the world.</param>
    public static int IndexOf(float x, float z) =>
        ((int)MathF.Floor(z * PerMetre) & (Cells - 1)) * Cells + ((int)MathF.Floor(x * PerMetre) & (Cells - 1));

    /// <summary>Puts the square around the camera for the next frame. Before <see cref="Press"/>.</summary>
    /// <param name="eye">In the world.</param>
    /// <param name="origin">The cell that the world is measured from.</param>
    public void Follow(Vector3 eye, Ecs.WorldCell origin)
    {
        const int Half = Cells / 2;
        const int PerCell = (int)Ecs.WorldCell.Size * PerMetre;
        var (x, z) = ((int)MathF.Round(eye.X) * Snap - Half, (int)MathF.Round(eye.Z) * Snap - Half);
        _origin = new Vector2(x, z) / PerMetre;
        _corner = (x + origin.X * PerCell, z + origin.Z * PerCell);
    }

    /// <summary>Has a round body press the sand in the next frame. More than <see cref="Most"/>, and what lies outside the square, are left out.</summary>
    /// <param name="from">The middle of one end, x and z in the world, and y above the ground there.</param>
    /// <param name="to">Of the other.</param>
    /// <param name="radius">In metres.</param>
    public void Press(Vector3 from, Vector3 to, float radius)
    {
        const float Side = (float)Cells / PerMetre;
        var (a, b) = (new Vector2(from.X, from.Z) - _origin, new Vector2(to.X, to.Z) - _origin);
        var (low, high) = (Vector2.Min(a, b) - new Vector2(radius), Vector2.Max(a, b) + new Vector2(radius));
        if (_count == Most || MathF.Min(from.Y, to.Y) >= radius || high.X < 0f || high.Y < 0f || low.X > Side || low.Y > Side)
            return;
        _bodies[_count++] = new Presser(a, from.Y, radius, b, to.Y);
    }

    /// <summary>Once a frame.</summary>
    /// <param name="delta">Seconds.</param>
    /// <param name="water">Null while it rests: then nothing washes them out.</param>
    /// <param name="middle">Of the water, x and z in the world.</param>
    /// <param name="across">Its x axis.</param>
    public void Advance(float delta, SurfWater? water, Vector2 middle, Vector2 across)
    {
        var from = _origin - middle;
        var before = _before ?? _corner;
        _before = _corner;
        _bodyBuffer.SetData(_bodies);
        _passes[_turn].Enabled = false;
        _turn = 1 - _turn;
        _passes[_turn].SetPushData(new Push(_corner.X, _corner.Z, before.X, before.Z,
            new Vector2(Vector2.Dot(from, across), Vector2.Dot(from, new Vector2(-across.Y, across.X))), across,
            delta, water?.CellSize ?? 1f, water?.Settings.Cells ?? 0, _count));
        _passes[_turn].Enabled = true;
        _count = 0;
    }

    /// <summary>For Terrain/TerrainSplat.vk.frag.slang: the cell at the render origin, counted from the corner of the square, and the corner's place in the buffer, in metres along x and rows of metres along z, plus 1; below 0 when <see cref="Heights"/> is the second.</summary>
    /// <param name="renderOrigin">In the world.</param>
    public Vector3 Place(Vector3 renderOrigin)
    {
        var at = (new Vector2(renderOrigin.X, renderOrigin.Z) - _origin) * PerMetre;
        var (x, z) = ((_corner.X & (Cells - 1)) / Snap, (_corner.Z & (Cells - 1)) / Snap);
        return new Vector3(at, (1 + x + z * (Cells / Snap)) * (_turn == 0 ? -1 : 1));
    }

    public void Dispose()
    {
        foreach (var pass in _passes)
            _render.RemoveComputePass(pass);
        foreach (var heights in _heights)
            heights.Dispose();
        _bodyBuffer.Dispose();
        _kernel.Dispose();
    }
}
