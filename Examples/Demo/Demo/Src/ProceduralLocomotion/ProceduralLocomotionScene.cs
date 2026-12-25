using System.Numerics;
using MainframeEngine;
using MainframeEngine.Ecs;
using static Demo.EntityBuild;
using Color = System.Drawing.Color;

namespace Demo;

/// <summary>
/// Procedural locomotion (<see cref="Walker"/>): characters with no walk clips walk, run and limp loops of points over a hill
/// (15° ramps) and a field of ridges. Their feet plant where a ray finds the ground and stay there until they lift; the pelvis
/// sits as high as both legs reach; the legs are solved to the feet. The skinned character (<c>character.glb</c>) walks and
/// stops at each corner, turning on the spot; a box robot of separate parts (<see cref="WalkerJoint"/>, no skeleton, as
/// MOTH's) walks the same loop; a second character limps on its right leg; a third runs a wide loop; a fourth walks a loop over
/// a flight of stairs (17 cm risers, 28 cm treads, up to a landing and down again), stepping onto each tread. The walker waves
/// on every other leg of its loop (a clip baked with <see cref="PoseBaker"/>, played by its <see cref="Animator"/>, takes the
/// arms, handed over both ways through the inertializer) and the robot looks at the camera. A fifth character (labelled) walks
/// a loop just outside the walker's with motion matching on: its body and arms play frames of <c>walker_motion.mfres</c>, a
/// small database recorded from the walker itself (<c>mfe anim gait</c> at 1.1, 1.4 and 1.7 m/s, then <c>mfe anim motiondb build
/// --tag walk --mirror</c>), while its feet stay its own. Games build theirs from 100STYLE (docs/animation/animation.md).
/// <see cref="WalkSystems"/> has what sends them round, and the click that shoves them.
/// </summary>
public static class ProceduralLocomotionScene
{
    public const string MotionDatabasePath = "Assets/Animations/walker_motion.mfres";

    private static readonly Color s_stone = Color.FromArgb(150, 140, 120);

    public static EntityScene Build()
    {
        using var world = new World();
        var models = new List<SceneEntities>();
        var ids = new Dictionary<string, Entity>
        {
            ["camera"] = world.Spawn(new LocalTransform(new(2.5f, 9f, 25f), Turn(-24, 0)), new CameraView()),
            ["sun"] = world.Spawn(new LocalTransform(default, Turn(-50, 35)), new DirectionalLightSource { Energy = 1.1f }),
        };

        Block("floor", new(0, -0.5f, 8), new(40, 1, 40), 0, Color.FromArgb(92, 104, 96));
        // A hill along x = 0: a 15° ramp up from z = 2, a 3 m top 1.55 m high, a ramp down to z ≈ 16.6 (solid wedges).
        Block("rampUp", new(0, -1.156f, 5.416f), new(4, 4, 6), -15, s_stone);
        Block("top", new(0, -0.45f, 9.3f), new(4, 4, 3), 0, s_stone);
        Block("rampDown", new(0, -1.156f, 13.184f), new(4, 4, 6), 15, s_stone);
        // Stairs along x = −10: eight steps up from z = 2 to a 2 m landing 1.36 m high and eight down (solid boxes).
        for (var i = 1; i <= 8; i++)
        {
            var from = 2f + (i - 1) * 0.28f;
            var to = 2f + 2f * 8 * 0.28f + 2f - (i - 1) * 0.28f;
            Block($"stair{i}", new(-10, i * 0.17f / 2f, (from + to) / 2f), new(2.4f, i * 0.17f, to - from), 0, i % 2 == 0 ? s_stone : Color.FromArgb(135, 126, 108));
        }

        // Ridges 10 cm high across the return lane at x = −5.
        for (var i = 0; i < 12; i++)
            Block($"ridge{i}", new(-5, 0, 3 + i * 0.8f), new(3, 0.1414f, 0.1414f), 45, Color.FromArgb(120, 110, 96));

        var loop = Around(new(0, 0, -1), new(0, 0, 19), new(-5, 0, 19), new(-5, 0, -1));
        var square = Around(new(4, 0, 1), new(4, 0, 8), new(7, 0, 8), new(7, 0, 1));
        var wide = Around(new(10, 0, -2), new(10, 0, 18), new(14, 0, 18), new(14, 0, -2));
        var outer = Around(new(1.3f, 0, -2.3f), new(1.3f, 0, 20.3f), new(-6.3f, 0, 20.3f), new(-6.3f, 0, -2.3f));
        var stairs = Around(new(-10, 0, -1), new(-10, 0, 13), new(-13, 0, 13), new(-13, 0, -1));

        // The capsule is as tall as the character, and its middle is that much above the feet.
        var capsule = new Collider3D(new CapsuleShape3D { Radius = 0.3f, Height = 1.8f }, new Vector3(0, 0.9f, 0), Quaternion.Identity);
        var model = ResourceLoader.Load<EntityScene>(Animation3DScene.CharacterPath);

        // The hill and the stairs are stone, the ridges wood, and the floor has no tag: it sounds as the first of them.
        foreach (var (id, entity) in ids)
        {
            if (world.Has<Body3D>(entity) && id != "floor")
                world.Add(entity, new SurfaceTag(id.StartsWith("ridge", StringComparison.Ordinal) ? "wood" : "stone"));
        }

        var shoes = Steps(new(ImpactMaterial.Flesh, 0.35f), new(ImpactMaterial.Stone, 0.6f), new(ImpactMaterial.Wood, 1f));
        var metalFeet = Steps(new(ImpactMaterial.Metal, 0.35f), new(ImpactMaterial.Metal, 0.25f), new(ImpactMaterial.Wood, 0.8f));

        var walker = Character("walker", new(0, 0, -1), loop, "walk", pause: 0.8f);
        world.Get<Patrol>(walker).Waves = true;
        world.Get<Animator>(ids["walkerModel"]) = new Animator(ResourceHandle.Of(WaveClips(world.Read<Skeleton>(models[0]["Armature"]).Rig.Value!)), "wave") { Skeleton = models[0]["Armature"] };
        Character("limper", new(4, 0, 1), square, "limp", pause: 1.2f);
        Character("runner", new(10, 0, -2), wide, "run", pause: 0f);
        Character("climber", new(-10, 0, -1), stairs, "walk", pause: 0.5f);
        var matcher = Character("matcher", new(1.3f, 0, -2.3f), outer, "walk", pause: 0.8f);
        world.Get<Walker>(matcher).Settings = ResourceHandle.Of(new WalkerSettings { Database = ResourceLoader.Load<MotionDatabase>(MotionDatabasePath) });
        var tag = ResourceHandle.Of(new LabelStyle { FontSize = 40, OutlineSize = 10, Billboard = BillboardMode.Enabled });
        Tag("walkerTag", walker, "Procedural gait");
        Tag("matcherTag", matcher, "Motion matching");
        Robot(new(-5, 0, 19), loop);
        return EntityScene.FromWorld(world, ids, PlainSky(), models);

        void Block(string id, Vector3 place, Vector3 size, float slope, Color color) => ids[id] = world.Spawn(
            new LocalTransform(place, Turn(slope, 0)), new Body3D(BodyMode.Static), new Collider3D(new BoxShape3D { Size = size }), Plain(new BoxMesh { Size = size }, color));

        Entity Body(string id, Vector3 place, ResourceHandle<Loop> route, float pause, int next, Body3D body)
        {
            var entity = ids[id] = world.Spawn(new LocalTransform(place), body, capsule, new BodyVelocity3D(), new Patrol { Loop = route, Pause = pause, Next = next });
            world.Add(entity, new Character3D());
            return entity;
        }

        Entity Character(string id, Vector3 place, ResourceHandle<Loop> route, string style, float pause)
        {
            // Clear of the bodies of its ragdoll, which are on layer 2 (RagdollSystems).
            var body = Body(id, place, route, pause, 1, new Body3D(BodyMode.Kinematic) { Layer = CollisionLayers.Layer(3), Mask = CollisionLayers.Layer(1) });
            var figure = model.Spawn(world);
            models.Add(figure);
            ids[id + "Model"] = figure["character"];
            world.Add(figure["character"], new Parent(body));
            world.Add(figure["Armature"], new Topples());
            world.Add(body, new Walker(figure["Armature"]) { Style = style });
            world.Add(body, new Footsteps(shoes));
            return body;
        }

        void Tag(string id, Entity on, string text) =>
            ids[id] = world.Spawn(new LocalTransform(new(0, 2.15f, 0)), new Parent(on), new TextLabel(text, tag));

        // A box robot, as MOTH's: origin at the feet, forward −Z, legs ending under the knees.
        void Robot(Vector3 place, ResourceHandle<Loop> route)
        {
            var body = Body("robot", place, route, 0f, 3, new Body3D(BodyMode.Kinematic));
            world.Add(body, new Walker { Settings = ResourceHandle.Of(new WalkerSettings { LegEnd = new Vector3(0, -0.44f, 0) }) });
            world.Add(body, new LooksAtCamera());
            world.Add(body, new Footsteps(metalFeet) { VolumeDb = -9f, Weight = 60f });
            var shell = Color.FromArgb(70, 130, 180);
            var joint = Color.FromArgb(40, 44, 52);
            var pelvis = Joint("pelvis", body, HumanoidBone.Hips, new(0, 0.95f, 0));
            Part(pelvis, Vector3.Zero, new(0.34f, 0.16f, 0.22f), joint);
            var torso = Joint("torso", pelvis, HumanoidBone.Spine, new(0, 0.08f, 0));
            Part(torso, new(0, 0.33f, 0), new(0.46f, 0.4f, 0.27f), shell);
            var head = Joint("head", torso, HumanoidBone.Head, new(0, 0.62f, 0));
            Part(head, new(0, 0.12f, 0), new(0.22f, 0.25f, 0.25f), shell);
            Part(head, new(0, 0.14f, -0.12f), new(0.18f, 0.06f, 0.02f), Color.FromArgb(250, 200, 60)); // the visor
            Side("L", -1f, HumanoidBone.LeftUpperArm, HumanoidBone.LeftLowerArm, HumanoidBone.LeftUpperLeg, HumanoidBone.LeftLowerLeg);
            Side("R", 1f, HumanoidBone.RightUpperArm, HumanoidBone.RightLowerArm, HumanoidBone.RightUpperLeg, HumanoidBone.RightLowerLeg);

            void Side(string side, float x, HumanoidBone upperArm, HumanoidBone lowerArm, HumanoidBone upperLeg, HumanoidBone lowerLeg)
            {
                var shoulder = Joint("shoulder" + side, torso, upperArm, new(x * 0.3f, 0.48f, 0));
                Part(shoulder, new(0, -0.17f, 0), new(0.09f, 0.28f, 0.09f), shell);
                var elbow = Joint("elbow" + side, shoulder, lowerArm, new(0, -0.32f, 0), bent: 15);
                Part(elbow, new(0, -0.14f, 0), new(0.11f, 0.27f, 0.11f), joint);
                var hip = Joint("hip" + side, pelvis, upperLeg, new(x * 0.11f, -0.05f, 0));
                Part(hip, new(0, -0.2f, 0), new(0.14f, 0.4f, 0.15f), shell);
                var knee = Joint("knee" + side, hip, lowerLeg, new(0, -0.42f, 0));
                Part(knee, new(0, -0.2f, 0), new(0.12f, 0.4f, 0.12f), joint);
                Part(knee, new(0, -0.41f, -0.04f), new(0.13f, 0.06f, 0.24f), joint);
            }

            Entity Joint(string id, Entity parent, HumanoidBone bone, Vector3 at, float bent = 0) =>
                ids[id] = world.Spawn(new LocalTransform(at, Turn(bent, 0)), new Parent(parent), new WalkerJoint(body, bone));

            void Part(Entity parent, Vector3 centre, Vector3 size, Color color) =>
                world.Spawn(new LocalTransform(centre), new Parent(parent), Plain(new BoxMesh { Size = size }, color));
        }
    }

    private static ResourceHandle<StepSounds> Steps((ImpactMaterial Material, float Size) floor, (ImpactMaterial Material, float Size) stone, (ImpactMaterial Material, float Size) wood)
    {
        return ResourceHandle.Of(new StepSounds { Surfaces = [Surface("floor", floor), Surface("stone", stone), Surface("wood", wood)] });

        static StepSurface Surface(string tag, (ImpactMaterial Material, float Size) hit) => new(tag, ImpactSound.Of(hit.Material, hit.Size, fullImpulse: 12f));
    }

    private static ResourceHandle<Loop> Around(params Vector3[] points) => ResourceHandle.Of(new Loop { Points = points });

    // A right-hand wave, looping, baked on the character's own skeleton.
    private const string Wave = """
        {
          "model": "Assets/Models/Character/character.glb",
          "library": "Assets/Models/Character/character_anims.mfres",
          "name": "wave",
          "length": 1.0,
          "loop": "Linear",
          "root": "inPlace",
          "keys": [
            { "t": 0.0, "pose": "stand", "joints": { "RightUpperArm": { "flex": 15, "abduct": 75, "twist": -25 }, "RightLowerArm": { "flex": 100 } } },
            { "t": 0.5, "pose": "stand", "joints": { "RightUpperArm": { "flex": 15, "abduct": 75, "twist": 25 }, "RightLowerArm": { "flex": 100 } } },
            { "t": 1.0, "pose": "stand", "joints": { "RightUpperArm": { "flex": 15, "abduct": 75, "twist": -25 }, "RightLowerArm": { "flex": 100 } } }
          ]
        }
        """;

    private static AnimationLibrary WaveClips(Rig bones)
    {
        var skeleton = bones.CreatePose(); // what the baker poses
        var library = new AnimationLibrary();
        library.Add("wave", PoseBaker.Bake(PoseScriptParser.Parse(Wave), new HumanoidRig(skeleton, HumanoidMap.Detect(skeleton, null, out _)), "Armature").Animation);
        return library;
    }
}
