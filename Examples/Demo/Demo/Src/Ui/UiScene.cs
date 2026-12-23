using System.Numerics;
using Color = System.Drawing.Color;
using MainframeEngine;
using MainframeEngine.Ecs;
using static Demo.EntityBuild;

namespace Demo;

/// <summary>Game UI (RmlUi): a widget gallery with data binding, and a live counter of UI hot reloads (<see cref="UiShowcase"/>).</summary>
public static class UiScene
{
    public static EntityScene Build()
    {
        using var world = new World();
        var ids = new Dictionary<string, Entity>
        {
            ["camera"] = world.Spawn(new LocalTransform(new(0, 3.5f, 9), Turn(-18.43495f, 0)), new CameraView()), // looks at (0, 0.5, 0)
            ["sun"] = world.Spawn(new LocalTransform(default, Turn(-50, 30)), new DirectionalLightSource { Energy = 1.4f }),
            ["floor"] = world.Spawn(new LocalTransform(), Plain(new PlaneMesh { Size = new Vector2(40, 40) }, Color.FromArgb(58, 68, 92))),
            ["cube"] = world.Spawn(new LocalTransform(new(-1.4f, 0.6f, 0), Turn(0, 30)), Plain(new BoxMesh { Size = new Vector3(1.2f, 1.2f, 1.2f) }, Color.FromArgb(37, 99, 235))),
            ["ball"] = world.Spawn(new LocalTransform(new(1.4f, 0.6f, 0)), Plain(new SphereMesh { Radius = 0.6f, Height = 1.2f }, Color.FromArgb(225, 29, 72))),
            ["showcase"] = world.Spawn(new UiPage("Assets/UI/showcase.rml") { Layer = 10, AutoFocus = false }, new Showcase()),
        };
        return EntityScene.FromWorld(world, ids, PlainSky());
    }
}
