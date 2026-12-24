using System.Numerics;
using MainframeEngine.Ecs;
using MainframeEngine.Tests.Physics;

namespace MainframeEngine.Tests.Terrain;

/// <summary>Terrain queries, LOD selection and steady-state frames with a character walking on it allocate nothing.</summary>
[Collection(nameof(SerialAllocationGates))]
public sealed class TerrainAllocationTests
{
    [Fact]
    public void RepeatedQueriesAllocateNothing()
    {
        using var h = new PhysicsHarness3D();
        var data = TerrainData.Create(TerrainProfile.Realistic, 64, 0.5f, 16);
        data.SetHeightsFrom(TerrainDataTests.Hills);
        data.SetWaterDepthFrom((x, _) => x < 4 ? 0.5f : 0f);
        var terrain = h.AddTerrain(data, new Vector3(-32, 0, -32));
        var sink = 0f;

        void Queries()
        {
            for (var n = 0; n < 2000; n++)
            {
                var x = -32 + n * 0.031f;
                var z = -32 + n * 0.017f;
                sink += terrain.HeightAt(x, z) + terrain.NormalAt(x, z).Y + terrain.SmoothNormalAt(x, z).Y;
                sink += terrain.SurfaceAt(x, z) + terrain.LayerWeightAt(0, x, z) + terrain.WaterDepthAt(x, z) + terrain.UserChannelAt(1, x, z);
                if (terrain.Raycast(new Vector3(x, 30, z), new Vector3(0.3f, -1, 0.2f), 200, out var hit))
                    sink += hit.Distance;
                sink += terrain.Contains(x, z) ? 1 : 0;
            }

            for (var n = 0; n < 50; n++)
                terrain.UpdateLods(new Vector3(n * 3f, 10, n * 2f));
        }

        Queries(); // warm up
        Assert.Equal(0, AllocationGate.SmallestWindow(Queries));
        Assert.True(float.IsFinite(sink));
    }

    [Fact]
    public void SteadyFramesWithACharacterOnTheTerrainAllocateNothing()
    {
        using var h = new PhysicsHarness3D();
        var world = h.Tree.World;
        var data = TerrainData.Create(TerrainProfile.Realistic, 64, 1f, 16);
        data.SetHeightsFrom(TerrainDataTests.Hills);
        var ground = h.AddTerrain(data);
        WalkSystems.AddSystems(h.Tree.Schedules);
        var eye = h.AddEye(new Vector3(10, 20, 10));
        var walker = world.Spawn(new LocalTransform(new Vector3(20, 9, 20)), new Body3D(BodyMode.Kinematic), new Collider3D(new CapsuleShape3D { Radius = 0.4f, Height = 1.8f }),
            new Character3D(), new Walk { Velocity = new Vector3(0.6f, 0, 0.4f) });
        world.Add(walker, default(BodyVelocity3D));
        h.Run(120);

        var frame = 0;
        Assert.Equal(0, AllocationGate.SmallestWindow(() =>
        {
            for (var i = 0; i < 120; i++, frame++)
            {
                world.Get<LocalTransform>(eye).Translation = new Vector3(32 + 40 * MathF.Sin(frame * 0.05f), 25, 32 + 40 * MathF.Cos(frame * 0.05f));
                h.Run(1);
            }
        }));
        var at = world.Read<LocalTransform>(walker).Translation;
        Assert.True(at.X > 21, $"it is at {at}");
        Assert.InRange(at.Y - ground.HeightAt(at.X, at.Z), 0.85f, 1.6f); // it stands on a slope
    }

    [Fact]
    public void PaintingFacetedCellsAllocatesNothing()
    {
        using var h = new PhysicsHarness3D();
        var data = TerrainData.Create(TerrainProfile.Faceted, 64, 2f);
        h.AddTerrain(data);
        _ = data.GetSurfaceTexture(); // the map the Faceted material reads follows every edit
        _ = data.GetUserTexture();
        var cell = new uint[1];
        var n = 0;

        void Paint()
        {
            for (var i = 0; i < 50; i++, n++)
            {
                cell[0] = (uint)(n % 8);
                data.SetCells(TerrainLayers.Surface, 0, new Rect2I(n % 30, 3, 1, 1), cell);
                data.SetCells(TerrainLayers.User, 0, new Rect2I(n % 30, 4, 1, 1), cell);
            }
        }

        Paint();
        h.Run(2);
        Assert.Equal(0, AllocationGate.SmallestWindow(Paint));
    }
}
