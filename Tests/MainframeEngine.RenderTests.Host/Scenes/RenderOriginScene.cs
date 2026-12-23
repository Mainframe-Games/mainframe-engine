using System.Numerics;

namespace MainframeEngine.RenderTests.Host.Scenes;

using Color = System.Drawing.Color;

/// <summary>Where <see cref="RenderOriginScene"/> stands and what its positions on the GPU are relative to (<c>--count</c>).</summary>
public enum RenderOriginCase
{
    /// <summary>At the world's origin.</summary>
    Home = 0,

    /// <summary>50 km out, with a render origin near the camera.</summary>
    Far = 1,

    /// <summary>50 km out without one: what the origin is there to prevent.</summary>
    FarWithoutOrigin = 2,

    /// <summary>1 km out, where the camera passes the distance at which the origin moves.</summary>
    Passing = 3,

    /// <summary>The same way without a render origin.</summary>
    PassingWithoutOrigin = 4,
}

/// <summary>
/// #440: the same scene in different places of the world, to look the same in each: batched and moving meshes, a multimesh, Blinn-Phong
/// and PBR, and a shadowed sun, spot and point light beside clustered ones. Every position is a multiple of 1/64 m, which a float
/// still has 50 km out, so all differences come from rendering.
/// </summary>
public sealed class RenderOriginScene(HostOptions host) : ShadowSceneBase(host)
{
    /// <summary>The frame to capture; <see cref="RenderOriginCase.Passing"/> moves the render origin in this frame.</summary>
    public const uint Captured = 12;

    private const float CameraStep = 0.125f; // a frame

    private MeshInstance3D _mover = null!;

    private RenderOriginCase Case => (RenderOriginCase)Host.Count;

    private bool Passes => Case is RenderOriginCase.Passing or RenderOriginCase.PassingWithoutOrigin;

    protected override bool HasSky => false;

    protected override void Build(Node3D scene)
    {
        Servers.Render!.FollowsCamera = Case is RenderOriginCase.Far or RenderOriginCase.Passing;
        scene.Position = Case switch
        {
            RenderOriginCase.Far or RenderOriginCase.FarWithoutOrigin => new Vector3(50f * 1024f, 0f, -50f * 1024f),
            RenderOriginCase.Passing or RenderOriginCase.PassingWithoutOrigin => new Vector3(1024f - (Captured - 1) * CameraStep, 0f, 0f),
            _ => Vector3.Zero,
        };

        Camera.Position = new Vector3(0f, 6f, 14f);
        Camera.RotationDegrees = new Vector3(-20f, 0f, 0f);
        Camera.Far = 300f;
        Environment.AmbientColor = new Vector3(0.05f, 0.05f, 0.06f);

        scene.AddChild(new MeshInstance3D { Name = "Floor", Mesh = new PlaneMesh { Size = new Vector2(64f, 64f) }, MaterialOverride = Plain(190, 190, 185) });
        var box = new BoxMesh();
        var painted = Plain(210, 120, 60, 0.5f);
        var metal = new StandardMaterial3D { AlbedoColor = Color.FromArgb(255, 200, 200, 210), Roughness = 0.35f, Metallic = 0.6f };
        for (var i = 0; i < 24; i++)
            scene.AddChild(new MeshInstance3D
            {
                Name = $"Box{i}",
                Position = new Vector3(-10f + i % 8 * 3f, 0.5f, 4f - i / 8 * 5f),
                Mesh = box,
                MaterialOverride = i % 2 == 0 ? painted : metal,
            });

        var posts = new MultiMesh { Mesh = new BoxMesh { Size = new Vector3(0.25f, 2.5f, 0.25f) }, InstanceCount = 12 };
        for (var i = 0; i < 12; i++)
            posts.SetInstanceTransform(i, new Transform3D(Basis.Identity, new Vector3(-11f + i * 2f, 1.25f, -9f)));
        scene.AddChild(new MultiMeshInstance3D { Name = "Posts", Multimesh = posts, MaterialOverride = Plain(90, 140, 90) });

        _mover = new MeshInstance3D { Name = "Mover", Mesh = new SphereMesh(), MaterialOverride = metal };
        scene.AddChild(_mover);

        scene.AddChild(Sun(new Vector3(-0.5f, -1f, -0.4f), 0.5f));
        scene.AddChild(Aim(new SpotLight3D
        {
            Name = "Spot", Position = new Vector3(-6f, 6f, 2f), Color = new Vector3(1f, 0.8f, 0.5f), Energy = 3f, Range = 14f,
            OuterConeAngle = 30f, InnerConeAngle = 20f, CastsShadows = true,
        }, new Vector3(0.1f, -1f, -0.2f)));
        scene.AddChild(new OmniLight3D { Name = "Omni", Position = new Vector3(6f, 3f, 1.5f), Color = new Vector3(0.5f, 0.7f, 1f), Energy = 2f, Range = 9f, CastsShadows = true });
        for (var i = 0; i < 6; i++)
            scene.AddChild(new OmniLight3D
            {
                Name = $"Lamp{i}", Position = new Vector3(-10f + i * 4f, 1.5f, -6f), Color = new Vector3(i % 2, 1f, 0.3f), Energy = 1.5f, Range = 4f, CastsShadows = false,
            });
    }

    protected override void UpdateScene(in GameTime gameTime)
    {
        var frame = Math.Min(gameTime.FrameCount, Captured);
        _mover.Position = new Vector3(-4f + frame * 0.25f, 3f, 5f);
        if (Passes)
            Camera.Position = new Vector3(frame * CameraStep, 6f, 14f);
    }
}
