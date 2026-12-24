using System.Numerics;
using MainframeEngine.Ecs;
using MainframeEngine.Tests.Physics;

namespace MainframeEngine.Tests.Terrain;

using Terrain = MainframeEngine.Ecs.Terrain;

/// <summary>Terrains of entities for tests.</summary>
internal static class TerrainHarness
{
    /// <summary>Spawns a terrain and runs the frame that it is there from.</summary>
    /// <param name="h">The harness.</param>
    /// <param name="data">Its data.</param>
    /// <param name="position">The corner of its map.</param>
    /// <param name="look">What else its component says; its data is set here.</param>
    public static TerrainGround AddTerrain(this PhysicsHarness3D h, TerrainData data, Vector3 position = default, Terrain? look = null) =>
        h.AddTerrain(data, out _, position, look);

    /// <inheritdoc cref="AddTerrain(PhysicsHarness3D, TerrainData, Vector3, Terrain?)"/>
    /// <param name="h">The harness.</param>
    /// <param name="data">Its data.</param>
    /// <param name="entity">Its entity.</param>
    /// <param name="position">The corner of its map.</param>
    /// <param name="look">What else its component says; its data is set here.</param>
    public static TerrainGround AddTerrain(this PhysicsHarness3D h, TerrainData data, out Entity entity, Vector3 position = default, Terrain? look = null)
    {
        entity = h.Tree.World.Spawn(new LocalTransform(position), (look ?? new Terrain()) with { Data = ResourceHandle.Of(data) });
        h.Run(1);
        return h.Tree.World.Resource<Terrains>().Of(entity)!;
    }

    /// <summary>A camera for the levels of detail.</summary>
    public static Entity AddEye(this PhysicsHarness3D h, Vector3 position) =>
        h.Tree.World.Spawn(new LocalTransform(position), default(GlobalTransform), new CameraView());

    /// <summary>The entities with a <typeparamref name="T"/>.</summary>
    public static int CountOf<T>(this World world)
        where T : unmanaged
    {
        var count = 0;
        foreach (var chunk in world.Query<T>())
            count += chunk.Count;
        return count;
    }

    /// <summary>Where the plants of a type stand on the map, from every tile of it.</summary>
    public static List<Vector3> PlantsOf(this TerrainGround ground, int type = 0)
    {
        var foliage = ground.Foliage;
        var result = new List<Vector3>();
        for (var tz = 0; tz < foliage.GetTilesPerSide(type); tz++)
        {
            for (var tx = 0; tx < foliage.GetTilesPerSide(type); tx++)
            {
                var tile = foliage.GetTile(type, tx, tz);
                foreach (var t in tile.Multimesh?.Transforms ?? [])
                    result.Add(t.Origin + tile.Origin);
            }
        }

        return result;
    }
}
