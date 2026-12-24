using System.Numerics;
using MainframeEngine;
using MainframeEngine.Ecs;
using static Demo.EntityBuild;
using Color = System.Drawing.Color;

namespace Demo;

/// <summary>
/// Spatial surface shaders on meshes (ADRs 0205, 0237): a procedural ground computed from the world position
/// (<c>Assets/Shaders/ground.slang</c>), fungal stalks in one <see cref="MultiMeshInstance"/> swaying with their shadows
/// (<c>sway.slang</c>, out of step by <c>instanceCustom</c>), and props dissolving with a glowing edge and a hit flash
/// (<c>dissolve.slang</c>), under a shadowed sun and a warm omni light. <see cref="ShaderShowSystems"/> drives the parameters.
/// </summary>
public static class ShadersScene
{
    /// <summary>The dissolving props: name, mesh, position, colour (sRGB), phase of the dissolve cycle.</summary>
    public static readonly (string Name, Func<Mesh> Mesh, Vector3 Position, Color Color, float Phase)[] Props =
    [
        ("crate", () => new BoxMesh { Size = new Vector3(1.3f) }, new Vector3(1.2f, 0.65f, 0.6f), Color.FromArgb(196, 140, 84), 0f),
        ("pod", () => new SphereMesh { Radius = 0.8f, Height = 1.6f, RadialSegments = 48, Rings = 24 }, new Vector3(3.4f, 0.8f, -1.2f), Color.FromArgb(110, 150, 220), 0.33f),
        ("pillar", () => new CylinderMesh { TopRadius = 0.45f, BottomRadius = 0.55f, Height = 2.4f, RadialSegments = 32 }, new Vector3(-0.6f, 1.2f, -2.4f), Color.FromArgb(170, 176, 190), 0.66f),
    ];

    public static EntityScene Build()
    {
        using var world = new World();
        var lamp = new Vector3(2.6f, 1.6f, 2.4f);
        var ids = new Dictionary<string, Entity>
        {
            ["camera"] = world.Spawn(new LocalTransform(new(0.5f, 4.6f, 10.5f), Turn(-19.057703f, 0)), new CameraView { Fov = 50f }), // looks at (0.5, 0.8, -0.5)
            ["sun"] = world.Spawn(new LocalTransform(default, Turn(-50, -35)), new DirectionalLightSource { Color = new(1f, 0.95f, 0.86f), Energy = 1.4f, Shadow = new() { Casts = true } }),
            ["lamp"] = world.Spawn(new LocalTransform(lamp), new OmniLightSource { Color = new(1f, 0.6f, 0.3f), Energy = 3f, Range = 6f, Shadow = new() { Casts = true } }),
            // One material whose albedo is a function of the world position only.
            ["ground"] = world.Spawn(new LocalTransform(), Shown(new PlaneMesh { Size = new Vector2(60, 60) }, Shaded("ground"))),
            ["stalks"] = world.Spawn(new LocalTransform(), new MultiMeshInstance(ResourceHandle.Of(Stalks()), ResourceHandle.Of<Material>(Shaded("sway"))), new Swaying()),
            ["panel"] = world.Spawn(Panel("Assets/Shaders/panel.rml"), new ShaderPanel()),
        };

        // One dissolve material each (their progress differs).
        foreach (var (name, mesh, position, color, phase) in Props)
        {
            var material = Shaded("dissolve");
            material.SetShaderParameter("base_color", new Vector4(color.R / 255f, color.G / 255f, color.B / 255f, 1f));
            ids[name] = world.Spawn(new LocalTransform(position), Shown(mesh(), material), new Dissolving { Phase = phase });
        }

        return EntityScene.FromWorld(world, ids, PlainSky());
    }

    private static ShaderMaterial Shaded(string shader) => new() { Shader = ResourceLoader.Load<Shader>($"Assets/Shaders/{shader}.slang") };

    // Each stalk with a phase and a cap colour as custom data.
    private static MultiMesh Stalks()
    {
        var stalks = new MultiMesh
        {
            Mesh = new CylinderMesh { TopRadius = 0.07f, BottomRadius = 0.12f, Height = 2.4f, RadialSegments = 12, Rings = 10, CapTop = false, CapBottom = false },
            UseCustomData = true,
            InstanceCount = 14,
        };
        Vector3[] caps = [new(0.95f, 0.35f, 0.65f), new(0.35f, 0.8f, 0.95f), new(0.98f, 0.82f, 0.3f)];
        for (var i = 0; i < stalks.InstanceCount; i++)
        {
            stalks.SetInstanceTransform(i, new Transform3D(Basis.Identity, new Vector3(-6.4f + i * 0.42f, 1.2f, -2.6f + (i * 7 % 5) * 0.55f)));
            stalks.SetInstanceCustomData(i, new Vector4(i * 0.137f % 1f, caps[i % caps.Length].X, caps[i % caps.Length].Y, caps[i % caps.Length].Z));
        }

        return stalks;
    }
}
