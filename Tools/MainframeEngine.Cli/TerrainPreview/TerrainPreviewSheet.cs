using System.Numerics;
using MainframeEngine.Cli.ContactSheet;

namespace MainframeEngine.Cli.TerrainPreview;

/// <summary>The picture of <c>mfe terrain render</c>: one view alone, or several under a title. The maps are drawn here on the CPU.</summary>
internal static class TerrainPreviewSheet
{
    public static readonly IReadOnlyList<string> Views = ["air", "foot", "water", "above", "ridges"];

    private const int Margin = 16;
    private const int Header = 76;

    /// <param name="data">The terrain. Its paint is changed for the picture, in memory.</param>
    /// <param name="recipe">What it was made from, which says what kind of ground it has.</param>
    /// <param name="ridges">The ridge map, for the view of it.</param>
    /// <param name="views">Which of <see cref="Views"/>, in order.</param>
    /// <param name="width">Pixels across one view; views are 16:9 and maps square.</param>
    /// <param name="title">The first line.</param>
    /// <param name="subtitle">The second one.</param>
    /// <param name="error">Takes the engine's warnings.</param>
    public static SheetCanvas Render(TerrainData data, TerrainRecipe? recipe, float[]? ridges, IReadOnlyList<string> views, int width, string title, string subtitle,
        TextWriter error)
    {
        var ground = new PreviewGround(data, recipe);
        var height = width * 9 / 16;
        var pictures = views.Where(static v => v is "air" or "foot" or "water").ToList();
        var maps = views.Where(static v => v is "above" or "ridges").ToList();
        IReadOnlyDictionary<string, FrameCapture> shots = pictures.Count == 0 ? new Dictionary<string, FrameCapture>() : TerrainPreviewRenderer.Render(data, ground, pictures, 2 * width, 2 * height, error); // twice as large, so that Blit smooths the edges
        if (views.Count == 1)
        {
            var single = new SheetCanvas(width, pictures.Count == 1 ? height : width, Rgba.Hex(0x101214));
            if (pictures.Count == 1)
                single.Blit(shots[views[0]].Pixels, shots[views[0]].Width, shots[views[0]].Height, 0, 0, width, height);
            else
                Map(single, data, ground, views[0] == "ridges" ? ridges : null, 0, 0, width);
            return single;
        }

        // Pictures side by side; the maps under them share their width, or stand alone.
        var across = Math.Max(1, pictures.Count);
        var full = pictures.Count > 0 ? across * width + (across - 1) * Margin : maps.Count * (width / 2) + (maps.Count - 1) * Margin;
        var mapSize = pictures.Count > 0 ? Math.Min(width, (full - Margin) / 2) : width / 2;
        var top = Header + (pictures.Count > 0 ? height + Margin : 0);
        var canvas = new SheetCanvas(full + 2 * Margin, top + (maps.Count > 0 ? mapSize + Margin : 0), Rgba.Hex(0x101214));
        var font = Font.FromData(ContentFiles.ReadAllBytes(ContentPaths.Resolve("Assets/UI/fonts/LatoLatin-Regular.ttf")));
        canvas.Text(font, title, 26, Margin, 10, Rgba.Hex(0xF2F4F6));
        canvas.Text(font, subtitle, 17, Margin, 44, Rgba.Hex(0xA8B0B8));
        for (var i = 0; i < pictures.Count; i++)
            canvas.Blit(shots[pictures[i]].Pixels, shots[pictures[i]].Width, shots[pictures[i]].Height, Margin + i * (width + Margin), Header, width, height);
        for (var i = 0; i < maps.Count; i++)
            Map(canvas, data, ground, maps[i] == "ridges" ? ridges : null, Margin + i * (mapSize + Margin), top, mapSize);
        return canvas;
    }

    private static HashSet<int> RiverPoints(TerrainData data)
    {
        var points = new HashSet<int>();
        foreach (var river in data.Rivers)
        {
            for (var at = 0f; at < river.GetBakedLength(); at += data.VertexSpacing)
            {
                var centre = river.SampleBaked(at) / data.VertexSpacing;
                var half = Math.Max((int)(river.SampleBakedWidth(at) * 0.5f / data.VertexSpacing), data.VerticesPerSide / 800); // still seen on a small map
                for (var dz = -half; dz <= half; dz++)
                    for (var dx = -half; dx <= half; dx++)
                        points.Add((int)(centre.Z + dz) * data.VerticesPerSide + (int)(centre.X + dx));
            }
        }

        return points;
    }

    // From above: the ground's colours under a sun in the north-west. The ridge map: ridges light, gullies dark.
    private static void Map(SheetCanvas canvas, TerrainData data, PreviewGround ground, float[]? ridges, int left, int top, int size)
    {
        var heights = data.Heights;
        var side = data.VerticesPerSide;
        var rivers = RiverPoints(data);
        var sun = Vector3.Normalize(new Vector3(-0.55f, 0.6f, -0.55f));
        for (var py = 0; py < size; py++)
        {
            for (var px = 0; px < size; px++)
            {
                var (x, z) = (1 + px * (side - 3) / Math.Max(size - 1, 1), 1 + py * (side - 3) / Math.Max(size - 1, 1));
                var i = z * side + x;
                Vector3 colour;
                if (ridges is not null)
                {
                    colour = new Vector3(Math.Clamp(0.5f + ridges[i] * 0.5f, 0f, 1f));
                }
                else
                {
                    var normal = Vector3.Normalize(new Vector3(heights[i - 1] - heights[i + 1], 2f * data.VertexSpacing, heights[i - side] - heights[i + side]));
                    var light = 0.28f + 1.05f * MathF.Max(0f, Vector3.Dot(normal, sun));
                    colour = ground.ColorAt(x, z);
                    colour *= light;
                    if (rivers.Contains(i) || data.GetWaterFraction(x, z) > 0f)
                        colour = new Vector3(0.16f, 0.36f, 0.5f);
                    if (ground.Sea && heights[i] < 0f)
                        colour = Vector3.Lerp(colour * new Vector3(0.45f, 0.85f, 0.95f), new Vector3(0.05f, 0.17f, 0.26f), Math.Clamp(0.35f - heights[i] / 14f, 0f, 1f));
                }

                colour = Vector3.Clamp(colour, Vector3.Zero, Vector3.One) * 255f;
                canvas.Fill(left + px, top + py, 1, 1, new Rgba((byte)colour.X, (byte)colour.Y, (byte)colour.Z));
            }
        }
    }
}
