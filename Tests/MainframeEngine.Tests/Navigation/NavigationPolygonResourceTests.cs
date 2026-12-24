using System.Numerics;
using MainframeEngine.Ecs;
using static MainframeEngine.Tests.Navigation.NavigationPolygonBuilderTests;

namespace MainframeEngine.Tests.Navigation;

/// <summary>G3.9: <see cref="NavigationPolygon"/> and <see cref="NavigationMesh"/> as a <c>.mfres</c>.</summary>
[Collection(nameof(Scene.SerialResources))]
public sealed class NavigationPolygonResourceTests : IDisposable
{
    private readonly string _project = Path.Combine(Path.GetTempPath(), "mf-navpoly-" + Guid.NewGuid().ToString("N"));
    private readonly AssetDatabase _previous = AssetDatabase.Current;

    public NavigationPolygonResourceTests()
    {
        Directory.CreateDirectory(Path.Combine(_project, AssetDatabase.ContentFolder, "Levels"));
        AssetDatabase.Current = new AssetDatabase(_project);
        ResourceLoader.ClearCache();
    }

    public void Dispose()
    {
        ResourceLoader.ClearCache();
        AssetDatabase.Current = _previous;
        Directory.Delete(_project, recursive: true);
    }

    private static NavigationPolygon Sample()
    {
        var polygon = new NavigationPolygon { AgentRadius = 4f, BakingRect = new Rect2(0, 0, 100, 50), ParsedCollisionMask = 5 };
        polygon.AddOutline(Box(0, 0, 100, 50));
        polygon.AddOutline(Box(40, 10, 60, 40));
        polygon.MakePolygonsFromOutlines();
        return polygon;
    }

    private static void AssertSame(NavigationPolygon expected, NavigationPolygon actual)
    {
        Assert.Equal(expected.Vertices, actual.Vertices);
        Assert.Equal(expected.Polygons.Length, actual.Polygons.Length);
        for (var i = 0; i < expected.Polygons.Length; i++)
            Assert.Equal(expected.Polygons[i], actual.Polygons[i]);
        Assert.Equal(expected.Outlines.Length, actual.Outlines.Length);
        for (var i = 0; i < expected.Outlines.Length; i++)
            Assert.Equal(expected.Outlines[i], actual.Outlines[i]);
        Assert.Equal(expected.AgentRadius, actual.AgentRadius);
        Assert.Equal(expected.BakingRect, actual.BakingRect);
        Assert.Equal(expected.ParsedCollisionMask, actual.ParsedCollisionMask);
    }

    [Fact]
    public void AResourceFileLoadsBack()
    {
        var polygon = Sample();
        ResourceSaver.Save(polygon, "Assets/Levels/room.mfres");
        ResourceLoader.ClearCache();
        var loaded = ResourceLoader.Load<NavigationPolygon>("Assets/Levels/room.mfres");
        AssertSame(polygon, loaded);
        loaded.Release();
    }

    [Fact]
    public void ABaked3DNavigationMeshLoadsBackAndQueries()
    {
        // G3.12: a NavigationMesh with its Detour tile as a .mfres; the loaded copy answers the same path.
        using var world = new World();
        var mesh = new NavigationMesh { CellSize = 0.2f, CellHeight = 0.1f, AgentRadius = 0.3f };
        var area = world.Spawn(LocalTransform.Identity, new WalkableArea3D(ResourceHandle.Of(mesh)));
        world.Spawn(new LocalTransform(new Vector3(0, -0.5f, 0)), new Parent(area), new Body3D(BodyMode.Static), new Collider3D(new BoxShape3D { Size = new Vector3(8, 1, 8) }));
        Assert.True(GroundBaker.Bake(world, area, out var error), error);
        ResourceSaver.Save(mesh, "Assets/Levels/level.mfres");
        ResourceLoader.ClearCache();
        var loaded = ResourceLoader.Load<NavigationMesh>("Assets/Levels/level.mfres");
        Assert.Equal(mesh.DetourData, loaded.DetourData);
        Assert.Equal(mesh.Vertices, loaded.Vertices);
        Assert.Equal(0.3f, loaded.AgentRadius);
        var runtime = new DetourMesh3D();
        Assert.True(runtime.Load(loaded, Transform3D.Identity, out error), error);
        var path = new NavigationPath3D();
        Assert.Equal(GridPathStatus.Found, runtime.FindPath(new Vector3(-3, 0, -3), new Vector3(3, 0, 3), true, NavigationPathPostprocessing.CorridorFunnel, path, new MapMesh3D()));
        Assert.Equal(2, path.Count);
        loaded.Release();
    }
}
