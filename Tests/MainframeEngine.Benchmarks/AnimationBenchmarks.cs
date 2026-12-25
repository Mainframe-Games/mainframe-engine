using System.Numerics;
using BenchmarkDotNet.Attributes;
using MainframeEngine.Ecs;

namespace MainframeEngine.Benchmarks;

/// <summary>
/// Keyframe animation (G1a, docs/animation/animation.md): one update of a player animating 1 000 nodes, each with position,
/// rotation, a colour and a sub-component value track, playing alone and during a crossfade.
/// </summary>
[MemoryDiagnoser]
public class AnimationBenchmarks
{
    private AnimationPlayer _player = null!;
    private AnimationPlayer _blending = null!;

    public sealed class Animated : Node3D
    {
        [Export] public System.Drawing.Color Tint { get; set; } = System.Drawing.Color.White;

        [Export] public Vector2 Offset { get; set; }
    }

    [GlobalSetup(Targets = [nameof(AnimationEvaluate1k), nameof(AnimationEvaluate1kCrossfade)])]
    public void Setup()
    {
        _player = Build(blend: false);
        _blending = Build(blend: true);
    }

    private static AnimationPlayer Build(bool blend)
    {
        var tree = new SceneTree(new ServerRegistry());
        var scene = new Node3D { Name = "Scene" };
        tree.ChangeScene(scene);
        var a = new Animation { ResourceName = "a", Length = 2f, LoopMode = AnimationLoopMode.Linear };
        var b = new Animation { ResourceName = "b", Length = 2f, LoopMode = AnimationLoopMode.Linear };
        for (var i = 0; i < 1000; i++)
        {
            var path = $"N{i}";
            scene.AddChild(new Animated { Name = path });
            foreach (var animation in new[] { a, b })
            {
                animation.AddTrack(new Position3DTrack { Path = path, Times = [0f, 1f], Values = [Vector3.Zero, Vector3.One] });
                animation.AddTrack(new Rotation3DTrack { Path = path, Times = [0f, 1f], Values = [Quaternion.Identity, Quaternion.CreateFromAxisAngle(Vector3.UnitY, 1f)] });
                animation.AddTrack(new ValueTrack { Path = path, Property = "Tint", Components = 4, Times = [0f, 1f], Values = [1, 0, 0, 1, 0, 1, 0, 1] });
                animation.AddTrack(new ValueTrack { Path = path, Property = "Offset:y", Times = [0f, 1f], Values = [0f, 5f], Interpolation = AnimationInterpolation.Cubic });
            }
        }

        var player = new AnimationPlayer { Name = "Player", CallbackModeProcess = AnimationCallbackMode.Manual };
        var library = new AnimationLibrary();
        library.Animations.Add(a);
        library.Animations.Add(b);
        player.AddAnimationLibrary("", library);
        scene.AddChild(player);
        player.Play("a");
        if (blend)
            player.Play("b", customBlend: 1e6);
        player.Advance(0.1);
        return player;
    }

    [Benchmark]
    public void AnimationEvaluate1k() => _player.Advance(1.0 / 60);

    [Benchmark]
    public void AnimationEvaluate1kCrossfade() => _blending.Advance(1.0 / 60);

    private const int Characters = 200;
    private const int Bones = 50;
    private SceneTree _crowd = null!;
    private AnimationPlayer[] _characters = null!;

    [GlobalSetup(Target = nameof(SkeletonPoses10k))]
    public void SetupCrowd()
    {
        _crowd = new SceneTree(new ServerRegistry());
        var library = WalkOfAllBones();
        _characters = new AnimationPlayer[Characters];
        for (var i = 0; i < Characters; i++)
        {
            var root = new Node3D { Name = $"C{i}" };
            var skeleton = new Skeleton3D
            {
                Name = "Skeleton",
                BoneNames = [.. Enumerable.Range(0, Bones).Select(b => $"B{b}")],
                BoneParents = [.. Enumerable.Range(0, Bones).Select(b => b - 1)],
                BoneRests = [.. Enumerable.Repeat(Transform3D.Identity, Bones)],
            };
            var player = new AnimationPlayer { Name = "Player", CallbackModeProcess = AnimationCallbackMode.Manual };
            player.AddAnimationLibrary("", library);
            root.AddChild(skeleton);
            root.AddChild(player);
            _crowd.Root.AddChild(root);
            player.Play("walk", customSpeed: 1f + i * 0.001f);
            _characters[i] = player;
        }

        SkeletonPoses10k();
    }

    private static AnimationLibrary WalkOfAllBones()
    {
        var clip = new Animation { ResourceName = "walk", Length = 2f, LoopMode = AnimationLoopMode.Linear };
        for (var b = 0; b < Bones; b++)
        {
            clip.AddTrack(new Position3DTrack { Path = "Skeleton", Bone = $"B{b}", Times = [0f, 1f], Values = [Vector3.Zero, Vector3.One] });
            clip.AddTrack(new Rotation3DTrack { Path = "Skeleton", Bone = $"B{b}", Times = [0f, 0.5f, 1f, 1.5f], Values = [.. Enumerable.Range(0, 4).Select(k => Quaternion.CreateFromAxisAngle(Vector3.UnitY, k * 0.3f))] });
        }

        var library = new AnimationLibrary();
        library.Animations.Add(clip);
        return library;
    }

    /// <summary>One frame of 200 characters with 50 bones each (#366): 10 000 bones, position and rotation, to skeleton space.</summary>
    [Benchmark]
    public void SkeletonPoses10k()
    {
        foreach (var player in _characters)
            player.Advance(1.0 / 60);
        _crowd.FlushDeferred();
    }

    private SceneTree _entities = null!;
    private Animators _animators = null!;

    [GlobalSetup(Target = nameof(EntityPoses10k))]
    public void SetupEntities()
    {
        _entities = new SceneTree(new ServerRegistry());
        _animators = new Animators(_entities.World);
        var library = ResourceHandle.Of(WalkOfAllBones());
        var rig = ResourceHandle.Of(new Rig
        {
            BoneNames = [.. Enumerable.Range(0, Bones).Select(b => $"B{b}")],
            BoneParents = [.. Enumerable.Range(0, Bones).Select(b => b - 1)],
            BoneRests = [.. Enumerable.Repeat(Transform3D.Identity, Bones)],
        });
        for (var i = 0; i < Characters; i++)
            _entities.World.Spawn(new LocalTransform(Vector3.Zero), default(GlobalTransform), new Skeleton(rig), new Animator(library, "walk") { Speed = 1f + i * 0.001f });
        EntityPoses10k();
    }

    /// <summary>The same characters as entities (#377), with the transforms of the world.</summary>
    [Benchmark]
    public void EntityPoses10k()
    {
        _animators.Advance(1f / 60f, fixedStep: false);
        _entities.World.PropagateTransforms();
    }

    private SceneTree _legs = null!;
    private Node3D[] _targets = null!;
    private int _legsFrame;

    [GlobalSetup(Target = nameof(LegIk1k))]
    public void SetupLegs()
    {
        _legs = new SceneTree(new ServerRegistry());
        _targets = new Node3D[1000];
        for (var i = 0; i < _targets.Length / 2; i++)
        {
            var root = new Node3D { Name = $"C{i}", Position = new Vector3(i % 25, 0, i / 25) };
            var skeleton = ProceduralLocomotionBenchmarks.Humanoid();
            root.AddChild(skeleton);
            for (var s = 0; s < 2; s++)
            {
                var side = s == 0 ? "Left" : "Right";
                root.AddChild(_targets[i * 2 + s] = new Node3D { Name = side + "Target" });
                skeleton.AddChild(new TwoBoneIk3D
                {
                    Name = side + "Ik",
                    RootBone = $"mixamorig:{side}UpLeg",
                    MiddleBone = $"mixamorig:{side}Leg",
                    EndBone = $"mixamorig:{side}Foot",
                    Target = $"../../{side}Target",
                });
            }

            _legs.Root.AddChild(root);
        }

        LegIk1k();
    }

    private World _entityLegs = null!;
    private Entity[] _goals = null!;

    [GlobalSetup(Target = nameof(EntityLegIk1k))]
    public void SetupEntityLegs()
    {
        _entities = new SceneTree(new ServerRegistry());
        _entityLegs = _entities.World;
        _goals = new Entity[1000];
        var rig = ResourceHandle.Of(Rig.From(ProceduralLocomotionBenchmarks.Humanoid()));
        for (var i = 0; i < _goals.Length / 2; i++)
        {
            var place = new LocalTransform(new Vector3(i % 25, 0, i / 25));
            var character = _entityLegs.Spawn(place, default(GlobalTransform), new Skeleton(rig));
            for (var s = 0; s < 2; s++)
            {
                var side = s == 0 ? "Left" : "Right";
                var ik = new BoneIk(character, $"mixamorig:{side}UpLeg", $"mixamorig:{side}Leg", $"mixamorig:{side}Foot");
                _goals[(i * 2) + s] = _entityLegs.Spawn(new LocalTransform(Vector3.Zero), default(GlobalTransform), new Parent(character), ik);
            }
        }

        EntityLegIk1k();
    }

    /// <summary>The same legs as entities (#377), whose goals are attached to the character.</summary>
    [Benchmark]
    public void EntityLegIk1k()
    {
        var height = 0.2f + 0.1f * MathF.Sin(_legsFrame++ * 0.1f);
        for (var i = 0; i < _goals.Length; i++)
            _entityLegs.Get<LocalTransform>(_goals[i]).Translation = new Vector3((i & 1) == 0 ? 0.1f : -0.1f, height, 0.1f);
        _entityLegs.PropagateTransforms();
    }

    /// <summary>One frame of 500 characters whose two feet follow targets (#368): 1 000 chains solved, and every bone's matrix.</summary>
    [Benchmark]
    public void LegIk1k()
    {
        var height = 0.2f + 0.1f * MathF.Sin(_legsFrame++ * 0.1f);
        for (var i = 0; i < _targets.Length; i++)
            _targets[i].Position = new Vector3((i & 1) == 0 ? 0.1f : -0.1f, height, 0.1f);
        _legs.Tick(new GameTime { DeltaTime = 1f / 60f, FrameCount = 1 });
    }
}
