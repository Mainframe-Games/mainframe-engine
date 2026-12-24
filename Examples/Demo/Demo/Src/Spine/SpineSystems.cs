using System.Numerics;
using MainframeEngine;
using MainframeEngine.Ecs;
using static Demo.EntityBuild;

namespace Demo;

/// <summary>On what the controls of the Spine scene change: SpineBoy, the cameras, the sun and the wall.</summary>
[Component]
public struct SpineStage;

/// <summary>On the page with the controls.</summary>
[Component]
public struct SpinePanel;

/// <summary>What the controls say.</summary>
public struct SpineSwitches
{
    public bool Mode2D, Shaped, TurnedAway;
    public StringName Clip;
    public BillboardMode Billboard;
}

/// <summary>
/// The Spine scene's controls: the 3D camera or the 2D one, the animation, and in the 3D view the shaped shadow, turning SpineBoy away from the camera and the billboard mode
/// that turns him back.
/// </summary>
public static partial class SpineSystems
{
    /// <summary>SpineBoy is ~540 units tall, so this makes him 2.7 m.</summary>
    public const float Scale3D = 0.005f;

    /// <summary>In the 2D view, where a unit is a pixel.</summary>
    public const float Scale2D = 0.7f;

    /// <summary>The sun lights the side that the 3D camera sees.</summary>
    public static readonly Quaternion Sun3D = Turn(-35, 40);

    /// <summary>The 2D camera looks along +Z, at the other side.</summary>
    public static readonly Quaternion Sun2D = Turn(-35, 220);

    /// <summary>The Y axis points down in the 2D view, so SpineBoy is turned over.</summary>
    public static readonly LocalTransform Place2D = new(new Vector3(0, 230, 0), Turn(180, 0));

    /// <summary>So far that only a billboard faces the camera.</summary>
    public static readonly Quaternion Away = Turn(0, 60);

    private static readonly StringName s_mode2d = "mode2d", s_animation = "animation", s_shaped = "shaped", s_turned = "turned", s_billboard = "billboard";

    public static void AddTo(SceneTree tree)
    {
        tree.World.SetResource(default(SpineSwitches));
        AddSystems(tree.Schedules);
    }

    [System]
    [With(typeof(SpinePanel))]
    private static void Read(Entity page, ResMut<UiPages> pages, ResMut<SpineSwitches> switches)
    {
        var values = pages.Value[page];
        if (values.Get<string>(s_animation) is null)
        {
            values.Set(s_animation, "walk");
            values.Set(s_billboard, "off");
            values.Set(s_shaped, true);
            values.Set(s_mode2d, false);
            values.Set(s_turned, false);
        }

        switches.Value = new SpineSwitches
        {
            Mode2D = values.Get<bool>(s_mode2d),
            Shaped = values.Get<bool>(s_shaped),
            TurnedAway = values.Get<bool>(s_turned),
            Clip = values.Get<string>(s_animation)!,
            Billboard = values.Get<string>(s_billboard) switch
            {
                "fixed_y" => BillboardMode.FixedY,
                "enabled" => BillboardMode.Enabled,
                _ => BillboardMode.Disabled,
            },
        };
    }

    [System, After(typeof(SpineSystems), nameof(Read))]
    [With(typeof(SpineStage))]
    private static void Pose(ref LocalTransform place, ref SpineFigure boy, Res<SpineSwitches> switches)
    {
        ref readonly var now = ref switches.Value;
        boy.Clip = now.Clip;
        place = now.Mode2D ? Place2D : new LocalTransform(Vector3.Zero, now.TurnedAway ? Away : Quaternion.Identity);
        if (boy.Model.Value is not { } model)
            return;
        model.Scale = now.Mode2D ? Scale2D : Scale3D;
        model.Billboard = now.Mode2D ? BillboardMode.Disabled : now.Billboard; // it would turn him back over
        model.ShadowAlphaThreshold = now.Shaped ? SpineModel.DefaultShadowAlphaThreshold : 0f;
    }

    [System, After(typeof(SpineSystems), nameof(Read))]
    [With(typeof(SpineStage))]
    private static void Look(ref CameraView camera, Res<SpineSwitches> switches) => camera.Enabled = !switches.Value.Mode2D;

    [System, After(typeof(SpineSystems), nameof(Read))]
    [With(typeof(SpineStage))]
    private static void LookFlat(ref CameraView2D camera, Res<SpineSwitches> switches) => camera.Enabled = switches.Value.Mode2D;

    [System, After(typeof(SpineSystems), nameof(Read))]
    [With(typeof(SpineStage), typeof(DirectionalLightSource))]
    private static void TurnSun(ref LocalTransform place, Res<SpineSwitches> switches) => place.Rotation = switches.Value.Mode2D ? Sun2D : Sun3D;

    /// <summary>The wall only catches the shadow of the 3D view.</summary>
    [System, After(typeof(SpineSystems), nameof(Read))]
    [With(typeof(SpineStage))]
    private static void HideWall(ref MeshInstance wall, Res<SpineSwitches> switches) => wall.Visible = !switches.Value.Mode2D;
}
