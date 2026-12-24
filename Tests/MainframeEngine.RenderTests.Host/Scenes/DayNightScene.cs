using System.Numerics;

namespace MainframeEngine.RenderTests.Host.Scenes;

using MainframeEngine.Upgrade;

using Color = System.Drawing.Color;

/// <summary>
/// The day/night cycle (<see cref="DayNightCycle"/>, latitude 40, day 172) over a grey ground with tall boxes on both
/// sides of a west-looking camera, under a physical sky with a low night glow and stars, sky ambient and aerial-perspective
/// height fog (the far row fades into the horizon sky). Fixed exposure (no auto exposure), so night stays dark. The camera
/// looks 15° up with an 80° field of view, so the night moon and the sunset sun share the frame with the horizon.
/// <c>--count</c>: 0 noon (12 h), 1 sunset (19.25 h: the sun 1.7° up in the west-north-west; at 19.5 h it is already
/// 0.8° under the horizon and lights nothing), 2 night (3 h: the moon 49° up in the west; at 0 h it is 73° up, out of a
/// frame that also shows the ground), 3 a day every 2 s from noon (the allocation run).
/// </summary>
public sealed class DayNightScene(HostOptions host) : RenderTestGame(host)
{
    public const float NoonHours = 12f;
    public const float SunsetHours = 19.25f;
    public const float NightHours = 3f;

    protected override void LoadScene()
    {
        var scene = new Node3D { Name = nameof(DayNightScene) };
        var camera = new Camera3D { Name = "Camera", Position = new Vector3(0f, 1.7f, 0f), Fov = 80f, Far = 2000f };
        var pitch = float.DegreesToRadians(15f);
        camera.Rotation = Transform3D.BasisLookingAlong(new Vector3(-MathF.Cos(pitch), MathF.Sin(pitch), 0f), Vector3.UnitY).GetRotation();
        scene.AddChild(camera);

        scene.AddChild(new MeshInstance3D
        {
            Name = "Ground",
            Mesh = new PlaneMesh { Size = new Vector2(2000f, 2000f) },
            MaterialOverride = new StandardMaterial3D { AlbedoColor = Color.FromArgb(255, 150, 150, 150), Roughness = 0.9f },
        });

        // Near boxes on both sides (south on the left, north on the right) and a far row the fog fades into the sky.
        var white = new StandardMaterial3D { AlbedoColor = Color.FromArgb(255, 225, 225, 220), Roughness = 0.8f };
        var green = new StandardMaterial3D { AlbedoColor = Color.FromArgb(255, 120, 190, 130), Roughness = 0.8f };
        ReadOnlySpan<Vector4> boxes = // x, z, width, height
        [
            new(-14f, 9f, 3f, 8f), new(-26f, 14f, 4f, 12f), new(-40f, 8f, 3f, 6f),
            new(-30f, -22f, 4f, 10f), new(-46f, -16f, 3f, 14f), new(-60f, -40f, 5f, 9f),
            new(-180f, -40f, 12f, 30f), new(-240f, 30f, 14f, 40f), new(-320f, -10f, 16f, 50f), new(-420f, 60f, 20f, 45f),
        ];
        for (var i = 0; i < boxes.Length; i++)
        {
            var b = boxes[i];
            scene.AddChild(new MeshInstance3D
            {
                Name = $"Box{i}",
                Position = new Vector3(b.X, b.W / 2f, b.Y),
                Mesh = new BoxMesh { Size = new Vector3(b.Z, b.W, b.Z) },
                MaterialOverride = i % 2 == 0 ? white : green,
            });
        }

        // The environment before the cycle: the cycle reads the world's environment when it is ready.
        scene.AddChild(new WorldEnvironment
        {
            Name = "Environment",
            Sky = new Sky { Mode = SkyEnvironmentType.Physical, NightSkyEnergy = 0.1f, StarsEnergy = 8f },
            AmbientSource = AmbientSource.Sky,
            FogEnabled = true,
            FogDensity = 0.007f,
            FogHeight = 0f,
            FogHeightDensity = 0.02f,
            FogAerialPerspective = 1f,
        });
        scene.AddChild(new DayNightCycle
        {
            Name = "Cycle",
            Latitude = 40f,
            DayOfYear = 172,
            TimeOfDay = Host.Count switch { 1 => SunsetHours, 2 => NightHours, _ => NoonHours },
            DayLengthSeconds = Host.Count == 3 ? 2f : 0f,
            MoonEnergy = 0.6f,
        });
        Show(scene);
    }

    protected override void UpdateScene(in GameTime gameTime)
    {
    }

    protected override void DisposeScene()
    {
    }
}
