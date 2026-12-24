using Color = System.Drawing.Color;
using System.Numerics;
using MainframeEngine;
using MainframeEngine.Ecs;
using static Demo.EntityBuild;

namespace Demo;

/// <summary>Primitives, glass, emissive lamps, a glTF model, panoramic sky, cascaded + spot shadows, orbit camera. <see cref="Basic3D"/> has the controls.</summary>
public static class Basic3DScene
{
    public static EntityScene Build()
    {
        using var world = new World();
        var ids = new Dictionary<string, Entity>
        {
            ["camera"] = world.Spawn(
                new LocalTransform(new(0, 2.4f, 9.2f)), new CameraView { Fov = 48f }, new OrbitView { Radius = 9.2f, Height = 2.4f, Target = new Vector3(0, 1.3f, 0) }, new Basic3DView()),
        };

        Add("plinth", new CylinderMesh { TopRadius = 6f, BottomRadius = 6.2f, Height = 0.4f, RadialSegments = 96 }, Lit(Color.FromArgb(88, 98, 128), shininess: 96f), new(0, -0.2f, 0));
        Add("floor", new PlaneMesh { Size = new Vector2(600, 600) }, Lit(Color.FromArgb(46, 66, 90), shininess: 8f), new(0, -0.4f, 0));

        // A ring of primitives with distinct materials.
        Add("box", new BoxMesh { Size = new Vector3(1.4f) }, Lit(Color.FromArgb(232, 93, 63)), new(3.2f, 0.7f, 0), turn: 25f);
        Add("sphere", new SphereMesh { Radius = 0.8f, Height = 1.6f, RadialSegments = 64, Rings = 32 }, Lit(Color.FromArgb(70, 140, 240), shininess: 128f), new(-3.2f, 0.8f, 0));
        Add("capsule", new CapsuleMesh { Radius = 0.5f, Height = 2f }, Lit(Color.FromArgb(250, 204, 21)), new(0, 1f, 3.2f));
        Add("column", new CylinderMesh { TopRadius = 0.45f, BottomRadius = 0.6f, Height = 3f }, Lit(Color.FromArgb(226, 232, 240)), new(0, 1.5f, -3.2f));
        Add("glass", new SphereMesh { Radius = 0.8f, Height = 1.6f, RadialSegments = 64, Rings = 32 },
            new StandardMaterial3D { ShadingMode = ShadingMode.BlinnPhong, AlbedoColor = Color.FromArgb(90, 180, 220, 255), Transparency = AlphaMode.Blend, Shininess = 256f, Specular = 2f },
            new(-2.9f, 0.8f, 3.5f));
        Add("lamp", new CapsuleMesh { Radius = 0.25f, Height = 1.2f },
            new StandardMaterial3D { AlbedoColor = Color.FromArgb(255, 120, 30), EmissionColor = Color.FromArgb(255, 170, 80), EmissionEnergy = 1.2f, ShadingMode = ShadingMode.Unshaded },
            new(-2.3f, 0.6f, -2.3f));

        var model = ResourceLoader.Load<EntityScene>("Assets/Models/TestModel/test_model.gltf").Spawn(world);
        ids["model"] = model.All[0];
        world.Get<LocalTransform>(model.All[0]).Translation = new Vector3(0, 0.05f, 0);

        ids["sun"] = world.Spawn(
            Aimed(new(6, 10, 4), Vector3.Zero), new DirectionalLightSource { Color = new Vector3(1f, 0.95f, 0.86f), Energy = 1.8f, ShadowCascades = 3 }, new Switched { Energy = 1.8f });
        ids["blue"] = world.Spawn(
            new LocalTransform(new(-3, 2.5f, 3)),
            new OmniLightSource { Color = new Vector3(0.35f, 0.55f, 1f), Energy = 2.5f, Range = 7f, Shadow = new() { Casts = true } },
            new Switched { Lamp = true, Energy = 2.5f });
        ids["warm spot"] = world.Spawn(
            Aimed(new(6.5f, 6, -1), new(1.2f, 0, 1.2f)),
            new SpotLightSource { Color = new Vector3(1f, 0.6f, 0.3f), Energy = 18f, Range = 18f, InnerConeAngle = 16f, OuterConeAngle = 26f, Shadow = new() { Casts = true } },
            new Switched { Lamp = true, Energy = 18f });
        ids["mint spot"] = world.Spawn(
            Aimed(new(-6.5f, 6, 0), new(-1.8f, 0, 1.5f)),
            new SpotLightSource { Color = new Vector3(0.4f, 1f, 0.75f), Energy = 15f, Range = 18f, InnerConeAngle = 14f, OuterConeAngle = 24f, Shadow = new() { Casts = true } },
            new Switched { Lamp = true, Energy = 15f });

        ids["panel"] = world.Spawn(Panel("Assets/Basic3D/panel.rml"));
        var sky = new SceneEnvironment { Sky = new Sky { Mode = SkyEnvironmentType.Panoramic, Panorama = "Assets/Sky/sky_10_2k.png" }, AmbientColor = new Vector3(0.2f, 0.24f, 0.33f) };
        return EntityScene.FromWorld(world, ids, sky, [model]);

        void Add(string id, Mesh mesh, Material material, Vector3 place, float turn = 0f) =>
            ids[id] = world.Spawn(new LocalTransform(place, Turn(0, turn)), Shown(mesh, material));
    }

    private static StandardMaterial3D Lit(Color color, float shininess = 48f) =>
        new() { ShadingMode = ShadingMode.BlinnPhong, AlbedoColor = color, Shininess = shininess, Specular = 0.8f };

    // Rounded, because the last bit of trigonometry differs between x64 and arm64, and the scene file must match the builder on every platform.
    private static LocalTransform Aimed(Vector3 from, Vector3 to)
    {
        var turn = Facing(from, to);
        return new LocalTransform(from, new Quaternion(MathF.Round(turn.X, 6), MathF.Round(turn.Y, 6), MathF.Round(turn.Z, 6), MathF.Round(turn.W, 6)));
    }
}
