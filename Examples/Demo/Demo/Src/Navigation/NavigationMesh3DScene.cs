using System.Numerics;
using MainframeEngine;
using MainframeEngine.Ecs;
using static Demo.EntityBuild;
using Color = System.Drawing.Color;

namespace Demo;

/// <summary>
/// Navigation Mesh 3D: uneven ground that a grid cannot describe, a floor, a terrace 1.5 m up reached by a ramp, a deck reached by stairs (0.2 m steps, under the climb
/// height), pillars and crates, on a <see cref="WalkableArea3D"/> whose <see cref="NavigationMesh"/> is baked with Recast when the scene is built (saved inline; the Demo's
/// tests check it against a new one). The <see cref="Chaser3D"/> mannequins walk to the clicked surface, up the ramp and the stairs. <see cref="Chase3D"/> has what moves.
/// </summary>
public static class NavigationMesh3DScene
{
    public const int ChaserCount = 6;

    /// <summary>The level's static boxes: centre, size, rotation (degrees about Z), colour.</summary>
    public static readonly (Vector3 Centre, Vector3 Size, float Tilt, Color Color)[] Blocks =
    [
        (new(0, -0.5f, 0), new(24, 1, 16), 0f, Color.FromArgb(78, 90, 112)),          // floor
        (new(7, 0.75f, -3), new(8, 1.5f, 8), 0f, Color.FromArgb(100, 116, 139)),      // terrace
        (new(0.9f, 0.75f, -5.5f), new(4.6f, 0.2f, 2.4f), 20f, Color.FromArgb(148, 163, 184)), // ramp onto it
        (new(-6, 0.6f, 4), new(6, 1.2f, 5), 0f, Color.FromArgb(100, 116, 139)),       // deck
        (new(-3, 0.6f, -3), new(1.4f, 1.2f, 1.4f), 0f, Color.FromArgb(148, 163, 184)), // crate
        (new(2, 1, 3), new(1, 2, 1), 0f, Color.FromArgb(148, 163, 184)),               // pillar
        (new(8, 2.5f, -1), new(1, 2, 1), 0f, Color.FromArgb(148, 163, 184)),           // pillar on the terrace
    ];

    public static EntityScene Build()
    {
        using var world = new World();
        var ids = new Dictionary<string, Entity>();
        var models = new List<SceneEntities>();
        Chase3D.SpawnView(world, ids, new Vector3(-3, 15, 15), -46.974937f); // looking at (-3, 0, 1)
        var mesh = new NavigationMesh { AgentRadius = 0.35f, AgentHeight = 1.8f, AgentMaxClimb = 0.3f, CellSize = 0.15f, CellHeight = 0.1f };
        var level = ids["level"] = world.Spawn(new LocalTransform(Vector3.Zero), new WalkableArea3D(ResourceHandle.Of(mesh)));
        for (var i = 0; i < Blocks.Length; i++)
        {
            var (centre, size, tilt, color) = Blocks[i];
            Block($"block{i}", new LocalTransform(centre, Turn(0f, 0f, tilt)), size, color);
        }

        // Stairs up the deck's open side (x = -3): six 0.2 m steps, 0.25 m deep, the top one against the deck, floor in front.
        for (var i = 0; i < 6; i++)
        {
            var height = 0.2f * (i + 1);
            Block($"step{i}", new LocalTransform(new Vector3(-2.875f + (5 - i) * 0.25f, height / 2, 4)), new Vector3(0.25f, height, 2), Color.FromArgb(120, 134, 160));
        }

        if (!GroundBaker.Bake(world, level, out var error))
            throw new InvalidOperationException(error);
        Chase3D.SpawnChasers(
            world, models, ids, new Vector3(8, 1.5f, -5), keepsHeight: true, disc: 0.3f, ChaserCount, static i => new Vector3(-10 + i % 3 * 1.1f, Chase3D.HalfHeight, -6 + i / 3 * 1.1f),
            ring: 0.8f, arrives: 0.35f);
        ids["panel"] = world.Spawn(Panel("Assets/Navigation/navmesh_3d_panel.rml"));
        return EntityScene.FromWorld(world, ids, PlainSky(), models);

        void Block(string id, LocalTransform place, Vector3 size, Color color) // attached, so that it is baked
        {
            ids[id] = Chase3D.Box(world, place, size, color, 0.85f);
            world.Add(ids[id], new Parent(level));
        }
    }
}
