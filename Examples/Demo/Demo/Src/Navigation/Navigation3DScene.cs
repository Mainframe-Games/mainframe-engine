using System.Numerics;
using MainframeEngine;
using MainframeEngine.Ecs;
using static Demo.EntityBuild;
using Color = System.Drawing.Color;

namespace Demo;

/// <summary>
/// Navigation A* 3D: a courtyard of walls on a 24 × 16 m floor, a <see cref="WalkableGrid3D"/> of half-metre cells on it (saved inline, written by code as a bake of the walls
/// gives them; the Demo's tests check it against one), and eight <see cref="Chaser3D"/> mannequins whose <see cref="PathAgent3D"/>s lead them to the clicked point.
/// <see cref="Chase3D"/> has what moves.
/// </summary>
public static class Navigation3DScene
{
    public const int ChaserCount = 8;
    public const float Cell = 0.5f;
    public const int Columns = 48;
    public const int Rows = 32;
    public const float AgentRadius = 0.35f;

    /// <summary>The grid's corner: the floor is centred on the origin.</summary>
    public static readonly Vector3 Origin = new(-Columns * Cell / 2, 0, -Rows * Cell / 2);

    /// <summary>The walls: centre and size (metres; all 1.5 m tall, axis-aligned).</summary>
    public static readonly (Vector3 Centre, Vector3 Size)[] Walls =
    [
        (new(-6, 0.75f, -2.5f), new(0.6f, 1.5f, 9)),
        (new(-1, 0.75f, 3.5f), new(9, 1.5f, 0.6f)),
        (new(3.5f, 0.75f, -3.5f), new(0.6f, 1.5f, 7)),
        (new(7.5f, 0.75f, 1.5f), new(5, 1.5f, 0.6f)),
        (new(-9.5f, 0.75f, 5), new(3, 1.5f, 0.6f)),
        (new(0, 0.75f, -6), new(2, 1.5f, 2)),
    ];

    public static EntityScene Build()
    {
        using var world = new World();
        var ids = new Dictionary<string, Entity>();
        var models = new List<SceneEntities>();
        Chase3D.SpawnView(world, ids, new Vector3(-4.5f, 16, 15), -49.844f); // looking at (-4.5, 0, 1.5)
        ids["floor"] = Chase3D.Box(world, new LocalTransform(new Vector3(0, -0.5f, 0)), new Vector3(Columns * Cell, 1, Rows * Cell), Color.FromArgb(78, 90, 112), 0.9f);
        for (var i = 0; i < Walls.Length; i++)
            ids[$"wall{i}"] = Chase3D.Box(world, new LocalTransform(Walls[i].Centre), Walls[i].Size, Color.FromArgb(148, 163, 184), 0.8f);

        ids["grid"] = world.Spawn(new LocalTransform(Origin), new WalkableGrid3D(ResourceHandle.Of(BakedData()), new Vector2(Cell)), new GridBake { AgentRadius = AgentRadius });
        Chase3D.SpawnChasers(
            world, models, ids, new Vector3(8, 0, -5), keepsHeight: false, disc: 0.35f, ChaserCount, static i => new Vector3(-11f + i % 4 * 1.2f, Chase3D.HalfHeight, 6.2f + i / 4 * 1.2f),
            ring: 0.9f, arrives: 0.3f);
        ids["panel"] = world.Spawn(Panel("Assets/Navigation/navigation_3d_panel.rml"));
        return EntityScene.FromWorld(world, ids, PlainSky(), models);
    }

    /// <summary>
    /// What a physics bake of the walls gives (a cell is solid when it, grown by the agent radius less 1 mm, overlaps a
    /// wall's footprint), written by code so the scene file needs no physics to generate.
    /// </summary>
    public static NavigationGridData BakedData()
    {
        var grid = new AStarGrid2D { Region = new Rect2I(0, 0, Columns, Rows), CellSize = new Vector2(Cell) };
        grid.Update();
        var grow = AgentRadius - 0.001f;
        for (var z = 0; z < Rows; z++)
        {
            for (var x = 0; x < Columns; x++)
            {
                var minX = Origin.X + x * Cell - grow;
                var maxX = Origin.X + (x + 1) * Cell + grow;
                var minZ = Origin.Z + z * Cell - grow;
                var maxZ = Origin.Z + (z + 1) * Cell + grow;
                foreach (var (centre, size) in Walls)
                {
                    if (maxX > centre.X - size.X / 2 && minX < centre.X + size.X / 2 && maxZ > centre.Z - size.Z / 2 && minZ < centre.Z + size.Z / 2)
                    {
                        grid.SetPointSolid(new Vector2I(x, z), true);
                        break;
                    }
                }
            }
        }

        return NavigationGridData.FromGrid(grid, NavigationGridSource.Physics);
    }
}
