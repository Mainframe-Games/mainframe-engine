using System.Numerics;
using static MainframeEngine.TerrainMaths;

namespace MainframeEngine;

/// <summary>Rolling hills: soft shapes that get smaller and smaller, from 0 to <see cref="HeightMeters"/>.</summary>
public sealed class HillShape : TerrainShape
{
    /// <summary>The width of the largest hills.</summary>
    [Export(Range = "10,8192,1")]
    public float WidthMeters { get; set; } = 400f;

    /// <summary>From the lowest ground to the highest tops.</summary>
    [Export(Range = "0,4096,1")]
    public float HeightMeters { get; set; } = 60f;

    /// <summary>How many sizes of hills lie on top of each other, each half as wide as the one before.</summary>
    [Export(Range = "1,10,1")]
    public int Octaves { get; set; } = 4;

    /// <summary>How high each size is against the one before.</summary>
    [Export(Range = "0,1,0.01")]
    public float Roughness { get; set; } = 0.42f;

    /// <inheritdoc/>
    protected override float HeightAt(float x, float z, uint seed)
    {
        var scale = 0.5f / Math.Max(WidthMeters, 1f);
        var (sum, all, share) = (0f, 0f, 1f);
        var (slopeX, slopeZ) = (0f, 0f);
        for (var octave = 0; octave < Octaves; octave++)
        {
            var n = Noise(x * scale, z * scale, seed + (uint)octave, out var nx, out var nz);
            slopeX += nx * share;
            slopeZ += nz * share;
            sum += n * share / (1f + 0.35f * (slopeX * slopeX + slopeZ * slopeZ)); // steep ground stays smooth, tops and floors get the detail
            all += share;
            share *= Roughness;
            scale *= 2f;
        }

        return HeightMeters * Smooth(-0.85f, 0.85f, sum / all * 1.3f);
    }
}

/// <summary>Mountains: ranges with sharp ridges that branch, and valleys between them, from 0 to <see cref="HeightMeters"/>.</summary>
public sealed class MountainShape : TerrainShape
{
    /// <summary>From one range to the next.</summary>
    [Export(Range = "50,16384,1")]
    public float WidthMeters { get; set; } = 1200f;

    /// <summary>From the valley floors to the highest peaks.</summary>
    [Export(Range = "0,8192,1")]
    public float HeightMeters { get; set; } = 500f;

    /// <summary>How many sizes of ridges lie on top of each other. Leave the smallest forms to <see cref="GullyErosion"/>.</summary>
    [Export(Range = "1,10,1")]
    public int Octaves { get; set; } = 5;

    /// <summary>How high each size is against the one before.</summary>
    [Export(Range = "0,1,0.01")]
    public float Roughness { get; set; } = 0.46f;

    /// <summary>How far the ranges bend, as a share of their width.</summary>
    [Export(Range = "0,1,0.01")]
    public float Bend { get; set; } = 0.22f;

    /// <summary>How much of the land is valley floor: 0 none, 1 most.</summary>
    [Export(Range = "0,1,0.01")]
    public float Valleys { get; set; } = 0.35f;

    /// <inheritdoc/>
    protected override float HeightAt(float x, float z, uint seed)
    {
        var width = Math.Max(WidthMeters, 1f);
        var bend = 0.8f / width;
        var (bendX, bendZ) = (Noise(x * bend, z * bend, seed ^ 0xA511E9B3u), Noise(x * bend, z * bend, seed ^ 0x63D83595u));
        (x, z) = (x + bendX * Bend * width, z + bendZ * Bend * width);

        var scale = 0.5f / width;
        var (sum, all, share, above) = (0f, 0f, 1f, 1f);
        for (var octave = 0; octave < Octaves; octave++)
        {
            var n = Noise(x * scale, z * scale, seed + (uint)octave);
            var round = 0.0006f * (1 + octave * octave);
            var ridge = 1f - Math.Min(MathF.Sqrt(n * n + round) * 1.25f, 1f); // the root keeps the crest from being a knife
            ridge *= ridge;
            sum += ridge * share * above;
            all += share;
            above *= Smooth(0f, 0.6f, ridge); // small ridges branch off larger ones, and leave the floors alone
            share *= Roughness;
            scale *= 2.03f; // not quite 2, so that the grids of the sizes never lie on each other
        }

        var height = sum / all;
        var floor = Valleys * 0.3f;
        height -= floor;
        height = 0.5f * (height + MathF.Sqrt(height * height + 0.0025f)) / (1f - floor); // the floors go over into the slopes
        return HeightMeters * height * (0.45f + 0.75f * height);
    }
}

/// <summary>Sand dunes across the wind: a long slope on the windward side and a steep one in the lee.</summary>
public sealed class DuneShape : TerrainShape
{
    /// <summary>From one crest to the next.</summary>
    [Export(Range = "2,2048,1")]
    public float WidthMeters { get; set; } = 140f;

    /// <summary>The height of the largest crests.</summary>
    [Export(Range = "0,512,0.5")]
    public float HeightMeters { get; set; } = 18f;

    /// <summary>Where the wind blows to: x and z of the world.</summary>
    [Export]
    public Vector2 Wind { get; set; } = new(1f, 0.3f);

    /// <summary>How much the crests wind: 0 for straight ones.</summary>
    [Export(Range = "0,2,0.01")]
    public float Winding { get; set; } = 0.9f;

    /// <inheritdoc/>
    protected override float HeightAt(float x, float z, uint seed)
    {
        var width = Math.Max(WidthMeters, 1f);
        var length = MathF.Sqrt(Wind.X * Wind.X + Wind.Y * Wind.Y);
        var (windX, windZ) = length > 1e-6f ? (Wind.X / length, Wind.Y / length) : (1f, 0f);
        var scale = 0.28f / width;
        var turns = (x * windX + z * windZ) / width + Winding * (Noise(x * scale, z * scale, seed) + 0.35f * Noise(x * scale * 2.7f, z * scale * 2.7f, seed + 1));
        var along = turns - MathF.Floor(turns);
        const float crest = 0.72f;
        var profile = along < crest ? along / crest : (1f - along) / (1f - crest);
        profile = profile * profile * (3f - 2f * profile) * 0.55f + profile * 0.45f; // round in the hollow, an edge at the crest
        var size = 0.35f + 0.65f * Smooth(-0.6f, 0.6f, Noise(x * scale * 0.7f, z * scale * 0.7f, seed + 2));
        return HeightMeters * profile * size;
    }
}

/// <summary>Canyons that wind through the land: it cuts <see cref="DepthMeters"/> down, so its height is 0 or less.</summary>
public sealed class CanyonShape : TerrainShape
{
    /// <summary>From one canyon to the next, roughly.</summary>
    [Export(Range = "50,16384,1")]
    public float SpacingMeters { get; set; } = 1400f;

    /// <summary>From rim to rim.</summary>
    [Export(Range = "4,4096,1")]
    public float WidthMeters { get; set; } = 260f;

    /// <summary>The floor's share of the width.</summary>
    [Export(Range = "0,0.9,0.01")]
    public float Floor { get; set; } = 0.22f;

    /// <summary>From the rim to the floor.</summary>
    [Export(Range = "0,2048,1")]
    public float DepthMeters { get; set; } = 160f;

    /// <inheritdoc/>
    protected override float HeightAt(float x, float z, uint seed)
    {
        // A canyon runs where a noise crosses zero. Its value over its slope is about the distance to that line.
        var scale = 0.5f / Math.Max(SpacingMeters, 1f);
        var n = Noise(x * scale, z * scale, seed, out var nx, out var nz);
        var m = Noise(x * scale * 3.1f, z * scale * 3.1f, seed + 1, out var mx, out var mz);
        n += 0.16f * m;
        nx += 0.16f * 3.1f * mx;
        nz += 0.16f * 3.1f * mz;
        var distance = MathF.Abs(n) / (MathF.Sqrt(nx * nx + nz * nz + 0.09f) * scale);
        var half = Math.Max(WidthMeters, 1f) * 0.5f * (1f + 0.45f * Noise(x * scale * 5f, z * scale * 5f, seed + 2));
        return -DepthMeters * (1f - Smooth(half * Math.Clamp(Floor, 0f, 0.9f), half, distance));
    }
}

/// <summary>Heights from a 16-bit grey PNG, for example a real place: black is 0, white <see cref="HeightMeters"/>. Beyond its edges the last height goes on.</summary>
public sealed class HeightmapShape : TerrainShape
{
    private PngGray16Image? _image;
    private string? _loaded;

    /// <summary>The PNG, as a path of the project.</summary>
    [Export]
    public string File { get; set; } = "";

    /// <summary>How many metres the longer side of the picture covers.</summary>
    [Export(Range = "1,65536,1")]
    public float SizeMeters { get; set; } = 2048f;

    /// <summary>The height of white.</summary>
    [Export(Range = "0,8192,1")]
    public float HeightMeters { get; set; } = 500f;

    /// <inheritdoc/>
    protected override void Prepare()
    {
        if (_image is not null && _loaded == File)
            return;
        if (File.Length == 0)
            throw new InvalidDataException("A HeightmapShape needs the File of its picture.");
        _image = Png.ReadGray16(AssetDatabase.Current.ToAbsolutePath(File));
        _loaded = File;
    }

    /// <inheritdoc/>
    protected override float HeightAt(float x, float z, uint seed)
    {
        var image = _image!;
        var perMeter = (Math.Max(image.Width, image.Height) - 1) / Math.Max(SizeMeters, 1f);
        var (px, pz) = (Math.Clamp(x * perMeter, 0f, image.Width - 1), Math.Clamp(z * perMeter, 0f, image.Height - 1));
        var (ix, iz) = (Math.Min((int)px, Math.Max(image.Width - 2, 0)), Math.Min((int)pz, Math.Max(image.Height - 2, 0)));
        var (u, v) = (px - ix, pz - iz);
        var (right, down) = (Math.Min(ix + 1, image.Width - 1), Math.Min(iz + 1, image.Height - 1));
        float At(int column, int row) => image.Pixels[row * image.Width + column];
        return HeightMeters / 65535f * Lerp(Lerp(At(ix, iz), At(right, iz), u), Lerp(At(ix, down), At(right, down), u), v);
    }
}
