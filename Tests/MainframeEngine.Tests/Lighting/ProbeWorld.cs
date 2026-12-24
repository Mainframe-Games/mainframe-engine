using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine.Tests.Lighting;

/// <summary>A tree whose entities are baked into light probes.</summary>
internal sealed class ProbeWorld : IDisposable
{
    public SceneTree Tree { get; } = new();

    public World World => Tree.World;

    public LightProbeBakes Bakes => World.Resource<LightProbeBakes>();

    public void Dispose() => Tree.Shutdown();

    public Entity Mesh(Mesh mesh, Vector3 at) => World.Spawn(new LocalTransform(at), new MeshInstance(ResourceHandle.Of(mesh)));

    /// <summary>A square floor in the plane <c>y = height</c>.</summary>
    public Entity Floor(float size, float height = 0f) => Mesh(new PlaneMesh { Size = new Vector2(size) }, new Vector3(0f, height, 0f));

    public Entity Terrain(TerrainData data, Vector3 at) => World.Spawn(new LocalTransform(at), new MainframeEngine.Ecs.Terrain(ResourceHandle.Of(data)));

    public Entity Volume(Vector3 at, Vector3 size, LightProbeBakeSettings settings) =>
        World.Spawn(new LocalTransform(at), new LightProbeBake(ResourceHandle.Of(settings)) { Size = size });

    /// <summary>A day and its sun, which stands where the day has it after the next frame.</summary>
    public Entity Day(float hours, float latitude, int dayOfYear) =>
        World.Spawn(new DayCycle(World.Spawn(LocalTransform.Identity, new DirectionalLightSource()), default) { TimeOfDay = hours, Latitude = latitude, DayOfYear = dayOfYear });

    public LightProbeData Bake(Entity volume) => Bakes.Bake(volume, cancellation: TestContext.Current.CancellationToken).Data;

    /// <summary>What a bake reads from the world as it is now.</summary>
    public ProbeBakeInputs Capture(ProbeBakeSceneBuilder.TerrainCache? terrain = null, ProbeBakeSceneBuilder.SceneCache? cache = null)
    {
        World.PropagateTransforms();
        return ProbeBakeSceneBuilder.Capture(scene => scene.AddWorld(World, default), terrain, cache);
    }

    public void Tick() => Tree.Tick(new GameTime { DeltaTime = 1f / 60f });

    public void TickUntil(Func<bool> done)
    {
        for (var i = 0; i < 20_000 && !done(); i++) // a hang guard
        {
            Thread.Sleep(1);
            Tick();
        }

        Assert.True(done());
    }

    /// <summary>Bakes the probes around a region again, and waits for it.</summary>
    public void Rebake(Entity volume, Aabb region)
    {
        Bakes.Invalidate(volume, region);
        TickUntil(() => !Bakes.IsRebaking(volume));
    }
}
