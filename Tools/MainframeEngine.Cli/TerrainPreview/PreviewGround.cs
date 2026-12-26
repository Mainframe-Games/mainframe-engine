using System.Numerics;

namespace MainframeEngine.Cli.TerrainPreview;

using Color = System.Drawing.Color;

/// <summary>
/// What the ground of a preview looks like: the splat layers that the recipe's <see cref="SurfaceRule"/>s laid, in their preview colours. Land without surfaces gets those of the presets, in
/// memory: the file of the terrain is never painted.
/// </summary>
internal sealed class PreviewGround
{
    private const int TextureSize = 256;
    private readonly Color[] _tints = new Color[TerrainData.MaxLayers];
    private readonly bool[] _steep = new bool[TerrainData.MaxLayers];
    private int _layers = 1;

    public PreviewGround(TerrainData data, TerrainRecipe? recipe)
    {
        var (lowest, highest) = data.BedRange;
        Sea = lowest < -4f && recipe?.Steps.Any(static s => s is IslandShape or ShoreShape) != false;
        var standard = new TerrainRecipe { Surfaces = TerrainPresets.Temperate(highest > 500f ? highest * 0.55f : 0f, Sea) };
        if (recipe is { Surfaces.Count: 0 } || recipe is null && TerrainGenerator.IsSurfaceUntouched(data) && data.GeneratedSurfaceHash.Length == 0)
            TerrainGenerator.Cover(standard, data);
        Array.Fill(_tints, Rgb(150, 150, 150));
        foreach (var rule in recipe is { Surfaces.Count: > 0 } ? recipe.Surfaces : standard.Surfaces)
            Know(rule);
        for (var layer = _layers; layer < TerrainData.MaxLayers; layer++)
            if (data.SplatImageCount > layer / 4 && recipe is null)
                _layers = layer + 1;
    }

    /// <summary>The colours of a land of many tiles.</summary>
    public PreviewGround(TerrainWorld land)
    {
        Sea = land.HeightMin < -20f && land.Recipe!.Steps.Any(static s => s is IslandShape or ShoreShape);
        Array.Fill(_tints, Rgb(150, 150, 150));
        foreach (var rule in land.Recipe!.Surfaces)
            Know(rule);
    }

    private void Know(SurfaceRule rule)
    {
        _tints[rule.Layer] = rule.PreviewColor;
        _steep[rule.Layer] |= rule.Slope.X > 28f;
        _layers = Math.Max(_layers, rule.Layer + 1);
    }

    /// <summary>The land goes below 0 and has a coast, so the picture has a sea.</summary>
    public bool Sea { get; }

    /// <summary>The colour of a cell, 0 to 1.</summary>
    public Vector3 ColorOf(TerrainData data, int u, int v)
    {
        Span<uint> look = [TerrainGroundMap.Neutral];
        if (data.HasGroundMap)
            data.GetCells(TerrainLayers.Ground, 0, new Rect2I(u, v, 1, 1), look);
        var colour = Vector3.Zero;
        for (var layer = 0; layer < _layers; layer++)
            colour += data.GetLayerWeight(layer, u, v) * ColorOf(layer, look[0]);
        return colour;
    }

    /// <summary>The same, from splat images and a ground map.</summary>
    public Vector3 ColorOf(uint[][] surfaces, uint[]? ground, int cell)
    {
        var colour = Vector3.Zero;
        for (var layer = 0; layer < _layers; layer++)
            if (((surfaces[layer / 4][cell] >> (layer % 4 * 8)) & 255u) is var weight and not 0)
                colour += weight / 255f * ColorOf(layer, ground?[cell] ?? TerrainGroundMap.Neutral);
        return colour;
    }

    // The ground map multiplies light, and these are colours of a screen: the square root is near enough for a map.
    private Vector3 ColorOf(int layer, uint look)
    {
        var change = new Vector3(look & 255u, look >> 8 & 255u, look >> 16 & 255u) / 128f;
        change = Vector3.Lerp(Vector3.One, change, ColorMap(layer)) * TerrainGroundMap.Darken(look >> 24);
        return Vector3.Min(new Vector3(_tints[layer].R, _tints[layer].G, _tints[layer].B) / 255f * Vector3.SquareRoot(change), Vector3.One);
    }

    // Grass changes most, rock little, and snow stays white.
    private float ColorMap(int layer) => _tints[layer] switch
    {
        { R: > 220, B: > 220 } => 0f,
        var tint when tint.G > tint.R && tint.G > tint.B => 1f,
        _ => _steep[layer] ? 0.3f : 0.6f,
    };

    /// <summary>
    /// Lets grass grow around the places that pictures are taken from, on the layers that are green. It is a type of foliage like a game's, so it keeps to its surfaces by itself.
    /// </summary>
    public void Plant(TerrainData data, IReadOnlyList<Vector3> eyes)
    {
        const float reach = 110f;
        var side = data.CellsPerSide;
        var green = Green();
        if (green == 0 || eyes.Count == 0 || data.FoliageTypes.Length > 0)
            return;
        var texels = new uint[side * side];
        for (var v = 0; v < side; v++)
        {
            for (var u = 0; u < side; u++)
            {
                var place = new Vector2((u + 0.5f) * data.CellSize, (v + 0.5f) * data.CellSize);
                if (!eyes.Any(eye => Vector2.DistanceSquared(place, new Vector2(eye.X, eye.Z)) <= reach * reach))
                    continue;
                var weight = 0f;
                for (var layer = 0; layer < _layers; layer++)
                    if ((green >> layer & 1) != 0)
                        weight += data.GetLayerWeight(layer, u, v);
                texels[v * side + u] = (uint)Math.Clamp((weight - 0.35f) * 1.5f * 255f, 0f, 255f) * 0x01010101u; // the first four types
            }
        }

        data.SetCells(TerrainLayers.Foliage, 0, new Rect2I(0, 0, side, side), texels);
        data.FoliageTypes = Meadow(green, reach);
        foreach (var type in data.FoliageTypes)
            type.AutoGrowth = false;
    }

    /// <summary>Grass for every tile of a land, on the layers that are green.</summary>
    public FoliageType[] Grass() => Green() is var green and not 0 ? Meadow(green, 110f) : [];

    private int Green()
    {
        var green = 0;
        for (var layer = 0; layer < _layers; layer++)
            if (_tints[layer].G > _tints[layer].R && _tints[layer].G > _tints[layer].B)
                green |= 1 << layer;
        return green;
    }

    private FoliageType[] Meadow(int green, float reach) => GrassMesh.Meadow((uint)green, _tints[System.Numerics.BitOperations.TrailingZeroCount(green)], reach: reach);

    /// <summary>The material that shows the layers.</summary>
    public TerrainSplatMaterial3D Material() => new()
    {
        LayerTextureSize = TextureSize,
        MacroStrength = 0.3f,
        MacroScaleMeters = 90f,
        Layers = [.. Enumerable.Range(0, _layers).Select(i => _steep[i] ? Layer(i, 9f, 9f, 2.2f) : Layer(i, 3.5f, 36f, 0.8f))],
    };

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
            ColorMap = ColorMap(index),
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
