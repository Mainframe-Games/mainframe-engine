using System.Numerics;
using MainframeEngine.Audio;
using MainframeEngine.Ecs;

namespace MainframeEngine;

// The steps of walkers (docs/audio/impacts.md#footsteps).
public sealed partial class AudioServer
{
    private const float WalkImpulse = 6f; // of 75 kg at a walk

    private EventCursor<FootPlanted>? _steps;

    /// <summary>
    /// Plays a step of <paramref name="walker"/>, which has <see cref="Footsteps"/>, on the ground that is there. A <see cref="Walker"/> does this by itself; call it for
    /// steps of an animation clip. Returns an invalid handle when there is nothing to hear.
    /// </summary>
    /// <param name="walker">Who steps.</param>
    /// <param name="position">Where the foot comes down, relative to the world's origin cell.</param>
    /// <param name="speed">How fast it goes, in m/s: a faster one treads harder.</param>
    public AudioVoiceHandle PlayStep(Entity walker, Vector3 position, float speed)
    {
        if (Tree?.WorldOrNull is not { } world || !world.TryGet<Footsteps>(walker, out var steps) || steps.Sounds.Value?.Find(GroundAt(world, walker, position)) is not { Sound: { } sound } surface)
            return default;
        speed = Math.Clamp(speed, 0f, 20f); // NaN stays, and is 1 for the hit
        var impulse = steps.Weight * 0.1f * (0.3f + 0.35f * speed); // a tenth of the body comes to a stop with the foot
        var volume = steps.VolumeDb + surface.VolumeDb;
        if (sound is ImpactSound impact)
            return PlayImpact(impact, new ImpactHit(impulse), steps.Bus.Value, volume, position, steps.Priority, whilePaused: false, walker);
        var harder = Math.Clamp(15f * MathF.Log10(Math.Max(impulse, 1e-3f) / WalkImpulse), -20f, 9f);
        var step = PlayOneShot(sound, steps.Bus.Value, volume + (float.IsNaN(harder) ? 0f : harder), 1f, position, steps.Priority, whilePaused: false, hit: null, walker);
        SetParameter(step, "speed", speed);
        SetParameter(step, "weight", steps.Weight);
        return step;
    }

    private void PlaySteps(World world)
    {
        foreach (ref readonly var step in _steps!.Read())
        {
            if (!world.Has<Footsteps>(step.Entity))
                continue;
            var velocity = world.TryGet<BodyVelocity3D>(step.Entity, out var body) ? body.Linear : default;
            PlayStep(step.Entity, step.Position, new Vector2(velocity.X, velocity.Z).Length());
        }
    }

    // What the ground is made of; null when it does not say.
    private string? GroundAt(World world, Entity walker, Vector3 position)
    {
        if (Tree!.Root.World3D.DirectSpaceState is not { } space)
            return null;
        var mask = world.TryGet<Body3D>(walker, out var body) ? body.Mask : CollisionLayers.All;
        if (!space.RayCast(position + new Vector3(0f, 0.3f, 0f), position - new Vector3(0f, 0.3f, 0f), out var hit, mask, walker))
            return null;
        for (var ground = hit.Entity; !ground.IsNull; ground = world.TryGet<Parent>(ground, out var parent) ? parent.Value : default) // the chunks of a terrain are its children
        {
            if (world.TryGet<SurfaceTag>(ground, out var tag))
                return tag.Tag.ToString();
            if (world.Terrains.Of(ground) is { } terrain)
                return terrain.WaterDepthAt(position.X, position.Z) > 0f ? "water" : terrain.SurfaceTagAt(position.X, position.Z);
        }

        return null;
    }
}
