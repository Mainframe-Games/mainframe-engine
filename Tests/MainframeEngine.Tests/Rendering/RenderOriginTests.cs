using System.Numerics;

namespace MainframeEngine.Tests.Rendering;

/// <summary>#440: the place GPU positions are relative to, and what the CPU writes for it.</summary>
public sealed class RenderOriginTests
{
    private static readonly Vector3 Far = new(50f * 1024f, 0f, -50f * 1024f);

    [Fact]
    public void TheOriginStaysUntilTheCameraIsAStepAway()
    {
        Assert.Equal(Vector3.Zero, RenderOrigin.Follow(Vector3.Zero, new Vector3(1024f, 5000f, -1024f)));

        var moved = RenderOrigin.Follow(Vector3.Zero, new Vector3(1025f, 5000f, -1700f));
        Assert.Equal(new Vector3(1024f, 0f, -2048f), moved);

        // Going back over the line does not move it again.
        Assert.Equal(moved, RenderOrigin.Follow(moved, new Vector3(1020f, 0f, -1700f)));
        Assert.Equal(moved, RenderOrigin.Follow(moved, new Vector3(1f, 0f, -1100f)));
    }

    [Fact]
    public void AViewFarOutIsTheViewAtHome()
    {
        var offset = new Vector3(3.25f, 6f, -14.5f);
        var forward = Vector3.Normalize(new Vector3(0.3f, -0.4f, -1f));
        var home = new PerspectiveCamera { Position = offset, Forward = forward };
        var far = new PerspectiveCamera { Position = Far + offset, Forward = forward };

        AssertClose(home.ViewMatrix, RenderOrigin.View(far.ViewMatrix, far.Position, Far), 1e-5f);
    }

    [Fact]
    public void ARebasedMatrixGivesTheSamePointTheSamePlace()
    {
        var from = new Vector3(1024f, 0f, 0f);
        var to = new Vector3(2048f, 0f, -1024f);
        var point = new Vector3(1600f, 3f, -500f);
        var view = Matrix4x4.CreateLookTo(new Vector3(1500f, 2f, -480f) - from, -Vector3.UnitZ, Vector3.UnitY);

        var expected = Vector3.Transform(point - from, view);
        var actual = Vector3.Transform(point - to, RenderOrigin.Rebase(view, from, to));

        Assert.True(Vector3.Distance(expected, actual) < 1e-3f, $"{expected} became {actual}");
    }

    [Fact]
    public void ShadowsFarOutArePlannedLikeShadowsAtHome()
    {
        // Unsnapped: the grid the cascades snap to is fixed in the world, so it lies differently under each place.
        var (home, far) = (new ShadowPlanner { StableCascades = false }, new ShadowPlanner { StableCascades = false });
        home.Plan(Lights(Vector3.Zero), Camera(Vector3.Zero), Casters(Vector3.Zero));
        far.Plan(Lights(Far), Camera(Far), Casters(Far), Far);

        Assert.Equal(home.PassCount, far.PassCount);
        for (var i = 0; i < home.PassCount; i++)
        {
            var (expected, actual) = (home.Passes[i], far.Passes[i]);
            AssertClose(expected.ViewProjection, actual.ViewProjection, 1e-4f);

            // Culling stays in the world's coordinates.
            Assert.Equal(Far, actual.Origin);
            if (expected.Kind == ShadowPassKind.Cascade)
                continue;
            Assert.Equal(expected.LightPosition + Far, actual.LightPosition);
            var lit = expected.LightPosition + new Vector3(0.5f, -2f, 0.5f);
            Assert.Equal(expected.Frustum.Contains(lit), actual.Frustum.Contains(lit + Far));
        }
    }

    [Fact]
    public void MovingTheOriginDrawsKeptShadowMapsAgain()
    {
        var planner = new ShadowPlanner();
        var lights = Lights(Vector3.Zero);
        planner.Plan(lights, Camera(Vector3.Zero), Casters(Vector3.Zero));
        var all = planner.PassCount;

        planner.Plan(lights, Camera(Vector3.Zero), Casters(Vector3.Zero), new Vector3(1024f, 0f, 0f));

        Assert.Equal(all, planner.PassCount);
        Assert.All(planner.Passes.ToArray(), p => Assert.Equal(1024f, p.Origin.X));
    }

    [Fact]
    public void LightsFarOutAreWrittenLikeLightsAtHome()
    {
        var home = new byte[LightEnvironment.UboSize];
        var far = new byte[LightEnvironment.UboSize];
        var camera = new Vector3(1f, 2f, 3f);

        Lights(Vector3.Zero).WriteUbo(home, camera, shadows: true, directLights: true);
        Lights(Far).WriteUbo(far, camera + Far, shadows: true, directLights: true, Far);

        Assert.Equal(home, far);
    }

    [Fact]
    public void LightClustersFarOutAreTheOnesAtHome()
    {
        var home = new byte[LightClusters.BufferSize];
        var far = new byte[LightClusters.BufferSize];
        var (atHome, farOut) = (Camera(Vector3.Zero), Camera(Far));

        var expected = new LightClusters().Build(Lamps(Vector3.Zero), atHome.ViewMatrix, atHome.ProjectionMatrix, home);
        var actual = new LightClusters().Build(Lamps(Far), RenderOrigin.View(farOut.ViewMatrix, farOut.Position, Far), farOut.ProjectionMatrix, far, Far);

        Assert.True(expected > 0);
        Assert.Equal(expected, actual);
        Assert.Equal(home, far);
    }

    private static PerspectiveCamera Camera(Vector3 at) => new()
    {
        Position = at + new Vector3(0f, 3f, 8f),
        Forward = -Vector3.UnitZ,
        AspectRatio = 16f / 9f,
        FieldOfView = 60f,
        Near = 0.1f,
        Far = 500f,
    };

    private static Aabb Casters(Vector3 at) => new(at - new Vector3(20f, 0f, 20f), at + new Vector3(20f, 5f, 20f));

    private static LightEnvironment Lights(Vector3 at)
    {
        var lights = new LightEnvironment();
        lights.AddLight(new DirectionalLight { Direction = Vector3.Normalize(new Vector3(-0.4f, -1f, -0.6f)), CastsShadows = true });
        lights.AddLight(new SpotLight { Position = at + new Vector3(2f, 5f, 0f), Direction = -Vector3.UnitY, Range = 12f, OuterConeAngle = 30f, CastsShadows = true });
        lights.AddLight(new PointLight { Position = at + new Vector3(-2f, 2f, 0f), Range = 8f, CastsShadows = true });
        return lights;
    }

    private static LightEnvironment Lamps(Vector3 at)
    {
        var lights = new LightEnvironment();
        for (var i = 0; i < 12; i++)
            lights.AddLight(new PointLight { Position = at + new Vector3(-6f + i, 1f, -i * 2f), Range = 4f, CastsShadows = false });
        return lights;
    }

    private static void AssertClose(in Matrix4x4 expected, in Matrix4x4 actual, float tolerance)
    {
        for (var row = 0; row < 4; row++)
            for (var column = 0; column < 4; column++)
                Assert.True(MathF.Abs(expected[row, column] - actual[row, column]) <= tolerance, $"[{row}, {column}]: {expected[row, column]} became {actual[row, column]}");
    }
}
