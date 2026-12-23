using System.Numerics;
using MainframeEngine;
using MainframeEngine.Ecs;
using Color = System.Drawing.Color;

namespace MyGame;

/// <summary>What is in the world at the start. An entity is what its components make of it.</summary>
public static class Level
{
    public static void Spawn(World world)
    {
        world.SetResource(new SceneEnvironment { Sky = new Sky() });
        world.Spawn(new LocalTransform(new Vector3(0f, 2.5f, 5f), Turn(-26.5f, 0f)), new CameraView());
        world.Spawn(new LocalTransform(Vector3.Zero, Turn(-50f, 30f)), new DirectionalLightSource());

        // The floor and the spinner are solid: the simulation takes them from their Body3D and Collider3D.
        world.Spawn(
            new LocalTransform(new Vector3(0f, -0.1f, 0f)),
            new Body3D(BodyMode.Static),
            new Collider3D(new BoxShape3D { Size = new Vector3(10f, 0.2f, 10f) }),
            Look(new BoxMesh { Size = new Vector3(10f, 0.2f, 10f) }, Color.LightGray));

        var spinner = world.Spawn(
            new LocalTransform(new Vector3(0f, 0.5f, 0f)),
            new Body3D(BodyMode.Kinematic),
            new Collider3D(new BoxShape3D()),
            Look(new BoxMesh(), Color.Coral));
        world.Add(spinner, new Spinner { DegreesPerSecond = 45f });

        var crate = CratePrefab();
        world.SetResource(new CrateSupply { Crate = crate });
        world.Spawn(crate, new LocalTransform(new Vector3(1.6f, 2f, 0.4f)));
    }

    // A prefab is captured from an entity in a world of its own; copies share the mesh, the material and the shape.
    private static Prefab CratePrefab()
    {
        using var workshop = new World();
        var size = new Vector3(0.5f);
        var crate = workshop.Spawn(
            LocalTransform.Identity,
            new Body3D(mass: 5f),
            new Collider3D(new BoxShape3D { Size = size }),
            Look(new BoxMesh { Size = size }, Color.SteelBlue));
        workshop.Add<Crate>(crate);
        return Prefab.Capture(workshop, crate);
    }

    private static MeshInstance Look(Mesh mesh, Color color) =>
        new(ResourceHandle.Of(mesh), ResourceHandle.Of<Material>(new StandardMaterial3D { AlbedoColor = color }));

    private static Quaternion Turn(float pitch, float yaw) =>
        Quaternion.CreateFromYawPitchRoll(float.DegreesToRadians(yaw), float.DegreesToRadians(pitch), 0f);
}
