using System.Numerics;

namespace MainframeEngine.RenderTests.Host.Scenes;

using MainframeEngine.Upgrade;

using Color = System.Drawing.Color;

/// <summary>
/// <c>depth-precision</c> (ADR 0288): a 100 m red wall 1.5 km away with a 40 m green panel 2 cm in front of it, both
/// turned 50° so their depth varies across the screen, seen through a 4° lens with a 0.05 m near plane. Standard depth
/// cannot tell the two apart at that distance (they z-fight); reversed depth can. Unshaded, no post effects: the test
/// counts red pixels inside the panel.
/// </summary>
public sealed class DepthPrecisionScene(HostOptions host) : RenderTestGame(host)
{
    public const float Distance = 1500f, Gap = 0.02f, PanelSize = 40f, WallSize = 100f, Turn = 50f, Fov = 4f;

    protected override void LoadScene()
    {
        var scene = new Node3D { Name = nameof(DepthPrecisionScene) };
        scene.AddChild(new Camera3D { Name = "Camera", Fov = Fov, Near = 0.05f, Far = 5000f });

        var stand = new Node3D
        {
            Name = "Stand",
            Position = new Vector3(0, 0, -Distance),
            Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, Turn * MathF.PI / 180f),
        };
        scene.AddChild(stand);
        // The wall's front face and the panel's back face lie in the stand's z = 0 plane; the panel's front is Gap in front.
        stand.AddChild(new MeshInstance3D
        {
            Name = "Wall",
            Position = new Vector3(0, 0, -0.5f),
            Mesh = new BoxMesh { Size = new Vector3(WallSize, WallSize, 1f) },
            MaterialOverride = Flat(Color.FromArgb(255, 200, 40, 40)),
        });
        stand.AddChild(new MeshInstance3D
        {
            Name = "Panel",
            Position = new Vector3(0, 0, Gap / 2f),
            Mesh = new BoxMesh { Size = new Vector3(PanelSize, PanelSize, Gap) },
            MaterialOverride = Flat(Color.FromArgb(255, 40, 200, 40)),
        });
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
