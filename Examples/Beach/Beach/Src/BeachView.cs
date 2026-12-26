using System.Numerics;
using MainframeEngine;
using MainframeEngine.Ecs;

namespace Beach;

/// <summary>What <see cref="Shore.Beach"/> looks like: the ground of the patch and around it, the rocks, the sea.</summary>
internal static class BeachView
{
    private const int MostGroundCells = 256;
    private const float SeaReach = 1500f;

    /// <param name="world">Gets the entities.</param>
    /// <param name="size">Metres along each side of the patch.</param>
    /// <param name="cells">Cells of the water along each side.</param>
    /// <param name="surface">Height, depth and slope of the water.</param>
    /// <param name="drift">Its foam and flow, and how wet the sand is.</param>
    /// <param name="sand">The sand, if it moves.</param>
    public static void Spawn(World world, float size, int cells, Texture2D surface, Texture2D drift, Sand? sand)
    {
        var ground = new ShaderMaterial { Shader = ResourceLoader.Load<Shader>("Assets/Shaders/ground.slang") };
        ground.SetShaderParameter("surface", surface);
        ground.SetShaderParameter("drift", drift);
        ground.SetShaderParameter("patchSize", size);
        sand?.Show(ground);
        var half = size / 2f;
        var inside = Even(-half, half, Math.Min(cells, MostGroundCells));
        Add(world, Sheet(inside, inside, size, Shores.BeachGround, Rockiness), ground);
        // Around the patch: the sea floor in front of it is never seen, so there is none.
        float[] left = Even(-75f, -half, 43), right = Even(half, 75f, 43), inland = Even(half, 100f, 68);
        Add(world, Sheet(Even(-54f, 100f, 154), left, size, Shores.BeachGround, Rockiness), ground);
        Add(world, Sheet(Even(-54f, 100f, 154), right, size, Shores.BeachGround, Rockiness), ground);
        Add(world, Sheet(inland, Even(-half, half, 64), size, Shores.BeachGround, Rockiness), ground);
        foreach (var (middle, radius) in Shores.Rocks)
            Add(world, Rock(middle, radius), ground);

        var sea = new ShaderMaterial { Shader = ResourceLoader.Load<Shader>("Assets/Shaders/surf.slang") };
        sea.SetShaderParameter("surface", surface);
        sea.SetShaderParameter("drift", drift);
        sea.SetShaderParameter("patchSize", size);
        Add(world, Sheet(inside, inside, size), sea, castsShadows: false);
        var away = Growing(half, SeaReach, 0.5f).Select(static x => -x).Reverse().ToArray();
        float[] along = [.. Growing(half, SeaReach, 0.5f).Skip(1).Select(static z => -z).Reverse(), .. inside, .. Growing(half, SeaReach, 0.5f).Skip(1)];
        Add(world, Sheet(away, along, size), sea, castsShadows: false);
    }

    private static void Add(World world, ArrayMesh mesh, Material material, bool castsShadows = true) =>
        world.Spawn(new LocalTransform(), new MeshInstance(ResourceHandle.Of<Mesh>(mesh), ResourceHandle.Of<Material>(material)) { CastsShadows = castsShadows });

    private static float Rockiness(float x, float z) => Math.Clamp(Shores.Headland(x, z) / 0.7f, 0f, 1f);

    private static float[] Even(float from, float to, int steps)
    {
        var places = new float[steps + 1];
        for (var i = 0; i <= steps; i++)
            places[i] = float.Lerp(from, to, i / (float)steps);
        return places;
    }

    // Steps that grow by 3 %: fine where the waves show, coarse at the horizon.
    private static List<float> Growing(float from, float to, float step)
    {
        List<float> places = [from];
        for (; places[^1] < to; step *= 1.03f)
            places.Add(places[^1] + step);
        return places;
    }

    /// <summary>A grid over the places <paramref name="xs"/> and <paramref name="zs"/>, with UVs that run from 0 to 1 over the patch.</summary>
    private static ArrayMesh Sheet(float[] xs, float[] zs, float size, Func<float, float, float>? height = null, Func<float, float, float>? rockiness = null)
    {
        const float Across = 0.1f;
        var (width, count) = (xs.Length, xs.Length * zs.Length);
        var (positions, normals, uvs) = (new Vector3[count], new Vector3[count], new Vector2[count]);
        var colors = rockiness is null ? [] : new Vector4[count];
        for (var j = 0; j < zs.Length; j++)
            for (var i = 0; i < width; i++)
            {
                var (x, z, at) = (xs[i], zs[j], j * width + i);
                positions[at] = new Vector3(x, height?.Invoke(x, z) ?? 0f, z);
                normals[at] = height is null
                    ? Vector3.UnitY
                    : Vector3.Normalize(new Vector3(height(x - Across, z) - height(x + Across, z), 2f * Across, height(x, z - Across) - height(x, z + Across)));
                uvs[at] = new Vector2(x, z) / size + new Vector2(0.5f);
                if (rockiness is not null)
                    colors[at] = new Vector4(rockiness(x, z), 0f, 0f, 1f);
            }

        var indices = new List<int>((width - 1) * (zs.Length - 1) * 6);
        for (var j = 0; j < zs.Length - 1; j++)
            for (var i = 0; i < width - 1; i++)
            {
                var corner = j * width + i;
                indices.AddRange([corner, corner + width, corner + 1, corner + 1, corner + width, corner + width + 1]);
            }

        return Mesh(positions, normals, uvs, colors, indices);
    }

    // The half of an ellipsoid the water runs around (Shores.Bed), a little uneven, and its lower half in the ground.
    private static ArrayMesh Rock(Vector3 middle, float radius)
    {
        const int Rings = 20;
        const int Segments = 36;
        var foot = Shores.BeachGround(middle.X, middle.Z);
        var tall = middle.Y - foot;
        var positions = new Vector3[(Rings + 1) * (Segments + 1)];
        for (var ring = 0; ring <= Rings; ring++)
            for (var segment = 0; segment <= Segments; segment++)
            {
                var (sinDown, cosDown) = MathF.SinCos(MathF.PI * ring / Rings);
                var (sinRound, cosRound) = MathF.SinCos(MathF.Tau * (segment % Segments) / Segments);
                var way = new Vector3(sinDown * cosRound, cosDown, sinDown * sinRound);
                var uneven = 1f + 0.07f * MathF.Sin(way.X * 5f + middle.X) * MathF.Sin(way.Z * 4f + middle.Z) + 0.05f * MathF.Sin(way.X * 9f - way.Y * 7f + middle.Z);
                positions[ring * (Segments + 1) + segment] = new Vector3(middle.X, foot, middle.Z) + way * new Vector3(radius, tall, radius) * uneven;
            }

        var normals = new Vector3[positions.Length];
        var indices = new List<int>(Rings * Segments * 6);
        for (var ring = 0; ring < Rings; ring++)
            for (var segment = 0; segment < Segments; segment++)
            {
                var corner = ring * (Segments + 1) + segment;
                indices.AddRange([corner, corner + 1, corner + Segments + 1, corner + 1, corner + Segments + 2, corner + Segments + 1]);
            }

        for (var i = 0; i < positions.Length; i++)
            normals[i] = Vector3.Normalize((positions[i] - new Vector3(middle.X, foot, middle.Z)) / new Vector3(radius * radius, tall * tall, radius * radius));
        var colors = new Vector4[positions.Length];
        Array.Fill(colors, Vector4.One);
        return Mesh(positions, normals, new Vector2[positions.Length], colors, indices);
    }

    private static ArrayMesh Mesh(Vector3[] positions, Vector3[] normals, Vector2[] uvs, Vector4[] colors, List<int> indices)
    {
        var mesh = new ArrayMesh();
        mesh.AddSurface(new MeshSurface(positions, normals, uvs, [.. indices]) { Colors = colors });
        return mesh;
    }
}
