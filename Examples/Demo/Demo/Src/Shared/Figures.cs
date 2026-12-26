using System.Numerics;
using MainframeEngine;
using MainframeEngine.Ecs;

namespace Demo;

/// <summary>
/// On a mannequin that shows the entity it is attached to: it faces where that goes, and stands, walks or runs as fast as that goes. <see cref="Figures.Add"/> makes one.
/// </summary>
[Component]
public struct Figure
{
    /// <summary>In metres per second, as its parent sees it. That of a parent with a <see cref="BodyVelocity3D"/> is taken from there; others write it.</summary>
    public Vector3 Velocity;

    internal float? Yaw;
}

/// <summary>The mannequins that stand in for people (docs/tools/demo.md#the-mannequin).</summary>
public static partial class Figures
{
    /// <summary>The speeds at which the feet of the clips do not slide, in metres per second.</summary>
    private const float WalkSpeed = 1.1f, RunSpeed = 3.2f;

    private const float TurnRate = 10f;

    private static readonly StringName s_idle = "idle", s_walk = "walk", s_run = "run";

    /// <summary>Attaches a mannequin to an entity.</summary>
    /// <param name="models">Gets the model, for <see cref="EntityScene.FromWorld(World, IReadOnlyDictionary{string, Entity}?, SceneEnvironment?, IEnumerable{SceneEntities}?)"/>.</param>
    /// <param name="ids">Gets the mannequin, as <c>&lt;id&gt;Figure</c>.</param>
    /// <param name="id">The name of the entity in <paramref name="ids"/>.</param>
    /// <param name="feet">How far below the entity the feet are, in metres.</param>
    /// <param name="female">Which of the two it is.</param>
    public static SceneEntities Add(World world, List<SceneEntities> models, Dictionary<string, Entity> ids, string id, float feet, bool female)
    {
        var model = ResourceLoader.Load<EntityScene>(female ? Animation3DScene.FemalePath : Animation3DScene.CharacterPath).Spawn(world);
        models.Add(model);
        var figure = ids[id + "Figure"] = model[female ? "mannequin_female" : "mannequin"];
        world.Get<LocalTransform>(figure).Translation = new Vector3(0, -feet, 0);
        ref var animator = ref world.Get<Animator>(figure);
        (animator.Clip, animator.Blend) = (s_idle, 0.2f);
        world.Add(figure, new Parent(ids[id]));
        world.Add(figure, new Figure());
        return model;
    }

    [System]
    private static void Follow(ref Figure figure, in Parent parent, Lookup<BodyVelocity3D> velocities, Lookup<LocalTransform> places)
    {
        if (velocities.TryGet(parent.Value, out var velocity))
            figure.Velocity = Vector3.Transform(velocity.Linear, Quaternion.Conjugate(places[parent.Value].Rotation));
    }

    [System, After(typeof(Figures), nameof(Follow))]
    private static void Step(ref LocalTransform place, ref Animator animator, ref Figure figure, Res<ScheduleTime> time)
    {
        var way = new Vector2(figure.Velocity.X, figure.Velocity.Z);
        var speed = way.Length();
        if (speed < 0.15f)
        {
            (animator.Clip, animator.Speed) = (s_idle, 1f);
            return;
        }

        var runs = speed > (animator.Clip == s_run ? 1.9f : 2.2f);
        (animator.Clip, animator.Speed) = runs ? (s_run, speed / RunSpeed) : (s_walk, speed / WalkSpeed);

        // The model faces +Z.
        var goal = MathF.Atan2(way.X, way.Y);
        var yaw = figure.Yaw ?? goal;
        yaw += MathF.IEEERemainder(goal - yaw, MathF.Tau) * (1f - MathF.Exp(-TurnRate * time.Value.Delta));
        figure.Yaw = yaw;
        place.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw);
    }
}
