using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine;

public sealed partial class TerrainWorld
{
    private const float RiverLift = 0.6f; // metres that a far river is drawn above its place, where the ground beside it is coarser

    private static readonly StandardMaterial3D s_farGround = new() { ResourceName = "Far land", VertexColorUseAsAlbedo = true, Roughness = 0.92f, Specular = 0.1f };

    private StandardMaterial3D? _farWater;
    private Vector4[]? _layerColors;

    /// <summary>What stands for a tile as long as that is not there.</summary>
    /// <inheritdoc cref="MakeTile" path="/param"/>
    internal List<Prefab> MakeFarTile(Vector2I tile, List<Resource> owned, CancellationToken cancel)
    {
        var land = FarGround(tile, cancel);
        var mesh = FarMesh(tile, land);
        owned.Add(mesh);
        using var world = new World();
        var corner = CornerOf(tile);
        var entity = world.Spawn(new LocalTransform(corner.Offset), new MeshInstance(ResourceHandle.Of<Mesh>(mesh)) { ShadowCasterLod = ShadowCasterLod.Coarse, GIMode = GIMode.Disabled });
        if (corner.Cell != default)
            world.Add(entity, corner.Cell);
        List<Prefab> parts = [Prefab.Capture(world)];
        PutOn(parts, tile, null, land, FarPoints, owned, cancel);
        return parts;
    }

    // Twice as fine as the mesh, and with a point more around it, for normals and colours.
    private int FarPoints => (TileMeters / FarSpacing * 2) + 3;

    private TerrainGenerator.Made FarGround(Vector2I tile, CancellationToken cancel)
    {
        var points = FarPoints - 3;
        return Make((tile.X - FirstTile) * points - 1, (tile.Y - FirstTile) * points - 1, FarPoints, FarSpacing / 2, cancel);
    }

    /// <summary>
    /// A tile with few triangles: the ground, with the colours of its surfaces at the vertices, and the water. Its coarser levels take every second, fourth and eighth vertex. An edge hangs
    /// down around it, which hides the gap to a tile that is drawn finer or coarser.
    /// </summary>
    internal ArrayMesh FarMesh(Vector2I tile, CancellationToken cancel = default) => FarMesh(tile, FarGround(tile, cancel));

    private ArrayMesh FarMesh(Vector2I tile, in TerrainGenerator.Made land)
    {
        var quads = TileMeters / FarSpacing;
        var side = quads + 1;
        var (spacing, fine) = (FarSpacing / 2, FarPoints);
        var colors = _layerColors ??= LayerColors();

        var positions = new Vector3[(side * side) + (side * 4)];
        var (normals, tints) = (new Vector3[positions.Length], new Vector4[positions.Length]);
        for (var z = 0; z < side; z++)
        {
            for (var x = 0; x < side; x++)
            {
                var (i, at) = (z * side + x, (z * 2 + 1) * fine + x * 2 + 1);
                var h = land.Heights;
                positions[i] = new Vector3(x * FarSpacing, h[at], z * FarSpacing);
                normals[i] = Vector3.Normalize(new Vector3(h[at - 1] - h[at + 1], 2f * spacing, h[at - fine] - h[at + fine]));
                tints[i] = Tint(land.Surfaces, land.Ground, colors, at % fine, at / fine, fine - 1);
            }
        }

        var levels = 1;
        while (levels < 4 && quads >> levels >= 2 && (quads >> levels << levels) == quads)
            levels++;
        var lods = new MeshLod[levels - 1];
        var worst = 0f;
        for (var level = 1; level < levels; level++)
        {
            worst = Math.Max(worst, Error(positions, side, 1 << level));
            lods[level - 1] = new MeshLod(Math.Max(worst, 0.05f * level), Triangles(quads, 1 << level));
        }

        // The edges, each so that the quads below it face outwards.
        for (var edge = 0; edge < 4; edge++)
        {
            for (var i = 0; i < side; i++)
            {
                var (below, above) = ((side * side) + (edge * side) + i, Edge(edge, i, quads));
                (positions[below], normals[below], tints[below]) = (positions[above] - Vector3.UnitY * (worst * 2f + 4f), normals[above], tints[above]);
            }
        }

        var mesh = new ArrayMesh();
        mesh.AddSurface(new MeshSurface(positions, normals, [], Triangles(quads, 1), s_farGround) { Colors = tints, Lods = lods });
        if (FarWater(land, fine, quads, tile) is { } water)
            mesh.AddSurface(water);
        return mesh;
    }

    private static int Edge(int edge, int i, int quads) => edge switch
    {
        0 => i,
        1 => (quads * (quads + 1)) + quads - i,
        2 => (quads - i) * (quads + 1),
        _ => (i * (quads + 1)) + quads,
    };

    private static int[] Triangles(int quads, int step)
    {
        var (side, count) = (quads + 1, quads / step);
        var indices = new int[((count * count) + (count * 4)) * 6];
        var n = 0;
        for (var z = 0; z < quads; z += step)
        {
            for (var x = 0; x < quads; x += step)
            {
                var (a, b) = ((z * side) + x, ((z + step) * side) + x);
                if (((x ^ z) & step) == 0)
                    Add(a, b, b + step, a, b + step, a + step);
                else
                    Add(a, b, a + step, a + step, b, b + step);
            }
        }

        for (var edge = 0; edge < 4; edge++)
        {
            var below = (side * side) + (edge * side);
            for (var i = 0; i < quads; i += step)
                Add(Edge(edge, i, quads), Edge(edge, i + step, quads), below + i, Edge(edge, i + step, quads), below + i + step, below + i);
        }

        return indices;

        void Add(int a, int b, int c, int d, int e, int f)
        {
            (indices[n], indices[n + 1], indices[n + 2], indices[n + 3], indices[n + 4], indices[n + 5]) = (a, b, c, d, e, f);
            n += 6;
        }
    }

    // How far the ground is from the flat piece that takes its place, at most.
    private static float Error(Vector3[] positions, int side, int step)
    {
        var worst = 0f;
        for (var z = 0; z < side; z++)
        {
            for (var x = 0; x < side; x++)
            {
                var (x0, z0) = (Math.Min(x / step * step, side - 1 - step), Math.Min(z / step * step, side - 1 - step));
                var (fx, fz) = ((x - x0) / (float)step, (z - z0) / (float)step);
                var top = float.Lerp(positions[(z0 * side) + x0].Y, positions[(z0 * side) + x0 + step].Y, fx);
                var bottom = float.Lerp(positions[((z0 + step) * side) + x0].Y, positions[((z0 + step) * side) + x0 + step].Y, fx);
                worst = Math.Max(worst, Math.Abs(float.Lerp(top, bottom, fz) - positions[(z * side) + x].Y));
            }
        }

        return worst;
    }

    // The mean of the four cells around a point.
    private static Vector4 Tint(uint[][]? surfaces, uint[]? ground, Vector4[] colors, int column, int row, int cells)
    {
        if (surfaces is null)
            return new Vector4(Encode(colors[0].AsVector3()), 1f);
        var sum = Vector3.Zero;
        for (var corner = 0; corner < 4; corner++)
        {
            var cell = ((row - (corner >> 1)) * cells) + column - (corner & 1);
            var look = ground?[cell] ?? TerrainGroundMap.Neutral;
            var change = (new Vector3(look & 255u, look >> 8 & 255u, look >> 16 & 255u) / 128f) - Vector3.One;
            var wet = TerrainGroundMap.Darken(look >> 24);
            for (var image = 0; image < surfaces.Length; image++)
            {
                var weights = surfaces[image][cell];
                for (var layer = 0; layer < 4; layer++, weights >>= 8)
                    if (colors[(image * 4) + layer] is var color && (weights & 255u) != 0)
                        sum += color.AsVector3() * (Vector3.One + (change * color.W)) * wet * (weights & 255u);
            }
        }

        return new Vector4(Encode(sum / (4f * 255f)), 1f);

        static Vector3 Encode(Vector3 linear) => new(One(linear.X), One(linear.Y), One(linear.Z));

        static float One(float v) => v <= 0.0031308f ? v * 12.92f : (1.055f * MathF.Pow(v, 1f / 2.4f)) - 0.055f;
    }

    /// <summary>What water is where no ground shows through, so that a lake does not change its colour where the near tiles end.</summary>
    internal static System.Drawing.Color DeepColor(WaterMaterial3D water)
    {
        var scatter = water.ScatterColor;
        var linear = ColorSpace.SrgbToLinear(new Vector3(scatter.R, scatter.G, scatter.B) / 255f) * Math.Clamp(water.ScatterStrength, 0f, 1f);
        var deep = ColorSpace.LinearToSrgb(linear) * 255f;
        return System.Drawing.Color.FromArgb((int)MathF.Round(deep.X), (int)MathF.Round(deep.Y), (int)MathF.Round(deep.Z));
    }

    // The lakes, flat, and a ribbon for each part of a river.
    private MeshSurface? FarWater(in TerrainGenerator.Made land, int fine, int quads, Vector2I tile)
    {
        var (positions, indices) = (new List<Vector3>(), new List<int>());
        if (land.Water is { } water)
        {
            for (var z = 0; z < quads; z++)
            {
                for (var x = 0; x < quads; x++)
                {
                    var level = float.NegativeInfinity;
                    for (var dz = 0; dz <= 2; dz++)
                        for (var dx = 0; dx <= 2; dx++)
                            if ((((z * 2) + 1 + dz) * fine) + (x * 2) + 1 + dx is var i && water[i] > 0f)
                                level = Math.Max(level, land.Heights[i] + water[i]);
                    if (level == float.NegativeInfinity)
                        continue;
                    var first = positions.Count;
                    var (x0, z0) = (x * (float)FarSpacing, z * (float)FarSpacing);
                    positions.AddRange([new(x0, level, z0), new(x0, level, z0 + FarSpacing), new(x0 + FarSpacing, level, z0 + FarSpacing), new(x0 + FarSpacing, level, z0)]);
                    indices.AddRange([first, first + 1, first + 2, first, first + 2, first + 3]);
                }
            }
        }

        foreach (var river in RiversIn(tile))
        {
            var sections = Math.Max((int)(river.GetBakedLength() / (FarSpacing * 2f)), 1);
            for (var s = 0; s <= sections; s++)
            {
                var offset = river.GetBakedLength() * s / sections;
                var (centre, along) = (river.SampleBaked(offset), river.SampleBakedTangent(offset));
                var right = new Vector3(-along.Z, 0f, along.X);
                right *= river.SampleBakedWidth(offset) * 0.5f / MathF.Max(right.Length(), 1e-3f);
                centre.Y += RiverLift;
                positions.AddRange([centre - right, centre + right]);
                if (s == 0)
                    continue;
                var a = positions.Count - 4; // left, right, next left, next right
                indices.AddRange([a, a + 1, a + 3, a, a + 3, a + 2]);
            }
        }

        if (indices.Count == 0)
            return null;
        var normals = new Vector3[positions.Count];
        Array.Fill(normals, Vector3.UnitY);
        _farWater ??= new StandardMaterial3D
        {
            ResourceName = "Far water",
            AlbedoColor = DeepColor((WaterMaterial as WaterMaterial3D) ?? TerrainGround.DefaultWaterMaterial),
            Roughness = 0.12f,
            CullMode = CullMode.Disabled,
        };
        return new MeshSurface([.. positions], normals, [], [.. indices], _farWater);
    }

    // What each layer looks like from so far away that its texture is one colour. W is how much of the ground map it takes.
    private Vector4[] LayerColors()
    {
        var colors = new Vector4[TerrainData.MaxLayers];
        Array.Fill(colors, new Vector4(0.3f, 0.3f, 0.3f, 1f));
        switch (Material)
        {
            case TerrainSplatMaterial3D { LayerCount: > 0 } splat:
                var means = TerrainMacroTexture.MeanColors(splat);
                for (var layer = 0; layer < means.Length; layer++)
                {
                    var look = splat.Layers[layer];
                    var mean = look is { FarColor.A: > 0 } ? Linear(look.FarColor).AsVector3() : means[layer];
                    colors[layer] = new Vector4(mean, Math.Clamp(look?.ColorMap ?? 1f, 0f, 1f));
                }

                break;
            case StandardMaterial3D plain:
                Array.Fill(colors, Linear(plain.AlbedoColor));
                break;
            default:
                foreach (var rule in Recipe!.Surfaces)
                    colors[Math.Clamp(rule.Layer, 0, colors.Length - 1)] = Linear(rule.PreviewColor);
                break;
        }

        return colors;

        static Vector4 Linear(System.Drawing.Color color) => new(ColorSpace.SrgbToLinear(new Vector3(color.R, color.G, color.B) / 255f), 1f);
    }
}
