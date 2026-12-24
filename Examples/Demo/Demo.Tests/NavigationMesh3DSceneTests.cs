using System.Numerics;
using MainframeEngine;
using MainframeEngine.Ecs;

namespace Demo.Tests;

/// <summary>Navigation Mesh 3D: the saved mesh is what a bake of the scene gives, and capsules walk up the ramp onto the terrace and up the stairs onto the deck.</summary>
[Collection(nameof(SerialRmlUi))]
public sealed class NavigationMesh3DSceneTests() : CapsuleSceneTest("navmesh_3d", NavigationMesh3DScene.ChaserCount)
{
    [Fact]
    public void TheSavedMeshIsWhatABakeOfTheSceneGives()
    {
        var mesh = Read<WalkableArea3D>("level").Mesh.Value!;
        var saved = mesh.DetourData;
        Assert.True(mesh.PolygonCount > 10);
        Assert.True(GroundBaker.Bake(World, this["level"], out var error), error);
        Assert.Equal(saved, mesh.DetourData);
    }

    [Fact]
    public void CapsulesClimbTheRampAndTheStairs()
    {
        AllArrive(2.0f, 2.4f); // 0.7 m above the 1.5 m terrace
        ClickOn(new Vector3(-6, 1.2f, 3.5f)); // the deck
        AllArrive(1.7f, 2.1f);
    }
}
