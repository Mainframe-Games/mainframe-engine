using System.Numerics;
using Color = System.Drawing.Color;
using MainframeEngine;
using MainframeEngine.Ecs;
using static Demo.EntityBuild;

namespace Demo;

/// <summary>The physical sky with a day-night cycle, drifting clouds and their shadows on the ground (ADR 0297).</summary>
public static class SkyCloudsScene
{
    public static EntityScene Build()
    {
        using var world = new World();
        var sun = world.Spawn(new LocalTransform(), new DirectionalLightSource());
        var moon = world.Spawn(new LocalTransform(), new DirectionalLightSource());
        var ids = new Dictionary<string, Entity>
        {
            ["camera"] = world.Spawn(new LocalTransform(new(0, 40, 150)), new CameraView { Fov = 70f, Far = 60000f }, new OrbitView { Radius = 150f, Height = 40f, Target = new(0, 25, 0), DegreesPerSecond = 2f }),
            ["sun"] = sun,
            ["moon"] = moon,
            ["day"] = world.Spawn(new DayCycle(sun, moon) { TimeOfDay = SkyClouds.StartHour }),
            ["ground"] = world.Spawn(new LocalTransform(), Rough(new PlaneMesh { Size = new Vector2(20000, 20000) }, Color.FromArgb(96, 128, 82), 0.95f)),
            ["panel"] = world.Spawn(Panel("Assets/SkyClouds/panel.rml"), new SkyPanel()),
        };
        for (var i = 0; i < 6; i++)
        {
            var angle = i * MathF.Tau / 6f;
            var height = 4f + 3f * (i % 3);
            ids[$"pillar{i}"] = world.Spawn(
                new LocalTransform(Rounded(new Vector3(MathF.Cos(angle) * 45f, height * 1.5f, MathF.Sin(angle) * 45f))),
                Rough(new BoxMesh { Size = new Vector3(8f, height * 3f, 8f) }, Color.FromArgb(200, 196, 186), 0.8f));
        }

        return EntityScene.FromWorld(world, ids, new SceneEnvironment
        {
            Sky = new Sky
            {
                Mode = SkyEnvironmentType.Physical,
                CloudsEnabled = true,
                CloudCoverage = SkyClouds.StartCoverage,
                CloudScale = 700f,
                CloudWindSpeed = SkyClouds.StartWind,
            },
            AmbientSource = AmbientSource.Sky,
            ReflectedLightSource = ReflectedLightSource.Background,
            WindDirection = new Vector3(1f, 0f, 0.3f),
        });
    }

    private static MeshInstance Rough(Mesh mesh, Color color, float roughness) =>
        Shown(mesh, new StandardMaterial3D { AlbedoColor = color, Roughness = roughness });
}
