using System.Numerics;
using MainframeEngine.Upgrade;

namespace MainframeEngine.RenderTests.Host.Scenes;

using Color = System.Drawing.Color;

/// <summary>
/// <c>far-horizon</c>: thin tilted green bars 200 km away before a red wall at 400 km, with the near plane at 5 cm and the far plane at 2,000 km. A
/// projection whose depth is one minus the standard one has nothing left to tell them apart, and view depths past 65,504 m do not fit in the half
/// float of TAA's history. A still camera.
/// </summary>
public sealed class FarHorizonScene(HostOptions host) : RenderTestGame(host)
{
    private const float Distance = 200_000f;

    protected override void LoadScene()
    {
        var scene = new Node3D { Name = nameof(FarHorizonScene) };
        scene.AddChild(new Camera3D { Name = "Camera", Fov = 60f, Near = 0.05f, Far = 2_000_000f });
        scene.AddChild(new MeshInstance3D
        {
            Name = "Wall",
            Position = new Vector3(0f, 0f, -2f * Distance),
            Mesh = new BoxMesh { Size = new Vector3(8f * Distance, 8f * Distance, 1f) },
            MaterialOverride = Flat(Color.FromArgb(200, 40, 40)),
        });
        float[] angles = [1.5f, 3.5f, 6f, 9f, 14f];
        for (var i = 0; i < angles.Length; i++)
        {
            scene.AddChild(new MeshInstance3D
            {
                Name = $"Bar{i}",
                Position = new Vector3(0f, (i - 2) * 0.2f * Distance, -Distance),
                RotationDegrees = new Vector3(0f, 0f, angles[i]),
                Mesh = new BoxMesh { Size = new Vector3(1.2f * Distance, 0.03f * Distance, 1f) },
                MaterialOverride = Flat(Color.FromArgb(40, 200, 40)),
            });
        }

        Show(scene);
    }

    protected override void UpdateScene(in GameTime gameTime)
    {
    }

    protected override void DisposeScene()
    {
    }

    private static StandardMaterial3D Flat(Color color) => new() { ShadingMode = ShadingMode.Unshaded, AlbedoColor = color };
}
