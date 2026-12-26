using System.Numerics;
using MainframeEngine.Ecs;
using MainframeEngine.Tests.Physics;
using MainframeEngine.Tests.Terrain;

namespace MainframeEngine.Tests.Water;

/// <summary>Ponds from the terrain's water layer: the per-chunk surfaces and the terrain as a water body.</summary>
public sealed class TerrainWaterTests : IDisposable
{
    private readonly PhysicsHarness3D _h = new();

    private World World => _h.Tree.World;

    private WaterQueries Water => World.Resource<WaterQueries>();

    public void Dispose() => _h.Dispose();

    // 32 m at 1 m, 16 m chunks; a 1.2 m deep pond (full water layer) for x, z in 4 … 10.
    private TerrainGround AddPondTerrain(out Entity entity, Vector3 position = default)
    {
        var data = TerrainData.Create(TerrainProfile.Realistic, 32, 1f, 16);
        data.CollisionMode = TerrainCollisionMode.None;
        data.SetHeightsFrom((_, _) => 3f);
        data.SetWaterDepthFrom((x, z) => x is >= 4 and <= 10 && z is >= 4 and <= 10 ? 1.2f : 0f);
        return _h.AddTerrain(data, out entity, position);
    }

    private MeshInstance LookOf(Entity terrain, int cx, int cz) => World.Read<MeshInstance>(World.Resource<Terrains>().WaterOf(terrain, cx, cz));

    [Fact]
    public void WetChunksGetAWaterSurfaceAtTheStoredHeight()
    {
        var ground = AddPondTerrain(out var terrain);
        var all = World.Resource<Terrains>();
        Assert.True(all.WaterOf(terrain, 1, 0).IsNull);
        Assert.True(all.WaterOf(terrain, 1, 1).IsNull);
        var look = LookOf(terrain, 0, 0);
        Assert.Same(TerrainGround.DefaultWaterMaterial, look.Material.Value);
        Assert.False(look.CastsShadows);

        var surface = look.Mesh.Value!.GetSurface(0);
        var level = ground.Data.QuantizeHeight(3f) - TerrainWaterMesh.ShoreDrop;
        Assert.All(surface.Positions, p => Assert.Equal(level, p.Y, 1e-5f));
        // Wet vertices carry their column depth; the ring of dry shore vertices carries 0.
        Assert.Contains(surface.Custom0, c => MathF.Abs(c.X - 1.2f) < 1e-3f);
        Assert.Contains(surface.Custom0, c => c.X == 0f);
        // Triangles with any wet vertex: the wet 6 × 6 quads plus the ring around them; never a fully dry one.
        var indices = surface.Indices;
        for (var t = 0; t < indices.Length; t += 3)
            Assert.True(surface.Custom0[indices[t]].X > 0 || surface.Custom0[indices[t + 1]].X > 0 || surface.Custom0[indices[t + 2]].X > 0);
        Assert.InRange(indices.Length / 3, 6 * 6 * 2 + 1, 8 * 8 * 2);

        // Drying the layer takes it away.
        ground.Data.SetWaterDepthFrom((_, _) => 0f);
        _h.Run(1);
        Assert.True(all.WaterOf(terrain, 0, 0).IsNull);
    }

    [Fact]
    public void WaterDoesNotClimbASteepShore()
    {
        var data = TerrainData.Create(TerrainProfile.Realistic, 64, 1f);
        var side = data.VerticesPerSide;
        var heights = new float[side * side];
        for (var i = 0; i < heights.Length; i++)
            heights[i] = i % side < 10 ? 3f : 20f; // a lake at 3 m under a cliff
        data.SetHeights(new Rect2I(0, 0, side, side), heights);
        data.SetWaterDepthFrom(static (x, _) => x < 10f ? 1f : 0f);
        var surface = TerrainWaterMesh.Build(data, 0, 0)!;
        Assert.All(surface.Positions, p => Assert.Equal(3f - TerrainWaterMesh.ShoreDrop, p.Y, 0.01f));
    }

    [Fact]
    public void TheTerrainAnswersWaterQueriesForItsPonds()
    {
        var ground = AddPondTerrain(out var terrain, new Vector3(-16, 1, -16));
        Assert.Contains(ground, Water.Bodies);

        var inside = new Vector3(-9, 0, -9); // terrain-local (7, 7)
        Assert.Equal(1.2f, Water.WaterDepthAt(inside), 1e-3f);
        Assert.Equal(1f + ground.Data.QuantizeHeight(3f), Water.SurfaceHeightAt(inside), 1e-4f); // origin + stored height
        Assert.Equal(Vector3.Zero, Water.FlowAt(inside));
        Assert.True(Water.IsUnderwater(new Vector3(-9, 3, -9)));
        Assert.True(float.IsNaN(Water.SurfaceHeightAt(new Vector3(10, 0, 10))));
        Assert.True(float.IsNaN(Water.SurfaceHeightAt(new Vector3(100, 0, 100))));
        var bounds = ground.WaterBounds;
        Assert.InRange(bounds.Min.X, -13.01f, -11.99f);
        Assert.InRange(bounds.Max.X, -6.01f, -4.99f);

        World.Despawn(terrain);
        _h.Run(1);
        Assert.DoesNotContain(ground, Water.Bodies);
    }

    [Fact]
    public void ADryTerrainHasNoWaterBoundsOrSurfaces()
    {
        var data = TerrainData.Create(TerrainProfile.Realistic, 32, 1f, 16);
        data.CollisionMode = TerrainCollisionMode.None;
        var custom = new WaterMaterial3D();
        var ground = _h.AddTerrain(data, out var terrain, look: new MainframeEngine.Ecs.Terrain { WaterMaterial = ResourceHandle.Of<Material>(custom) });
        Assert.True(ground.WaterBounds.IsEmpty);
        Assert.False(ground.TrySample(new Vector3(5, 0, 5), out _));
        Assert.True(World.Resource<Terrains>().WaterOf(terrain, 0, 0).IsNull);

        data.SetWaterDepthFrom((x, _) => x < 3 ? 0.5f : 0f);
        _h.Run(1);
        Assert.Same(custom, LookOf(terrain, 0, 0).Material.Value);
    }
}
