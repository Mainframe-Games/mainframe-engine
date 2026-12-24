using System.Numerics;

namespace MainframeEngine.RenderTests.Host.Scenes;

using MainframeEngine.Upgrade;

using Color = System.Drawing.Color;

/// <summary>Where <see cref="RenderOriginScene"/> stands and what its positions on the GPU are relative to (<c>--count</c>).</summary>
public enum RenderOriginCase
{
    /// <summary>Near the world's origin, with the axes of the grid out of sight.</summary>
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
/// and PBR, a game's own shaders, everything with a renderer of its own (Spine, text, particles, decals, lines, gizmos, the grid), and a shadowed sun, spot and point light beside clustered ones. Every position is a multiple of 1/64 m, which a float
/// still has 50 km out, so all differences come from rendering.
/// </summary>
public sealed class RenderOriginScene(HostOptions host) : ShadowSceneBase(host)
{
    /// <summary>The frame to capture; <see cref="RenderOriginCase.Passing"/> moves the render origin in this frame.</summary>
    public const uint Captured = 12;

    private const float CameraStep = 0.125f; // a frame

    private static readonly Vector3 Near = new(200f, 0f, -200f);

    private MeshInstance3D _mover = null!;

    private RenderOriginCase Case => (RenderOriginCase)Host.Count;

    private bool Passes => Case is RenderOriginCase.Passing or RenderOriginCase.PassingWithoutOrigin;

    protected override bool HasSky => false;

    protected override void Build(Node3D scene)
    {
        Servers.Render!.FollowsCamera = Case is RenderOriginCase.Far or RenderOriginCase.Passing;
        // The texels of a shadow map are fixed in the world, so its edges are not the same 50 km away. Unsnapped, they are.
        if (!Passes && Servers.Render.Shadows is { } shadows)
            shadows.StableCascades = false;
        scene.Position = Case switch
        {
            RenderOriginCase.Far or RenderOriginCase.FarWithoutOrigin => Near + new Vector3(50f * 1024f, 0f, -50f * 1024f),
            RenderOriginCase.Passing or RenderOriginCase.PassingWithoutOrigin => new Vector3(1024f - (Captured - 1) * CameraStep, 0f, 0f),
            _ => Near,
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

        AddThingsWithTheirOwnRenderer(scene);

        _mover = new MeshInstance3D { Name = "Mover", Mesh = new SphereMesh(), MaterialOverride = metal };
        scene.AddChild(_mover);

        scene.AddChild(Sun(new Vector3(-0.5f, -1f, -0.4f), 0.5f));
        scene.AddChild(Aim(new SpotLight3D
        {
            Name = "Spot",
            Position = new Vector3(-6f, 6f, 2f),
            Color = new Vector3(1f, 0.8f, 0.5f),
            Energy = 3f,
            Range = 14f,
            OuterConeAngle = 30f,
            InnerConeAngle = 20f,
            CastsShadows = true,
        }, new Vector3(0.1f, -1f, -0.2f)));
        scene.AddChild(new OmniLight3D { Name = "Omni", Position = new Vector3(6f, 3f, 1.5f), Color = new Vector3(0.5f, 0.7f, 1f), Energy = 2f, Range = 9f, CastsShadows = true });
        for (var i = 0; i < 6; i++)
            scene.AddChild(new OmniLight3D
            {
                Name = $"Lamp{i}",
                Position = new Vector3(-10f + i * 4f, 1.5f, -6f),
                Color = new Vector3(i % 2, 1f, 0.3f),
                Energy = 1.5f,
                Range = 4f,
                CastsShadows = false,
            });
    }

    private void AddThingsWithTheirOwnRenderer(Node3D scene)
    {
        scene.AddChild(new Grid3D { Name = "Grid", Style = GridStyle.Analytic, Position = new Vector3(0f, 0.015625f, 0f) });
        scene.AddChild(new Label3D { Name = "Label", Position = new Vector3(0f, 4f, -4f), Text = "50 km", FontSize = 160, OutlineSize = 20 });
        scene.AddChild(new SpineNode { Name = "Spine", Folder = "Assets/Models/Spine/SpineBoy", Animation = "idle", Position = new Vector3(4.5f, 0f, 6f), SpineScale = 0.005f });
        scene.AddChild(new Decal { Name = "Decal", Position = new Vector3(2f, 0f, 7f), Size = new Vector3(3f, 1f, 3f), TextureAlbedo = Checks() });
        // Particles in world coordinates move in steps of 4 mm at 50 km, on the CPU already, so those cases keep them local.
        // Whatever a game's shader reads is in the world, but the mesh does not go through those coordinates.
        var surface = Plain(120, 150, 210);
        surface.NextPass = new ShaderMaterial { Shader = Shader.Load(ContentPaths.Resolve("Assets/Shaders/spatial_rim.slang")) };
        scene.AddChild(new MeshInstance3D { Name = "Rim", Position = new Vector3(-6.5f, 1f, 7f), Mesh = new SphereMesh(), MaterialOverride = surface });
        scene.AddChild(new MeshInstance3D
        {
            Name = "GameShader",
            Position = new Vector3(7.5f, 1f, 7f),
            Mesh = new SphereMesh(),
            MaterialOverride = new ShaderMaterial { Shader = Shader.Load(ContentPaths.Resolve("Assets/Shaders/spatial_two_sided.slang")) },
        });
        scene.AddChild(new GpuParticles3D
        {
            Name = "Particles",
            Position = new Vector3(-3f, 2f, 7f),
            LocalCoords = !Passes,
            Amount = 24,
            Lifetime = 2f,
            Preprocess = 2f,
            UseFixedSeed = true,
            Seed = 7,
            DrawPass1 = new QuadMesh { Size = new Vector2(0.25f, 0.25f) },
            MaterialOverride = new StandardMaterial3D { ShadingMode = ShadingMode.Unshaded, VertexColorUseAsAlbedo = true, BillboardMode = BillboardMode.Particles },
            ProcessMaterial = new ParticleProcessMaterial { Spread = 45f, InitialVelocityMin = 1f, InitialVelocityMax = 2f, Gravity = new Vector3(0f, -1f, 0f), Color = new Vector4(1f, 0.8f, 0.2f, 1f) },
        });
    }

    private static Texture2D Checks()
    {
        const int size = 32;
        var pixels = new byte[size * size * 4];
        for (var i = 0; i < size * size; i++)
        {
            var on = (i % size / 8 + i / size / 8) % 2 == 0;
            (pixels[i * 4], pixels[i * 4 + 1], pixels[i * 4 + 2], pixels[i * 4 + 3]) = (on ? (byte)230 : (byte)30, 40, on ? (byte)60 : (byte)200, 255);
        }

        return Texture2D.FromPixels(size, size, pixels);
    }

    protected override void UpdateScene(in GameTime gameTime)
    {
        var frame = Math.Min(gameTime.FrameCount, Captured);
        _mover.Position = new Vector3(-4f + frame * 0.25f, 3f, 5f);
        if (Passes)
            Camera.Position = new Vector3(frame * CameraStep, 6f, 14f);

        var corner = Scene.Position + new Vector3(-9f, 0.125f, 8f);
        Tree.Root.DebugLines.AddLine(corner, corner + new Vector3(18f, 3f, 0f), new Vector4(1f, 0f, 1f, 1f));
        Tree.Root.Gizmos.Line(corner, corner + new Vector3(18f, 1f, 0f), new Vector4(0f, 1f, 1f, 1f), 3f);
    }
}
