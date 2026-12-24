using System.Numerics;
using MainframeEngine;
using MainframeEngine.Ecs;
using static Demo.EntityBuild;
using Color = System.Drawing.Color;

namespace Demo;

/// <summary>
/// SpineBoy (<see cref="SpineFigure"/>) drawn through the 3D pipeline, lit and casting a shadow onto a wall behind him, seen by a <see cref="CameraView"/> or, with the panel's
/// switch, a <see cref="CameraView2D"/>. <see cref="SpineSystems"/> has what the controls do.
/// </summary>
public static class SpineScene
{
    public static EntityScene Build()
    {
        using var world = new World();
        var boy = new SpineModel { Folder = "Assets/Models/Spine/SpineBoy", Scale = SpineSystems.Scale3D };
        var ids = new Dictionary<string, Entity>
        {
            ["camera"] = world.Spawn(new LocalTransform(new(0, 1.5f, 7), Turn(-1.6365775f, 0)), new CameraView(), new SpineStage()),
            ["camera2D"] = world.Spawn(new LocalTransform2D(Vector2.Zero), new CameraView2D { Enabled = false }, new SpineStage()),
            ["sun"] = world.Spawn(new LocalTransform(default, SpineSystems.Sun3D), new DirectionalLightSource { Energy = 1.2f }, new SpineStage()),
            ["floor"] = world.Spawn(new LocalTransform(Vector3.Zero), Plain(new PlaneMesh { Size = new Vector2(30, 30) }, Color.FromArgb(78, 90, 112))),
            // The shadow of a flat skeleton on the floor hides behind it. The wall catches it where it shows.
            ["wall"] = world.Spawn(new LocalTransform(new(0, 3, -1.2f)), Plain(new BoxMesh { Size = new Vector3(14, 6, 0.2f) }, Color.FromArgb(196, 202, 214)), new SpineStage()),
            ["spineBoy"] = world.Spawn(new LocalTransform(Vector3.Zero), new SpineFigure(ResourceHandle.Of(boy), "walk"), new SpineStage()),
            ["panel"] = world.Spawn(new UiPage("Assets/Spine/panel.rml") { Layer = 10, AutoFocus = false }, new SpinePanel()),
        };
        return EntityScene.FromWorld(world, ids, PlainSky());
    }
}
