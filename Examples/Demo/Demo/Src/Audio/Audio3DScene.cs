using System.Numerics;
using Color = System.Drawing.Color;
using MainframeEngine;
using MainframeEngine.Ecs;
using static Demo.EntityBuild;

namespace Demo;

/// <summary>A looping emitter orbits the listener: panning, distance attenuation models, low-pass, Doppler, and a wall that the sound comes around. <see cref="Audio3D"/> has what moves and the controls.</summary>
public static class Audio3DScene
{
    private const float EarHeight = 1.6f;

    public static EntityScene Build()
    {
        using var world = new World();
        var hum = new AudioStream { File = "Assets/Audio/ambient_hum.ogg", LoadMode = AudioLoadMode.Stream, Loop = true };
        var wall = new Vector3(6f, 2.5f, 0.3f);
        var blue = Color.FromArgb(37, 99, 235);
        var ids = new Dictionary<string, Entity>
        {
            ["camera"] = world.Spawn(new LocalTransform(new(0, 13, 15.5f), Turn(-39.986885f, 0)), new CameraView()), // looks at the middle
            ["sun"] = world.Spawn(new LocalTransform(default, Turn(-50, 30)), new DirectionalLightSource { Energy = 1.1f, Shadow = new() { Casts = true } }),
            ["floor"] = world.Spawn(new LocalTransform(), Plain(new PlaneMesh { Size = new Vector2(200, 200) }, Color.FromArgb(58, 68, 96))),
            ["listener"] = world.Spawn(
                new LocalTransform(new(0, EarHeight, 0)), new AudioListener(), new Rings { Range = 12f, Path = 6f }),
            ["speaker"] = world.Spawn(
                new LocalTransform(new(6, 1, 0)),
                Shown(new BoxMesh { Size = new Vector3(0.8f, 1.1f, 0.8f) }, new StandardMaterial3D { ShadingMode = ShadingMode.BlinnPhong, AlbedoColor = blue, EmissionColor = blue, EmissionEnergy = 0.6f }),
                new Orbiting { Radius = 6f },
                new AudioEmitter3D(ResourceHandle.Of(hum)) { Bus = "SFX", Loop = true, VolumeDb = -6f, UnitSize = 2f, MaxDistance = 12f }),
            // The speaker is muffled behind it, or heard from the edge it is about to come round.
            ["wall"] = world.Spawn(
                new LocalTransform(new(0, 1.25f, -3.5f)),
                Plain(new BoxMesh { Size = wall }, Color.FromArgb(148, 120, 96)),
                new Body3D(BodyMode.Static) { Layer = CollisionLayers.Layer(10) },
                new Collider3D(new BoxShape3D { Size = wall })),
            ["panel"] = world.Spawn(Panel("Assets/Audio/panel3d.rml")),
        };
        var models = new List<SceneEntities>();
        Figures.Add(world, models, ids, "listener", feet: EarHeight, female: false);
        var sky = PlainSky();
        sky.AmbientColor = new Vector3(0.34f, 0.4f, 0.58f);
        return EntityScene.FromWorld(world, ids, sky, models);
    }
}
