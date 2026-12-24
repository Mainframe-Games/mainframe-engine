using System.Numerics;
using BenchmarkDotNet.Attributes;
using MainframeEngine.Ecs;

namespace MainframeEngine.Benchmarks;

/// <summary>
/// Keyframe animation (G1a, docs/animation/animation.md): one update of an animator of 1 000 lamps, each with position,
/// rotation, a colour and a cubic value track, playing alone and during a crossfade.
/// </summary>
[MemoryDiagnoser]
public class AnimationBenchmarks
{
    private SceneTree _entities = null!;
    private Animators _animators = null!;

    [GlobalSetup(Target = nameof(AnimationEvaluate1k))]
    public void Setup() => Build(blend: false);

    [GlobalSetup(Target = nameof(AnimationEvaluate1kCrossfade))]
    public void SetupCrossfade() => Build(blend: true);

    private void Build(bool blend)
    {
        _entities = new SceneTree(new ServerRegistry());
        var world = _entities.World;
        _animators = new Animators(world);
        var library = new AnimationLibrary();
        var animator = world.Spawn(new Animator(ResourceHandle.Of(library), "a"));
        var a = new Animation { ResourceName = "a", Length = 2f, LoopMode = AnimationLoopMode.Linear };
        var b = new Animation { ResourceName = "b", Length = 2f, LoopMode = AnimationLoopMode.Linear };
        for (var i = 0; i < 1000; i++)
        {
            var path = $"N{i}";
            world.Spawn(new LocalTransform(Vector3.Zero), new OmniLightSource(), new AnimationTarget(animator, path));
            foreach (var animation in new[] { a, b })
            {
                animation.AddTrack(new Position3DTrack { Path = path, Times = [0f, 1f], Values = [Vector3.Zero, Vector3.One] });
                animation.AddTrack(new Rotation3DTrack { Path = path, Times = [0f, 1f], Values = [Quaternion.Identity, Quaternion.CreateFromAxisAngle(Vector3.UnitY, 1f)] });
                animation.AddTrack(new ValueTrack { Path = path, Property = "Color", Components = 3, Times = [0f, 1f], Values = [1, 0, 0, 0, 1, 0] });
                animation.AddTrack(new ValueTrack { Path = path, Property = "Energy", Times = [0f, 1f], Values = [0f, 5f], Interpolation = AnimationInterpolation.Cubic });
            }
        }

        library.Animations.Add(a);
        library.Animations.Add(b);
        _animators.Advance(0.1f, fixedStep: false);
        if (blend)
            world.Get<Animator>(animator).Play("b", blend: 1e6f);
        _animators.Advance(0.1f, fixedStep: false);
    }

    [Benchmark]
    public void AnimationEvaluate1k() => _animators.Advance(1f / 60f, fixedStep: false);

    [Benchmark]
    public void AnimationEvaluate1kCrossfade() => _animators.Advance(1f / 60f, fixedStep: false);

    private const int Characters = 200;
    private const int Bones = 50;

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

    /// <summary>One frame of 200 characters with 50 bones each (#366, #377): 10 000 bones, position and rotation, to skeleton space, and the transforms of the world.</summary>
    [Benchmark]
    public void EntityPoses10k()
    {
        _animators.Advance(1f / 60f, fixedStep: false);
        _entities.World.PropagateTransforms();
    }

    private World _entityLegs = null!;
    private Entity[] _goals = null!;
    private int _legsFrame;

    [GlobalSetup(Target = nameof(EntityLegIk1k))]
    public void SetupEntityLegs()
    {
        _entities = new SceneTree(new ServerRegistry());
        _entityLegs = _entities.World;
        _goals = new Entity[1000];
        var rig = ResourceHandle.Of(ProceduralLocomotionBenchmarks.Humanoid());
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

    /// <summary>One frame of 500 characters whose two feet follow goals attached to them (#368, #377): 1 000 chains solved, and every bone's matrix.</summary>
    [Benchmark]
    public void EntityLegIk1k()
    {
        var height = 0.2f + 0.1f * MathF.Sin(_legsFrame++ * 0.1f);
        for (var i = 0; i < _goals.Length; i++)
            _entityLegs.Get<LocalTransform>(_goals[i]).Translation = new Vector3((i & 1) == 0 ? 0.1f : -0.1f, height, 0.1f);
        _entityLegs.PropagateTransforms();
    }
}
