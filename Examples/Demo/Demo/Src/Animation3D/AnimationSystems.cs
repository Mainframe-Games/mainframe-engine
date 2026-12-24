using System.Numerics;
using MainframeEngine;
using MainframeEngine.Ecs;
using Color = System.Drawing.Color;

namespace Demo;

/// <summary>On the character whose clips the panel picks.</summary>
[Component]
public struct Crew
{
    /// <summary>The clip events so far.</summary>
    public int Events { readonly get; internal set; }

    internal StringName Shown; // the clip in the panel
}

/// <summary>On the <see cref="Ragdoll"/> of the <see cref="Crew"/>, which the buttons of the panel drop and stand up again.</summary>
[Component]
public struct Dummy
{
    /// <summary>It stands under physics: its drives are on, or on their way.</summary>
    public bool Active { readonly get; internal set; }
}

/// <summary>A character that only its clips move: it walks half a circle, jumps forward and starts again, which takes it round a closed loop.</summary>
[Component]
public struct Rounds()
{
    /// <summary>Seconds on the circle before each jump. A quarter turn takes one.</summary>
    public float WalkSeconds = 2f;

    /// <summary>The jumps so far.</summary>
    public int Jumps { readonly get; internal set; }

    internal float? Walked;
}

/// <summary>The bulb on the workshop's door, green while that is unlocked.</summary>
[Component]
public struct DoorLatch
{
    public ResourceHandle<Material> Locked;
    public ResourceHandle<Material> Open;

    public bool IsOpen { readonly get; internal set; }

    /// <summary>How often it was unlocked.</summary>
    public int Unlocks { readonly get; internal set; }
}

/// <summary>On the light of the <see cref="DoorLatch"/>.</summary>
[Component]
public struct LatchLight
{
    public static readonly Color Locked = Color.FromArgb(239, 68, 68);
    public static readonly Color Open = Color.FromArgb(74, 222, 128);

    public static Vector3 Of(Color color) => new(color.R / 255f, color.G / 255f, color.B / 255f);
}

/// <summary>A lamp that goes dim for a moment.</summary>
[Component]
public struct Flickers()
{
    public float Energy = 1.5f;

    internal float Since = float.MaxValue; // the last time
}

/// <summary>On what sounds when the workshop's clip says so.</summary>
[Component]
public struct Chimes;

/// <summary>
/// The Animation 3D scene: the character that the panel controls, the one that its clips walk round, and what the workshop's clip does besides moving things, which comes as
/// a <see cref="ClipEvent"/>.
/// </summary>
public static partial class AnimationSystems
{
    /// <summary>How long Active and Let go take, in seconds.</summary>
    public const float Fade = 0.3f;

    /// <summary>What Push gives the chest, in N·s.</summary>
    public static readonly Vector3 Push = new(40f, 0f, 0f);

    private const float FlickerTime = 0.3f;

    // The values of the page, and its actions.
    private static readonly StringName s_clip = "clip", s_blend = "blend", s_speed = "speed", s_lastEvent = "lastEvent", s_ragdoll = "ragdoll", s_active = "active", s_push = "push";
    private static readonly StringName s_run = "run", s_idle = "idle", s_circle = "circle", s_jump = "jump", s_chest = "Chest";
    private static readonly StringName s_unlock = "Unlock", s_lock = "Lock", s_flicker = "Flicker", s_chime = "Chime";

    public static void AddTo(SceneTree tree) => AddSystems(tree.Schedules);

    [System]
    private static void PlayPicked(Entity entity, ref Crew crew, ref Animator animator, EventReader<ClipEvent> events, Res<SceneEntities> scene, ResMut<UiPages> pages)
    {
        var values = pages.Value[scene.Value["panel"]];
        if (values.Get<string>(s_clip) is not { } picked)
        {
            values.Set(s_clip, picked = s_run.Value);
            values.Set(s_blend, 0.15f);
            values.Set(s_speed, 1f);
            values.Set(s_lastEvent, "");
        }

        if (crew.Shown != picked)
        {
            animator.Play(picked);
            animator.Next = s_idle; // after a clip that ends: roll, swing, hit, down
        }
        else if (animator.Clip != crew.Shown)
        {
            values.Set(s_clip, animator.Clip.Value); // went on by itself
        }

        crew.Shown = animator.Clip;
        animator.Blend = values.Get<float>(s_blend);
        animator.Speed = values.Get<float>(s_speed);
        foreach (ref readonly var it in events)
        {
            if (it.Entity == entity)
                values.Set(s_lastEvent, $"{it.Name} ({++crew.Events})");
        }
    }

    [System]
    private static void DropOrDrive(ref Ragdoll ragdoll, ref Dummy dummy, EventReader<UiAction> actions, Res<SceneEntities> scene, ResMut<UiPages> pages, Res<ScheduleTime> time)
    {
        foreach (ref readonly var it in actions)
        {
            if (it.Action == s_ragdoll)
            {
                ragdoll.Simulated = !ragdoll.Simulated;
                dummy.Active = false;
                ragdoll.DriveStrength = ragdoll.HoldStrength = 0f;
            }
            else if (it.Action == s_active)
            {
                dummy.Active = !dummy.Active;
                ragdoll.Simulated |= dummy.Active;
            }
        }

        var step = time.Value.Delta / Fade;
        ragdoll.DriveStrength = Math.Clamp(dummy.Active ? 1f : 0f, ragdoll.DriveStrength - step, ragdoll.DriveStrength + step);
        ragdoll.HoldStrength = ragdoll.DriveStrength;

        var values = pages.Value[scene.Value["panel"]];
        values.Set(s_ragdoll, ragdoll.Simulated);
        values.Set(s_active, dummy.Active);
    }

    [System]
    private static void PushChest(in RagdollBone bone, in Body3D body, ref BodyVelocity3D velocity, EventReader<UiAction> actions)
    {
        foreach (ref readonly var it in actions)
        {
            if (it.Action == s_push && bone.Bone == s_chest && body.Mode == BodyMode.Dynamic)
                velocity.Linear += Push / body.Mass;
        }
    }

    /// <summary>What <see cref="CharacterBody3D.ApplyRootMotion"/> does for a node, and gravity.</summary>
    [System(Schedule.FixedUpdate)]
    private static void GoRound(ref LocalTransform place, ref BodyVelocity3D velocity, ref Animator animator, ref Rounds rounds, Res<ScheduleTime> time)
    {
        var delta = time.Value.Delta;
        var motion = Vector3.Transform(animator.RootPosition, place.Rotation) / delta;
        velocity.Linear = motion with { Y = velocity.Linear.Y - 9.81f * delta };
        place.Rotation = Quaternion.Normalize(place.Rotation * Quaternion.CreateFromAxisAngle(Vector3.UnitY, animator.RootYaw));

        if (animator.Clip != s_circle)
        {
            rounds.Walked = -2f * delta; // the clip starts in the step after the one that ends the jump, and moves from the next on
            return;
        }

        // The blend out keeps half its time of walking, and the blend in loses as much. The first walk has no blend in.
        var walked = rounds.Walked is { } before ? before + delta : animator.Blend * 0.5f;
        rounds.Walked = walked;
        if (walked < rounds.WalkSeconds - delta * 0.5f)
            return;
        animator.Play(s_jump, animator.Blend);
        animator.Next = s_circle;
        rounds.Jumps++;
    }

    [System]
    private static void TurnLatch(ref DoorLatch latch, ref MeshInstance bulb, EventReader<ClipEvent> events)
    {
        foreach (ref readonly var it in events)
        {
            if (it.Name != s_unlock && it.Name != s_lock)
                continue;
            latch.IsOpen = it.Name == s_unlock;
            latch.Unlocks += latch.IsOpen ? 1 : 0;
            bulb.Material = latch.IsOpen ? latch.Open : latch.Locked;
        }
    }

    [System]
    [With(typeof(LatchLight))]
    private static void ColorLatch(ref OmniLightSource light, EventReader<ClipEvent> events)
    {
        foreach (ref readonly var it in events)
        {
            if (it.Name == s_unlock || it.Name == s_lock)
                light.Color = LatchLight.Of(it.Name == s_unlock ? LatchLight.Open : LatchLight.Locked);
        }
    }

    [System]
    private static void Flicker(ref OmniLightSource lamp, ref Flickers flickers, EventReader<ClipEvent> events, Res<ScheduleTime> time)
    {
        flickers.Since += time.Value.Delta;
        foreach (ref readonly var it in events)
        {
            if (it.Name == s_flicker)
                flickers.Since = 0f;
        }

        var dip = flickers.Since < FlickerTime ? MathF.Sin(flickers.Since / FlickerTime * MathF.PI) : 0f;
        lamp.Energy = flickers.Energy * (1f - 0.8f * dip);
    }

    [System]
    [With(typeof(Chimes))]
    private static void Chime(ref AudioEmitter3D sound, EventReader<ClipEvent> events)
    {
        foreach (ref readonly var it in events)
        {
            if (it.Name == s_chime)
                sound.Play();
        }
    }
}
