using System.Numerics;

namespace MainframeEngine.Cli.TerrainPreview;

using Color = System.Drawing.Color;

/// <summary>
/// What the ground of a preview looks like: grass, earth, rock, scree and snow (or sand and red rock) by slope, height and curvature. Only the picture has it: the
/// file of the terrain is never painted.
/// </summary>
internal sealed class PreviewGround
{
    public const int Grass = 0, Earth = 1, Rock = 2, Snow = 3, Sand = 4, Count = 5;

    private const int TextureSize = 256;
    private readonly TerrainData _data;
    private readonly int _side;
    private readonly float _snowLine;
    private readonly bool _desert;
    private readonly Color[] _tints;

    public PreviewGround(TerrainData data, TerrainRecipe? recipe)
    {
        _data = data;
        _side = data.VerticesPerSide;
        var (lowest, highest) = data.BedRange;
        Sea = lowest < -4f && recipe?.Steps.Any(static s => s is IslandShape) != false;
        _snowLine = highest > 500f ? highest * 0.55f : float.PositiveInfinity;
        var dunes = recipe?.Steps.Any(static s => s is DuneShape) == true;
        var canyon = recipe?.Steps.Any(static s => s is CanyonShape) == true;
        _desert = dunes || canyon;
        _tints = dunes ? [Rgb(214, 178, 128), Rgb(196, 156, 108), Rgb(160, 122, 88), Rgb(240, 240, 245), Rgb(214, 178, 128)]
            : canyon ? [Rgb(176, 138, 96), Rgb(150, 98, 66), Rgb(164, 92, 60), Rgb(240, 240, 245), Rgb(196, 152, 108)]
            : [Rgb(104, 122, 58), Rgb(134, 118, 78), Rgb(142, 134, 124), Rgb(236, 240, 246), Rgb(204, 186, 148)];
    }

    /// <summary>The land goes below 0 and has a coast, so the picture has a sea.</summary>
    public bool Sea { get; }

    public Color Tint(int layer) => _tints[layer];

    /// <summary>How much of each layer lies at a vertex; the sum is 1.</summary>
    public void Weights(int x, int z, Span<float> weights)
    {
        var heights = _data.Heights;
        var step = Math.Max(1, (int)MathF.Round(2f / _data.VertexSpacing));
        var (x0, x1) = (Math.Max(x - step, 0), Math.Min(x + step, _side - 1));
        var (z0, z1) = (Math.Max(z - step, 0), Math.Min(z + step, _side - 1));
        var h = heights[z * _side + x];
        var (left, right, up, down) = (heights[z * _side + x0], heights[z * _side + x1], heights[z0 * _side + x], heights[z1 * _side + x]);
        var (dx, dz) = ((right - left) / ((x1 - x0) * _data.VertexSpacing), (down - up) / ((z1 - z0) * _data.VertexSpacing));
        var slope = MathF.Sqrt(dx * dx + dz * dz);
        var hollow = (left + right + up + down - 4f * h) / (step * _data.VertexSpacing); // > 0 in a gully
        var patch = TerrainMaths.Noise(x * _data.VertexSpacing / 37f, z * _data.VertexSpacing / 37f, 7) * 0.5f
                    + TerrainMaths.Noise(x * _data.VertexSpacing / 9f, z * _data.VertexSpacing / 9f, 8) * 0.25f;

        var rock = _desert ? TerrainMaths.Smooth(0.62f, 0.85f, slope + patch * 0.15f) : TerrainMaths.Smooth(0.66f, 0.95f, slope + patch * 0.25f - hollow * 0.3f);
        var snow = TerrainMaths.Smooth(-40f, 60f, h - _snowLine + patch * 90f) * TerrainMaths.Smooth(2.2f, 1.3f, slope + patch * 0.3f - hollow * 0.6f);
        var sand = Sea ? TerrainMaths.Smooth(5f, 2.5f, h + patch * 2f) * TerrainMaths.Smooth(0.6f, 0.35f, slope) : 0f;
        var earth = Math.Clamp(TerrainMaths.Smooth(0.35f, 0.7f, slope + patch * 0.4f) * 0.8f + hollow * 0.5f + patch * 0.25f, 0f, 1f);
        weights[Snow] = snow;
        var rest = 1f - snow;
        weights[Sand] = rest * sand;
        rest -= weights[Sand];
        weights[Rock] = rest * rock;
        rest -= weights[Rock];
        weights[Earth] = rest * earth;
        weights[Grass] = rest - weights[Earth];
    }

    /// <summary>Paints the terrain (in memory) and makes the material that shows it.</summary>
    public TerrainSplatMaterial3D Material()
    {
        var spacing = _data.VertexSpacing;
        _data.SetWeightsFrom((x, z, weights) =>
            Weights(Math.Clamp((int)(x / spacing), 0, _side - 1), Math.Clamp((int)(z / spacing), 0, _side - 1), weights));
        return new TerrainSplatMaterial3D
        {
            LayerTextureSize = TextureSize,
            MacroStrength = 0.3f,
            MacroScaleMeters = 90f,
            Layers =
            [
                Layer(Grass, 3f, 60f, 0.8f), Layer(Earth, 4f, 24f, 1f), Layer(Rock, 9f, 9f, 2.2f), Layer(Snow, 8f, 10f, 0.4f), Layer(Sand, 4f, 14f, 0.5f),
            ],
        };
    }

    private TerrainLayer Layer(int index, float tiling, float frequency, float relief)
    {
        var heights = new float[TextureSize * TextureSize];
        for (var y = 0; y < TextureSize; y++)
            for (var x = 0; x < TextureSize; x++)
                heights[y * TextureSize + x] = Tiling(x / (float)TextureSize, y / (float)TextureSize, frequency, (uint)index + 40);
        var (albedo, normal) = (new byte[heights.Length * 4], new byte[heights.Length * 4]);
        for (var y = 0; y < TextureSize; y++)
        {
            for (var x = 0; x < TextureSize; x++)
            {
                var i = y * TextureSize + x;
                var h = heights[i];
                var shade = (byte)Math.Clamp(205f + h * 70f, 0f, 255f);
                albedo[i * 4] = albedo[i * 4 + 1] = albedo[i * 4 + 2] = shade;
                albedo[i * 4 + 3] = (byte)Math.Clamp(128f + h * 127f, 0f, 255f);
                var n = Vector3.Normalize(new Vector3(
                    heights[y * TextureSize + (x + TextureSize - 1) % TextureSize] - heights[y * TextureSize + (x + 1) % TextureSize],
                    heights[(y + TextureSize - 1) % TextureSize * TextureSize + x] - heights[(y + 1) % TextureSize * TextureSize + x], 1f / relief));
                normal[i * 4] = (byte)(127.5f + n.X * 127.5f);
                normal[i * 4 + 1] = (byte)(127.5f + n.Y * 127.5f);
                normal[i * 4 + 2] = (byte)(127.5f + n.Z * 127.5f);
                normal[i * 4 + 3] = 255;
            }
        }

        return new TerrainLayer
        {
            Name = index.ToString(System.Globalization.CultureInfo.InvariantCulture),
            Albedo = Texture2D.FromPixels(TextureSize, TextureSize, albedo),
            Normal = Texture2D.FromPixels(TextureSize, TextureSize, normal),
            TilingMeters = tiling,
            Tint = _tints[index],
        };
    }

    // Noise that joins itself at the edges: four copies, blended over the tile.
    private static float Tiling(float u, float v, float frequency, uint seed)
    {
        return At(u, v) * (1f - u) * (1f - v) + At(u - 1f, v) * u * (1f - v) + At(u, v - 1f) * (1f - u) * v + At(u - 1f, v - 1f) * u * v;

        float At(float x, float y)
        {
            var (sum, share) = (0f, 1f);
            for (var octave = 0; octave < 4; octave++, share *= 0.55f)
                sum += share * TerrainMaths.Noise(x * frequency * (1 << octave) * 0.5f, y * frequency * (1 << octave) * 0.5f, seed + (uint)octave * 31);
            return sum;
        }
    }

    private static Color Rgb(int r, int g, int b) => Color.FromArgb(255, r, g, b);
}
