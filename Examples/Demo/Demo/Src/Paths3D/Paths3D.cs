using System.Numerics;
using MainframeEngine;
using MainframeEngine.Ecs;

namespace Demo;

/// <summary>Turns about Y on the fixed tick, so that who stands on it turns with it.</summary>
/// <param name="degreesPerSecond">How fast, times the "Speed" slider.</param>
[Component]
public struct Turntable(float degreesPerSecond)
{
    public float DegreesPerSecond = degreesPerSecond;
}

/// <summary>Shows a curve with the first mesh of its <see cref="MultiMeshInstance"/> every <see cref="Spacing"/> metres. They are placed when the scene starts, not saved with it.</summary>
/// <param name="curve">The curve.</param>
/// <param name="spacing">In metres.</param>
[Component]
public struct Dotted(ResourceHandle<Curve3D> curve, float spacing)
{
    public ResourceHandle<Curve3D> Curve = curve;

    public float Spacing = spacing;
}

/// <summary>Keeps looking at a place.</summary>
[Component]
public struct LooksAt
{
    public Vector3 Target;
}

/// <summary>
/// The one that WASD, the arrows or the left stick walk (the <c>move_*</c> actions, along the world's X and Z) and the <c>jump</c> action has jump. It rides the lifts,
/// the ferry and the turntable as every <see cref="Character3D"/> does, and keeps their velocity when it jumps off.
/// </summary>
[Component]
public struct Rider()
{
    /// <summary>In m/s.</summary>
    public float WalkSpeed = 4f;

    /// <summary>At take-off, in m/s.</summary>
    public float JumpSpeed = 5.5f;

    internal bool Jumps;
}

/// <summary>
/// Walks a patrol route by the "carrot" recipe in 3D (docs/navigation/paths.md): toward the place that is <see cref="LookAhead"/> metres past its own closest point, which it
/// looks for near where that was in the last step. It is a <see cref="Character3D"/> with gravity, so it goes round corners and climbs steps, which a free path would not.
/// </summary>
/// <param name="route">The route, a closed curve in the world.</param>
[Component]
public struct Guard3D(ResourceHandle<Curve3D> route)
{
    public ResourceHandle<Curve3D> Route = route;

    /// <summary>In m/s, times the "Speed" slider.</summary>
    public float Speed = 2.5f;

    /// <summary>In metres.</summary>
    public float LookAhead = 1.5f;

    public Guard3D()
        : this(default)
    {
    }

    /// <summary>Metres walked along the route while on it.</summary>
    public float Travelled { readonly get; internal set; }

    internal float? Offset;
}

/// <summary>The Paths 3D scene. The engine's <see cref="PathFollowers"/> move the platforms and the camera on the rail, as fast as <see cref="Pace"/> says.</summary>
public static partial class Paths3D
{
    private const float Gravity = 9.81f;
    private static readonly StringName s_jump = "jump", s_rail = "rail";

    [System(Schedule.FixedUpdate)]
    private static void Turn(ref LocalTransform place, in Turntable table, ResMut<UiPages> pages, Res<SceneEntities> scene, Res<ScheduleTime> time)
    {
        var angle = float.DegreesToRadians(table.DegreesPerSecond) * Pace.Of(pages.Value, scene.Value) * (float)time.Value.Delta;
        place.Rotation = Quaternion.Normalize(Quaternion.CreateFromAxisAngle(Vector3.UnitY, angle) * place.Rotation);
    }

    [System]
    private static void Jump(ref Rider rider, EventReader<ActionInput> input, EventReader<UiAction> actions)
    {
        foreach (ref readonly var it in input)
            rider.Jumps |= it.Action == s_jump && it.Pressed;
        foreach (ref readonly var it in actions)
            rider.Jumps |= it.Action == s_jump;
    }

    [System(Schedule.FixedUpdate)]
    private static void Ride(ref LocalTransform place, ref BodyVelocity3D velocity, ref Rider rider, in Character3D character, Res<InputState> input, Res<ScheduleTime> time)
    {
        var walk = input.Value.GetVector("move_left", "move_right", "move_up", "move_down") * rider.WalkSpeed;
        var up = rider.Jumps && character.OnFloor ? rider.JumpSpeed : velocity.Linear.Y - Gravity * (float)time.Value.Delta;
        velocity.Linear = new Vector3(walk.X, up, walk.Y);
        rider.Jumps = false;
        if (place.Translation.Y < -20f)
        {
            place.Translation = Paths3DScene.RiderStart; // fell off the world: back onto the lift
            velocity.Linear = Vector3.Zero;
        }
    }

    [System(Schedule.FixedUpdate)]
    private static void Patrol(ref LocalTransform place, ref BodyVelocity3D velocity, ref Guard3D guard, ResMut<UiPages> pages, Res<SceneEntities> scene, Res<ScheduleTime> time)
    {
        if (guard.Route.Value is not { } curve || curve.GetBakedLength() is not (> 0f and var length))
            return;
        var at = place.Translation with { Y = curve.GetClosestPoint(place.Translation).Y }; // the route's height, not the body's
        var offset = guard.Offset is { } last ? curve.GetClosestOffset(at, last, 4f) : curve.GetClosestOffset(at);
        if (guard.Offset is { } before && Vector3.Distance(curve.SampleBaked(offset), at) < 0.3f)
            guard.Travelled += MathF.Max(0f, Pace.Between(before, offset, length));
        guard.Offset = offset;

        var way = curve.SampleBaked((offset + guard.LookAhead) % length, cubic: true) - place.Translation;
        way.Y = 0;
        var speed = guard.Speed * Pace.Of(pages.Value, scene.Value);
        var walk = way.LengthSquared() > 1e-4f ? Vector3.Normalize(way) * speed : Vector3.Zero;
        velocity.Linear = new Vector3(walk.X, velocity.Linear.Y - Gravity * (float)time.Value.Delta, walk.Z);
        if (walk != Vector3.Zero)
            place.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.Atan2(-walk.X, -walk.Z));
    }

    [System]
    private static void Look(ref LocalTransform place, in LooksAt looks) => place.Rotation = EntityBuild.Facing(place.Translation, looks.Target);

    /// <summary>The camera on the rail is the one that is seen through while the switch is on.</summary>
    [System]
    [With(typeof(LooksAt))]
    private static void ChooseCamera(ref CameraView camera, ResMut<UiPages> pages, Res<SceneEntities> scene) =>
        camera.Enabled = pages.Value[scene.Value["panel"]].Get(s_rail, false);

    [System]
    private static void Place(in MultiMeshInstance dots, in Dotted dotted)
    {
        if (dots.Instances.Value is not { InstanceCount: 0 } meshes || dotted.Curve.Value is not { } curve)
            return;
        meshes.InstanceCount = (int)MathF.Ceiling(curve.GetBakedLength() / dotted.Spacing);
        for (var i = 0; i < meshes.InstanceCount; i++)
            meshes.SetInstanceTransform(i, new Transform3D(Basis.Identity, curve.SampleBaked(i * dotted.Spacing, cubic: true)));
    }
}
