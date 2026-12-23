using System.Numerics;
using MainframeEngine;
using MainframeEngine.Ecs;

namespace MyGame;

/// <summary>A tag: a component without data, to tell crates from everything else.</summary>
[Component]
public struct Crate : ITag;

/// <summary>A world resource with what crates are copied from.</summary>
public struct CrateSupply
{
    public Prefab Crate;
    public int Dropped;
}

public static partial class CrateSystems
{
    /// <summary>The "drop" action drops a crate. Systems spawn and despawn through Commands, which apply when it is safe.</summary>
    [System]
    private static void Drop(Res<InputState> input, ResMut<CrateSupply> supply, Commands commands)
    {
        if (!input.Value.IsActionJustPressed("drop"))
            return;
        var angle = supply.Value.Dropped++ * 2.4f;
        var place = new Vector3(MathF.Cos(angle), 4f, MathF.Sin(angle));
        commands.Spawn(supply.Value.Crate, new LocalTransform(place, Quaternion.CreateFromYawPitchRoll(angle, 0.4f, 0f)));
    }

    /// <summary>Crates that fell off the floor are gone.</summary>
    [System(Schedule.FixedUpdate), With(typeof(Crate))]
    private static void Lose(Entity entity, in LocalTransform transform, Commands commands)
    {
        if (transform.Translation.Y < -10f)
            commands.Despawn(entity);
    }
}
