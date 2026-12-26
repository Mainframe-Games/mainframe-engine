using System.Numerics;
using MainframeEngine;
using MainframeEngine.Ecs;
using static Demo.EntityBuild;
using Color = System.Drawing.Color;

namespace Demo;

/// <summary>
/// The mannequin, a skinned glTF character (<c>Assets/Models/Mannequin/mannequin.glb</c>, 31 bones, ten clips) played by its <see cref="Animator"/>, with a hammer and a torch on its right
/// hand through a <see cref="BoneAttachment"/>, under a shadowing sun. A <see cref="Ragdoll"/> follows the animation and lets the character fall on demand. The panel picks the
/// clip, the crossfade and the speed, shows the clip's events as they come, and drops or stands up the ragdoll. Behind it the female mannequin is moved only by the root motion
/// of its clips: half circles and forward jumps around a closed loop (<see cref="Rounds"/>). To the left one looping clip runs a workshop: a lift that is a body and a door
/// (<see cref="AnimationTarget"/>), and through events a latch, a flickering lamp and a chime. <see cref="AnimationSystems"/> has what they do.
/// </summary>
public static class Animation3DScene
{
    public const string CharacterPath = "Assets/Models/Mannequin/mannequin.glb";
    public const string FemalePath = "Assets/Models/Mannequin/mannequin_female.glb";

    /// <summary>The length of the workshop's clip in seconds. It loops.</summary>
    public const float WorkshopLength = 6f;

    public static EntityScene Build()
    {
        using var world = new World();
        var crew = ResourceLoader.Load<EntityScene>(CharacterPath).Spawn(world);
        var walker = ResourceLoader.Load<EntityScene>(FemalePath).Spawn(world);
        var ground = new Vector3(30, 1, 30);
        var ids = new Dictionary<string, Entity>
        {
            ["camera"] = world.Spawn(new LocalTransform(new(0.6f, 1.55f, 3.9f), Turn(-8.646005f, 8.746162f)), new CameraView()),
            ["sun"] = world.Spawn(new LocalTransform(default, Turn(-50, 35)), new DirectionalLightSource { Energy = 1.1f }),
            ["ground"] = world.Spawn(
                new LocalTransform(Vector3.Zero),
                new Body3D(BodyMode.Static),
                new Collider3D(new BoxShape3D { Size = ground }, new Vector3(0, -0.5f, 0), Quaternion.Identity),
                Plain(new PlaneMesh { Size = new Vector2(ground.X, ground.Z) }, Color.FromArgb(92, 104, 96))),
            ["crew"] = crew["mannequin"],
            ["walker"] = walker["mannequin_female"],
        };

        world.Get<LocalTransform>(ids["crew"]).Rotation = Turn(0, 20);
        world.Get<Animator>(ids["crew"]).Clip = "run";
        world.Add(ids["crew"], new Crew());
        // Limp until the panel says otherwise. Held at the head as well as the pelvis, or the tall upper body sags.
        world.Add(crew["Armature"], new Topples { Strength = 0f, Held = "Head" });
        world.Add(crew["Armature"], new Dummy());
        var hand = ids["hand"] = world.Spawn(new LocalTransform(Vector3.Zero), new Parent(crew["Armature"]), new BoneAttachment("Hand.R"));
        ids["hammer"] = world.Spawn(new LocalTransform(new(-0.08f, 0, 0.14f)), new Parent(hand), Plain(new BoxMesh { Size = new Vector3(0.05f, 0.05f, 0.34f) }, Color.FromArgb(128, 86, 50)));
        ids["torch"] = world.Spawn(new LocalTransform(new(-0.1f, -0.12f, 0.05f)), new Parent(hand), Shadowing(new(1f, 0.62f, 0.25f), energy: 1.6f, range: 3f));

        // Facing −X at the start.
        world.Get<LocalTransform>(ids["walker"]) = new LocalTransform(new(2.2f, 0, -5f), Turn(0, -90));
        ref var steps = ref world.Get<Animator>(ids["walker"]);
        (steps.Clip, steps.Blend, steps.RootBone, steps.FixedStep) = ("circle", 0.15f, "Hips", true);
        world.Add(ids["walker"], new Body3D(BodyMode.Kinematic));
        world.Add(ids["walker"], new Collider3D(new CapsuleShape3D { Radius = 0.3f, Height = 1.8f }, new Vector3(0, 0.9f, 0), Quaternion.Identity));
        world.Add(ids["walker"], new BodyVelocity3D());
        world.Add(ids["walker"], new Character3D());
        world.Add(ids["walker"], new Rounds());

        BuildWorkshop(world, ids);
        ids["panel"] = world.Spawn(new UiPage("Assets/Animation3D/panel.rml") { Layer = 10, AutoFocus = false });
        return EntityScene.FromWorld(world, ids, PlainSky(), [crew, walker]);
    }

    private static OmniLightSource Shadowing(Vector3 color, float energy, float range) => new() { Color = color, Energy = energy, Range = range, Shadow = new LightShadow { Casts = true } };

    private static void BuildWorkshop(World world, Dictionary<string, Entity> ids)
    {
        var corner = new Vector3(-1.9f, 0, -3.2f);
        var clips = new AnimationLibrary();
        clips.Animations.Add(WorkshopClip(corner));
        // The lift is a body, so its clip goes on in the fixed step.
        var workshop = ids["workshop"] = world.Spawn(new LocalTransform(corner), new Animator(ResourceHandle.Of(clips), "workshop") { FixedStep = true });

        // Not attached to the workshop: a body moves smoothly between two steps only when it is on its own.
        var plate = new Vector3(1f, 0.15f, 1f);
        ids["lift"] = world.Spawn(
            new LocalTransform(corner),
            new Body3D(BodyMode.Kinematic),
            new Collider3D(new BoxShape3D { Size = plate }),
            new BodyVelocity3D(),
            Plain(new BoxMesh { Size = plate }, Color.FromArgb(245, 158, 11)));
        world.Add(ids["lift"], new AnimationTarget(workshop, "Lift"));

        var hinge = ids["hinge"] = world.Spawn(new LocalTransform(new(0.9f, 0, 0.6f)), new Parent(workshop), new AnimationTarget(workshop, "Hinge"));
        ids["door"] = world.Spawn(new LocalTransform(new(0.4f, 0.9f, 0)), new Parent(hinge), Plain(new BoxMesh { Size = new Vector3(0.8f, 1.8f, 0.06f) }, Color.FromArgb(120, 84, 55)));

        var (locked, open) = (Glowing(LatchLight.Locked), Glowing(LatchLight.Open));
        var latch = ids["latch"] = world.Spawn(
            new LocalTransform(new(1.7f, 1.1f, 0.62f)),
            new Parent(workshop),
            new MeshInstance(ResourceHandle.Of<Mesh>(new SphereMesh { Radius = 0.05f, Height = 0.1f }), locked),
            new DoorLatch { Locked = locked, Open = open });
        ids["latchLight"] = world.Spawn(new LocalTransform(new(0, 0.05f, 0.1f)), new Parent(latch), Shadowing(LatchLight.Of(LatchLight.Locked), energy: 1.2f, range: 1.5f), new LatchLight());

        ids["lamp"] = world.Spawn(new LocalTransform(new(0.5f, 2.2f, 0.2f)), new Parent(workshop), Shadowing(new(1f, 0.85f, 0.6f), energy: 1.5f, range: 4f), new Flickers());
        var chime = new AudioStream { ResourceName = "Chime", File = "Assets/Audio/chime.ogg" }; // Kenney CC0, Assets/Audio/SOURCES.md
        ids["chime"] = world.Spawn(new LocalTransform(new(0.5f, 1.5f, 0f)), new Parent(workshop), new AudioEmitter3D(ResourceHandle.Of(chime)) { Playing = false }, new Chimes());

        static ResourceHandle<Material> Glowing(Color color) =>
            ResourceHandle.Of<Material>(new StandardMaterial3D { ShadingMode = ShadingMode.BlinnPhong, AlbedoColor = LatchLight.Locked, EmissionColor = color, EmissionEnergy = 2f });
    }

    private static MainframeEngine.Animation WorkshopClip(Vector3 corner)
    {
        var top = corner + new Vector3(0, 1.4f, 0);
        var open = new Quaternion(0f, -0.717356f, 0f, 0.696707f); // −1.6 rad about Y
        var clip = new MainframeEngine.Animation { ResourceName = "workshop", Length = WorkshopLength, LoopMode = AnimationLoopMode.Linear };
        clip.AddTrack(new Position3DTrack
        {
            Path = "Lift",
            Times = [0f, 0.5f, 2.5f, 3.5f, 5.5f],
            Values = [corner, corner, top, top, corner],
            Transitions = [1f, -2f, 1f, -2f, 1f], // ease in-out on the moving segments
        });
        clip.AddTrack(new Rotation3DTrack
        {
            Path = "Hinge",
            Times = [0f, 1.5f, 2.3f, 4.2f, 5f],
            Values = [Quaternion.Identity, Quaternion.Identity, open, open, Quaternion.Identity],
            Interpolation = AnimationInterpolation.Cubic,
            LoopWrap = false,
        });
        clip.AddTrack(new EventTrack
        {
            Times = [0.4f, 1.4f, 2.3f, 3.05f, 5.1f],
            Names = ["Flicker", "Unlock", "Chime", "Flicker", "Lock"], // what AnimationSystems makes of them
        });
        return clip;
    }
}
