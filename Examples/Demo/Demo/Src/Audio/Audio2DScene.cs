using System.Numerics;
using MainframeEngine;
using MainframeEngine.Ecs;
using static Demo.EntityBuild;

namespace Demo;

/// <summary>A looping emitter sweeps past the camera (the 2D listener): panning and distance attenuation; click for a blip. <see cref="Audio2D"/> has what moves.</summary>
public static class Audio2DScene
{
    /// <summary>How far the emitter is heard at first.</summary>
    public const float Range = 900f;

    public static EntityScene Build()
    {
        using var world = new World();
        var hum = new AudioStream { File = "Assets/Audio/ambient_hum.ogg", LoadMode = AudioLoadMode.Stream, Loop = true };
        var blip = new AudioStream { ResourceName = "Blip", File = "Assets/Audio/click_blip.ogg", PitchRandomness = 0.1f }; // a Kenney CC0 click (Assets/Audio/SOURCES.md)
        var blue = new Vector4(0.15f, 0.39f, 0.92f, 1);
        var ids = new Dictionary<string, Entity>
        {
            ["camera"] = world.Spawn(new LocalTransform2D(), new CameraView2D()),
            ["backdrop"] = Shape(0, new DemoShape { Size = new Vector2(1600, 900), Color = new Vector4(0.06f, 0.08f, 0.14f, 1), ColorBottom = new Vector4(0.12f, 0.06f, 0.18f, 1) }),
        };
        for (var i = 1; i <= 4; i++)
        {
            ids[$"ripple{i}"] = Shape(1, new DemoShape
            {
                Kind = DemoShapeKind.Circle,
                Radius = i * 150f,
                Color = new Vector4(0.3f, 0.5f, 1f, 0.025f),
                Outline = new Vector4(0.45f, 0.62f, 1f, 0.22f - i * 0.04f),
                OutlineWidth = 2f,
            });
        }

        ids["listener"] = Shape(2, new DemoShape
        {
            Kind = DemoShapeKind.Circle,
            Radius = 26f,
            Color = new Vector4(0.89f, 0.91f, 0.94f, 1),
            Outline = new Vector4(1, 1, 1, 0.4f),
            OutlineWidth = 3f,
        });
        ids["emitter"] = world.Spawn(
            new LocalTransform2D(new Vector2(0, -140)),
            Drawn(new DemoShape { Kind = DemoShapeKind.Circle, Radius = 38f, Color = blue with { W = 0.28f } }),
            new DrawOrder(3),
            new Sweeping());
        world.Add(ids["emitter"], new AudioEmitter2D(ResourceHandle.Of(hum)) { Bus = "SFX", VolumeDb = -6f, MaxDistance = Range });
        ids["core"] = world.Spawn(new LocalTransform2D(), new Parent(ids["emitter"]), Drawn(new DemoShape { Kind = DemoShapeKind.Circle, Radius = 20f, Color = blue }), new DrawOrder(4));
        ids["clicks"] = world.Spawn(new ClickRings
        {
            Sound = ResourceHandle.Of(blip),
            Ring = ResourceHandle.Of<CanvasDrawing>(new DemoShape { Kind = DemoShapeKind.Circle, Radius = 58f, Color = Vector4.Zero, Outline = new Vector4(0.98f, 0.8f, 0.2f, 1), OutlineWidth = 3f }),
        });
        ids["panel"] = world.Spawn(Panel("Assets/Audio/panel2d.rml"));
        return EntityScene.FromWorld(world, ids);

        Entity Shape(int z, DemoShape shape) => world.Spawn(new LocalTransform2D(), Drawn(shape), new DrawOrder(z));
    }
}
