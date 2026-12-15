using Color = System.Drawing.Color;
using System.Numerics;
using MainframeEngine;
using static Demo.DemoBuild;

namespace Demo;

/// <summary>The physical sky with a day-night cycle, drifting clouds and their shadows on the ground (ADR 0297).</summary>
public static class SkyCloudsScene
{
    public static Node Build()
    {
        var root = new Node3D { Name = "sky_clouds" };
        Add(root, root, new OrbitCamera
        {
            Name = "Camera", Current = true, Radius = 150f, Height = 40f, Target = new Vector3(0, 25f, 0), Fov = 70f,
            DegreesPerSecond = 2f, Far = 60000f,
        });
        Add(root, root, new WorldEnvironment
        {
            Name = "Environment",
            Sky = new Sky
            {
                Mode = SkyEnvironmentType.Physical,
                CloudsEnabled = true,
                CloudCoverage = 0.4f,
                CloudScale = 700f,
                CloudWindSpeed = 40f,
            },
            AmbientSource = AmbientSource.Sky,
            ReflectedLightSource = ReflectedLightSource.Background,
            WindDirection = new Vector3(1f, 0f, 0.3f),
        });
        Add(root, root, new DayNightCycle { Name = "Cycle", Latitude = 40f, DayOfYear = 172, TimeOfDay = 9.5f, DayLengthSeconds = 0f });

        var ground = new StandardMaterial3D { AlbedoColor = Color.FromArgb(96, 128, 82), Roughness = 0.95f };
        Add(root, root, new MeshInstance3D { Name = "Ground", Mesh = new PlaneMesh { Size = new Vector2(20000, 20000) }, MaterialOverride = ground });
        var stone = new StandardMaterial3D { AlbedoColor = Color.FromArgb(200, 196, 186), Roughness = 0.8f };
        for (var i = 0; i < 6; i++)
        {
            var angle = i * MathF.Tau / 6f;
            var height = 4f + 3f * (i % 3);
            Add(root, root, new MeshInstance3D
            {
                Name = $"Pillar{i}",
                Mesh = new BoxMesh { Size = new Vector3(8f, height * 3f, 8f) },
                MaterialOverride = stone,
                Position = new Vector3(MathF.Cos(angle) * 45f, height * 1.5f, MathF.Sin(angle) * 45f),
            });
        }

        var ui = Add(root, root, new UiLayer { Name = "Ui", Layer = 10 });
        Add(root, ui, new SkyCloudsPanel { Name = "Panel" });
        return root;
    }
}
