using System.Numerics;

namespace MainframeEngine.Ecs;

/// <summary>
/// Plays the <see cref="Animator"/>s of a world (docs/animation/entities.md#clips). What starts is prepared on the calling thread; then each animator goes on and writes
/// its pose on the job workers, as they do not touch each other; then the events are sent, in the order of the entities.
/// </summary>
internal sealed class Animators : IJobChunk
{
    private const int PerChunk = 8; // a pose of 50 bones takes a few microseconds

    private static readonly ProfilerMarker s_marker = new("Animators");
    private static readonly Transform3D[] s_noRests = [];

    private readonly World _world;
    private readonly Query _animators;
    private readonly Query _targets;
    private readonly EntitySlots<Playing> _slots = new();
    private readonly Dictionary<Entity, List<(StringName Path, Entity Entity)>> _targetsOf = [];
    private readonly HashSet<(ResourceHandle<AnimationLibrary>, StringName)> _reported = [];
    private Playing[] _running = new Playing[16];
    private int _runningCount;
    private int _targetCount;
    private int _targetsVersion;
    private ulong _lastTargets;
    private uint _step;
    private double _delta;

    public Animators(World world)
    {
        _world = world;
        _animators = world.Query<Animator>();
        _targets = world.Query<AnimationTarget>();
        world.AdvanceChangeTick();
    }

    /// <summary>Animators with something to play, for tests.</summary>
    internal int InUse => _slots.InUse;

    /// <summary>A clip and where it is.</summary>
    private sealed class Playback
    {
        public BoundClip? Clip;
        public double Position;
        public float Speed;

        /// <summary>1 or −1: which way a clip goes that goes back and forth.</summary>
        public float Direction = 1f;

        /// <summary>The next step raises the events at its start too.</summary>
        public bool Starts;

        public Vector3 RootPosition;
        public float RootYaw;
    }

    /// <summary>A clip on the bones and targets of one animator.</summary>
    private sealed class BoundClip(Animation animation, StringName name)
    {
        public readonly Animation Animation = animation;
        public readonly StringName Name = name;
        public int Version;
        public BoundTrack[]? Bones;
        public BoundTrack[]? Targets;
        public BoundTrack[]? Values;
        public int[] Moves = []; // the targets whose place it writes
        public (float[] Times, Mark[] Marks)[] Events = [];
        public RootMotionTracks Root;
    }

    /// <summary>A key of an event, method or audio track.</summary>
    private readonly record struct Mark(StringName Name, Entity Target = default, StringName Arguments = default, ResourceHandle<AudioStream> Sound = default, float From = 0f);

    private sealed class Playing
    {
        public Entity Owner;
        public ResourceHandle<AnimationLibrary> Library;
        public StringName Name; // of the clip that was asked for, also when there is none
        public StringName RootBone;
        public Playback Current = new();
        public Playback Before = new();
        public bool Blends;
        public bool FromSnapshot;
        public double BlendTime;
        public double BlendElapsed;
        public readonly Dictionary<Animation, BoundClip> Clips = new(ReferenceEqualityComparer.Instance);

        // The skeleton's bones, and the targets as bones of a skeleton of its own.
        public SkeletonPose? Pose;
        public int BonesVersion;
        public PoseMixer? Bones;
        public readonly SkeletonPose TargetPose = new();
        public PoseMixer? Targets;
        public Entity[] TargetEntities = [];
        public bool[] Moved = []; // the targets whose place a clip writes now
        public ValueMixer Values = new();
        public int TargetsVersion = -1;
        public PoseMixer.RootBone Root;

        // The step.
        public bool Shows;
        public float Speed;
        public bool RootVertical;
        public bool Finishes;
        public Vector3 RootPosition;
        public float RootYaw;
        public readonly List<Mark> Events = [];

        /// <summary>Takes note of the targets that the current clip moves; with <paramref name="more"/>, besides those before.</summary>
        public void Moves(bool more)
        {
            if (!more)
                Array.Clear(Moved);
            foreach (var target in Current.Clip?.Moves ?? [])
                Moved[target] = true;
        }

        public void Forget()
        {
            Clips.Clear();
            (Current.Clip, Before.Clip) = (null, null);
            (Library, Name, RootBone) = (default, default, default);
            (Pose, Bones, Targets) = (null, null, null);
            TargetEntities = [];
            Moved = [];
            Values = new ValueMixer();
            (Blends, FromSnapshot) = (false, false);
            TargetsVersion = -1;
        }
    }

    /// <summary>Plays on by <paramref name="delta"/> seconds.</summary>
    /// <param name="delta">Seconds.</param>
    /// <param name="fixedStep">Which animators: those with this <see cref="Animator.FixedStep"/>.</param>
    /// <param name="jobs">The workers; null for the shared ones.</param>
    public void Advance(double delta, bool fixedStep, JobScheduler? jobs = null)
    {
        using var scope = s_marker.Auto();
        FindTargets();
        _world.Skeletons.Prepare(); // new ones get no pose while a query is gone through
        _delta = delta;
        _step++;
        _runningCount = 0;
        _slots.Begin();
        foreach (var chunk in _animators)
        {
            var entities = chunk.Entities;
            var animators = chunk.ReadColumn<Animator>();
            for (var i = 0; i < animators.Length; i++)
            {
                var met = _slots.Meet(animators[i].Slot, entities[i]);
                if (animators[i].FixedStep != fixedStep)
                    continue;
                if (!met && animators[i].Clip.IsEmpty)
                    continue;
                if (Prepare(ref chunk.Column<Animator>()[i], entities[i], met) is not { } playing)
                    continue;
                if (_runningCount == _running.Length)
                    Array.Resize(ref _running, _runningCount * 2);
                _running[_runningCount++] = playing;
            }
        }

        _slots.TakeBack(static playing => playing.Forget());
        var chunks = (_runningCount + PerChunk - 1) / PerChunk;
        if (chunks > 1)
            (jobs ?? Jobs.Shared).Schedule(chunks, this, default, s_marker).Complete();
        else if (chunks == 1)
            ((IJobChunk)this).Execute(0, 0);

        for (var i = 0; i < _runningCount; i++)
            Report(_running[i]);
        Array.Clear(_running, 0, _runningCount);
    }

    void IJobChunk.Execute(int chunk, int thread)
    {
        var end = Math.Min(_runningCount, (chunk + 1) * PerChunk);
        for (var i = chunk * PerChunk; i < end; i++)
            Step(_running[i]);
    }

    // ── On the calling thread ──────────────────────────────────────────────────

    private void FindTargets()
    {
        var count = 0;
        var changed = false;
        foreach (var chunk in _targets)
        {
            count += chunk.Count;
            changed |= chunk.HasChanged<AnimationTarget>(_lastTargets);
        }

        _lastTargets = _world.ChangeTick;
        _world.AdvanceChangeTick();
        if (!changed && count == _targetCount)
            return;
        _targetCount = count;
        _targetsVersion++;
        _targetsOf.Clear();
        foreach (var chunk in _targets)
        {
            var targets = chunk.ReadColumn<AnimationTarget>();
            for (var i = 0; i < targets.Length; i++)
            {
                if (!_targetsOf.TryGetValue(targets[i].Animator, out var list))
                    _targetsOf.Add(targets[i].Animator, list = []);
                list.Add((targets[i].Path, chunk.Entities[i]));
            }
        }
    }

    // Starts what is to start; null when nothing goes on.
    private Playing? Prepare(ref Animator animator, Entity entity, bool met)
    {
        (animator.RootPosition, animator.RootYaw) = (Vector3.Zero, 0f); // of one step only
        if (!met)
        {
            animator.Slot = _slots.Give(entity, static () => new Playing());
            _slots[animator.Slot].Forget();
        }

        var playing = _slots[animator.Slot];
        playing.Owner = entity;
        var changed = Resolve(playing, animator, entity);
        var starts = !met || animator.Restarts || playing.Name != animator.Clip || playing.Library != animator.Library;
        if (starts)
            Start(playing, ref animator);
        else if (playing.Current.Clip is { } bound && bound.Version != bound.Animation.Version)
        {
            playing.Current.Clip = Bind(playing, bound.Animation, bound.Name);
            playing.Moves(more: true);
        }

        animator.Restarts = false;
        if (playing.Current.Clip is not { } clip)
        {
            animator.Seeks = false;
            return null;
        }

        if (animator.Seeks)
        {
            playing.Current.Position = Math.Clamp(animator.SeekTo, 0, Math.Max(clip.Animation.Length, 0));
            playing.Current.Starts = false;
            animator.Position = playing.Current.Position;
            animator.Finished = false;
        }

        var stands = animator.Paused || animator.Finished;
        var shows = starts || animator.Seeks || stands;
        if (stands && !starts && !animator.Seeks && !changed)
            return null;
        animator.Seeks = false;
        if (playing.Pose is { } pose)
        {
            if (pose.AnimatedStep == _step)
            {
                Report(animator, "another animator moves its skeleton");
                return null;
            }

            pose.AnimatedStep = _step;
        }

        playing.Shows = shows; // the first frame shows where it starts
        playing.Speed = shows ? 0f : animator.Speed;
        playing.Current.Speed = animator.Speed;
        playing.RootVertical = animator.RootVertical;
        return playing;
    }

    // The bones and targets it moves; true when they are others than before.
    private bool Resolve(Playing playing, in Animator animator, Entity entity)
    {
        var pose = _world.Skeletons.PoseOf(animator.Skeleton.IsNull ? entity : animator.Skeleton);
        if (ReferenceEquals(pose, playing.Pose) && (pose is null || pose.BonesVersion == playing.BonesVersion) && playing.TargetsVersion == _targetsVersion && playing.RootBone == animator.RootBone)
            return false;
        var sameBones = ReferenceEquals(pose, playing.Pose) && (pose is null || pose.BonesVersion == playing.BonesVersion);
        if (!sameBones)
        {
            playing.Pose = pose;
            playing.BonesVersion = pose?.BonesVersion ?? 0;
            playing.Bones = pose is null ? null : new PoseMixer(pose);
        }

        var changed = !sameBones || playing.RootBone != animator.RootBone;
        if (playing.TargetsVersion != _targetsVersion)
        {
            playing.TargetsVersion = _targetsVersion;
            changed |= FindTargets(playing, entity);
        }

        if (!sameBones || playing.RootBone != animator.RootBone)
        {
            playing.RootBone = animator.RootBone;
            playing.Root = new PoseMixer.RootBone { Bone = -1 };
            var bone = pose is null || animator.RootBone.IsEmpty ? -1 : pose.FindBone(animator.RootBone.Value);
            if (bone >= 0)
            {
                pose!.RestOf(bone).Decompose(out var position, out var rotation, out _);
                playing.Root = new PoseMixer.RootBone { Bone = bone, RestPosition = position, RestYaw = RootMotionTracks.Yaw(rotation) };
            }
            else if (pose is not null && !animator.RootBone.IsEmpty)
            {
                Report(animator, $"the skeleton has no bone '{animator.RootBone}'; no root motion");
            }
        }

        if (!changed)
            return false;

        // The clips it knows are bound to what was there before.
        playing.Clips.Clear();
        playing.Blends = playing.FromSnapshot = false;
        if (playing.Current.Clip is { } clip)
            playing.Current.Clip = Bind(playing, clip.Animation, clip.Name);
        playing.Moves(more: false);
        return true;
    }

    // False when it moves the same targets as before.
    private bool FindTargets(Playing playing, Entity entity)
    {
        if (!_targetsOf.TryGetValue(entity, out var targets))
        {
            if (playing.TargetEntities.Length == 0)
                return false;
            targets = [];
        }

        var same = targets.Count == playing.TargetEntities.Length;
        for (var i = 0; same && i < targets.Count; i++)
            same = targets[i].Entity == playing.TargetEntities[i] && targets[i].Path.Value == playing.TargetPose.NameOf(i);
        if (same)
            return false;

        var entities = new Entity[targets.Count];
        var names = new string[targets.Count];
        var parents = new int[targets.Count];
        var rests = targets.Count == 0 ? s_noRests : new Transform3D[targets.Count];
        for (var i = 0; i < targets.Count; i++)
        {
            (names[i], entities[i], parents[i]) = (targets[i].Path.Value, targets[i].Entity, -1);
            var place = _world.TryGet<LocalTransform>(entities[i], out var there) ? there : LocalTransform.Identity;
            rests[i] = Transform3D.FromTrs(place.Translation, place.Rotation, place.Scale);
        }

        playing.TargetEntities = entities;
        playing.Moved = new bool[targets.Count];
        playing.Values = new ValueMixer();
        playing.TargetPose.SetBones(names, parents, rests);
        playing.Targets = targets.Count == 0 ? null : new PoseMixer(playing.TargetPose);
        return true;
    }

    private void Start(Playing playing, ref Animator animator)
    {
        (playing.Name, playing.Library) = (animator.Clip, animator.Library);
        animator.Finished = false;
        animator.Position = 0;
        if (animator.Clip.IsEmpty)
        {
            playing.Current.Clip = null;
            playing.Blends = false;
            return;
        }

        if (animator.Library.Value?.Get(animator.Clip.Value) is not { } animation)
        {
            Report(animator, "the library has no such clip");
            playing.Current.Clip = null;
            playing.Blends = false;
            return;
        }

        var clip = Bind(playing, animation, animator.Clip);
        if (animator.Blend > 0f && playing.Current.Clip is not null)
        {
            // A start during a crossfade goes from the mix as it is, held still.
            playing.FromSnapshot = playing.Blends;
            TakeTargets(playing);
            if (playing.FromSnapshot)
            {
                playing.Bones?.CaptureSnapshot();
                playing.Targets?.CaptureSnapshot();
                playing.Values.CaptureSnapshot();
            }

            (playing.Before, playing.Current) = (playing.Current, playing.Before);
            playing.Blends = true;
            (playing.BlendTime, playing.BlendElapsed) = (animator.Blend, 0);
            playing.Bones?.CaptureBases(rests: true);
            playing.Targets?.CaptureBases(rests: false);
            playing.Values.CaptureBases();
        }
        else
        {
            playing.Blends = playing.FromSnapshot = false;
        }

        var current = playing.Current;
        (current.Clip, current.Direction, current.Starts) = (clip, 1f, true);
        playing.Moves(more: playing.Blends);
        current.Position = animator.Speed < 0f ? clip.Animation.Length : 0;
        animator.Position = current.Position;
    }

    // Where the targets are now, which others may have moved.
    private void TakeTargets(Playing playing)
    {
        for (var i = 0; i < playing.TargetEntities.Length; i++)
        {
            if (!_world.TryGet<LocalTransform>(playing.TargetEntities[i], out var place))
                continue;
            playing.TargetPose.SetPosition(i, place.Translation);
            playing.TargetPose.SetRotation(i, place.Rotation);
            playing.TargetPose.SetScale(i, place.Scale);
        }
    }

    private BoundClip Bind(Playing playing, Animation animation, StringName name)
    {
        if (playing.Clips.TryGetValue(animation, out var known) && known.Version == animation.Version && known.Name == name)
            return known;
        var clip = new BoundClip(animation, name) { Version = animation.Version };
        playing.Clips[animation] = clip;
        var bones = new List<BoundTrack>();
        var targets = new List<BoundTrack>();
        var moved = new HashSet<int>();
        var values = new List<BoundTrack>();
        var events = new List<(float[], Mark[])>();
        var left = 0;
        Position3DTrack? moves = null;
        Rotation3DTrack? turns = null;
        foreach (var track in animation.Tracks)
        {
            string? problem = null;
            switch (track)
            {
                case EventTrack marks:
                    events.Add((marks.Times, Array.ConvertAll(marks.Names, static name => new Mark(StringName.Of(name)))));
                    continue;
                case MethodTrack calls:
                    var called = TargetAt(playing, calls.Path);
                    events.Add((calls.Times, [.. calls.Methods.Select((method, i) => new Mark(StringName.Of(method), called, i < calls.Arguments.Length ? calls.Arguments[i] : ""))]));
                    continue;
                case AudioTrack sounds:
                    var emitter = TargetAt(playing, sounds.Path);
                    if (!emitter.IsNull && !_world.Has<AudioEmitter3D>(emitter) && !_world.Has<AudioEmitter2D>(emitter) && !_world.Has<AudioEmitter>(emitter))
                        problem = "the entity has no AudioEmitter";
                    else if (!emitter.IsNull)
                        events.Add((sounds.Times, [.. sounds.Streams.Select((stream, i) => new Mark(default, emitter, default, stream is null ? default : ResourceHandle.Of(stream), i < sounds.StartOffsets.Length ? sounds.StartOffsets[i] : 0f))]));
                    left += emitter.IsNull ? 1 : 0;
                    break;
                case ValueTrack or BezierTrack:
                    var target = TargetAt(playing, track.Path);
                    left += target.IsNull ? 1 : 0;
                    if (!target.IsNull && playing.Values.SlotFor(_world, target, track, out problem) is var slot and >= 0)
                        values.Add(new BoundTrack { Track = track, Slot = slot, Cursor = -1 });
                    break;
                case Position3DTrack or Rotation3DTrack or Scale3DTrack:
                    var (kind, bone) = track switch
                    {
                        Position3DTrack p => (PoseMixer.KindPosition, p.Bone),
                        Rotation3DTrack r => (PoseMixer.KindRotation, r.Bone),
                        _ => (PoseMixer.KindScale, ((Scale3DTrack)track).Bone),
                    };
                    var of = bone.Length > 0 ? playing.Bones : playing.Targets;
                    var index = of is null ? -1 : bone.Length > 0 ? playing.Pose!.FindBone(bone) : playing.TargetPose.FindBone(track.Path.Path);
                    if (index < 0 || (bone.Length == 0 && !_world.Has<LocalTransform>(playing.TargetEntities[index])))
                    {
                        left++;
                        continue;
                    }

                    (bone.Length > 0 ? bones : targets).Add(new BoundTrack { Track = track, Slot = of!.SlotFor(index, kind), Cursor = -1, Kind = kind });
                    if (bone.Length == 0)
                        moved.Add(index);
                    if (bone.Length == 0 || index != playing.Root.Bone || !track.Enabled)
                        continue;
                    moves = track as Position3DTrack ?? moves;
                    turns = track as Rotation3DTrack ?? turns;
                    continue;
            }

            var property = (track as ValueTrack)?.Property ?? (track as BezierTrack)?.Property ?? "";
            if (problem is not null && _reported.Add((playing.Library, StringName.Of($"{name}/{track!.Path}/{property}"))))
                Log.Warning($"[Animator] a {track.GetType().Name} of the clip '{name}' on '{track.Path}:{property}' is skipped: {problem}.");
        }

        if (left > 0 && _reported.Add((playing.Library, name)))
            Log.Warning($"[Animator] {left} track(s) of the clip '{name}' have no bone and no AnimationTarget; they are skipped.");
        clip.Bones = bones.Count > 0 ? [.. bones] : null;
        clip.Targets = targets.Count > 0 ? [.. targets] : null;
        clip.Values = values.Count > 0 ? [.. values] : null;
        clip.Moves = [.. moved];
        clip.Events = [.. events];
        clip.Root = new RootMotionTracks(moves, turns, playing.Root.RestYaw, animation.Length);
        return clip;
    }

    private static Entity TargetAt(Playing playing, NodePath path) => playing.TargetPose.FindBone(path.Path) is var index and >= 0 ? playing.TargetEntities[index] : default;

    private void Report(in Animator animator, string problem)
    {
        if (_reported.Add((animator.Library, animator.Clip)))
            Log.Error($"[Animator] clip '{animator.Clip}': {problem}.");
    }

    // What the step came to: into the component, and to those that read events.
    private void Report(Playing playing)
    {
        ref var animator = ref _world.Get<Animator>(playing.Owner);
        animator.Position = playing.Current.Position;
        (animator.RootPosition, animator.RootYaw) = (playing.RootPosition, playing.RootYaw);
        var clip = animator.Clip;
        foreach (var mark in playing.Events)
        {
            if (!mark.Name.IsEmpty)
                _world.SendEvent(new ClipEvent(playing.Owner, clip, mark.Name) { Target = mark.Target, Arguments = mark.Arguments });
            else if (mark.Sound != default && _world.IsAlive(mark.Target))
                Sound(mark);
        }

        playing.Events.Clear();
        if (!playing.Finishes)
            return;
        _world.SendEvent(new ClipFinished(playing.Owner, animator.Clip));
        animator.Finished = true;
        if (animator.Next.IsEmpty)
            return;
        animator.Restarts |= animator.Next == animator.Clip;
        (animator.Clip, animator.Next) = (animator.Next, default);
    }

    private void Sound(in Mark mark)
    {
        if (_world.Has<AudioEmitter3D>(mark.Target))
        {
            ref var emitter = ref _world.Get<AudioEmitter3D>(mark.Target);
            (emitter.Stream, emitter.From) = (mark.Sound, mark.From);
            emitter.Play();
        }

        if (_world.Has<AudioEmitter2D>(mark.Target))
        {
            ref var emitter = ref _world.Get<AudioEmitter2D>(mark.Target);
            (emitter.Stream, emitter.From) = (mark.Sound, mark.From);
            emitter.Play();
        }

        if (_world.Has<AudioEmitter>(mark.Target))
        {
            ref var emitter = ref _world.Get<AudioEmitter>(mark.Target);
            (emitter.Stream, emitter.From) = (mark.Sound, mark.From);
            emitter.Play();
        }
    }

    // ── On any thread ──────────────────────────────────────────────────────────

    private void Step(Playing playing)
    {
        var current = playing.Current;
        var before = playing.Before;
        var done = false;
        var moves = false;
        if (playing.Blends)
        {
            playing.BlendElapsed += playing.Shows ? 0f : _delta;
            done = playing.BlendElapsed >= playing.BlendTime || before.Clip is null;
            moves = !done && !playing.FromSnapshot;
            if (moves)
                Advance(playing, before, playing.Shows ? 0f : before.Speed, events: false);
        }

        playing.Finishes = Advance(playing, current, playing.Speed, events: true) && !playing.Shows;
        var weight = playing.Blends ? (float)Math.Clamp(playing.BlendElapsed / playing.BlendTime, 0, 1) : 1f;
        playing.RootPosition = moves ? Vector3.Lerp(before.RootPosition, current.RootPosition, weight) : current.RootPosition * weight;
        playing.RootYaw = moves ? float.Lerp(before.RootYaw, current.RootYaw, weight) : current.RootYaw * weight;

        var held = playing.FromSnapshot || !playing.Blends;
        if (playing.Bones is { } bones && (current.Clip!.Bones is not null || playing.Blends))
        {
            var root = playing.Root with { Vertical = playing.RootVertical };
            bones.Set(held ? default : LayerOf(before, before.Clip!.Bones), LayerOf(current, current.Clip.Bones), playing.Blends, playing.FromSnapshot, weight, root);
            bones.Run();
            playing.Pose!.Changed();
            if (!playing.Pose.HasIk)
                playing.Pose.SolveGlobals(); // while the pose is in the cache; what comes next reads it, or changes a few bones
        }

        if (playing.Targets is { } targets && (current.Clip!.Targets is not null || playing.Blends))
        {
            targets.Set(held ? default : LayerOf(before, before.Clip!.Targets), LayerOf(current, current.Clip.Targets), playing.Blends, playing.FromSnapshot, weight, new PoseMixer.RootBone { Bone = -1 });
            targets.Run();
            PlaceTargets(playing);
        }

        if (current.Clip!.Values is not null || playing.Blends)
            playing.Values.Run(held ? default : LayerOf(before, before.Clip!.Values), LayerOf(current, current.Clip.Values), playing.Blends, playing.FromSnapshot, weight);

        if (!done)
            return;
        playing.Blends = playing.FromSnapshot = false; // it was applied once more at full weight
        playing.Moves(more: false);
    }

    private bool Advance(Playing playing, Playback playback, float speed, bool events)
    {
        var clip = playback.Clip!;
        (playback.RootPosition, playback.RootYaw) = (Vector3.Zero, 0f);
        var stretches = new Stretches(playing, playback, events);
        var starts = playback.Starts;
        playback.Starts = false;
        return ClipClock.Advance(ref playback.Position, ref playback.Direction, _delta * (double)speed * playback.Direction, Math.Max((double)clip.Animation.Length, 0), clip.Animation.LoopMode, starts, ref stretches);
    }

    private readonly struct Stretches(Playing playing, Playback playback, bool events) : IClipStretches
    {
        public void Pass(double from, double to, bool includeFrom, bool includeTo)
        {
            var clip = playback.Clip!;
            if (playing.Root.Bone >= 0 && from != to)
                clip.Root.Accumulate(from, to, playing.RootVertical, ref playback.RootPosition, ref playback.RootYaw);
            if (!events || clip.Events.Length == 0 || (from == to && !includeFrom))
                return;
            var forward = to >= from;
            foreach (var (times, marks) in clip.Events)
            {
                var count = Math.Min(times.Length, marks.Length);
                for (var k = 0; k < count; k++)
                {
                    var i = forward ? k : count - 1 - k;
                    if (ClipClock.Crosses(times[i], from, to, forward, includeFrom, includeTo))
                        playing.Events.Add(marks[i]);
                }
            }
        }
    }

    private static PoseMixer.Layer LayerOf(Playback playback, BoundTrack[]? tracks) => new()
    {
        Tracks = tracks,
        Time = playback.Position,
        Length = playback.Clip!.Animation.Length,
        Loops = playback.Clip.Animation.LoopMode != AnimationLoopMode.None,
    };

    private void PlaceTargets(Playing playing)
    {
        var pose = playing.TargetPose;
        for (var i = 0; i < playing.TargetEntities.Length; i++)
        {
            if (!playing.Moved[i] || !_world.TryGet<LocalTransform>(playing.TargetEntities[i], out var place))
                continue;
            var (position, rotation, scale) = (pose.GetPosition(i), pose.GetRotation(i), pose.GetScale(i));
            if (place.Translation != position || place.Rotation != rotation || place.Scale != scale)
                _world.Get<LocalTransform>(playing.TargetEntities[i]) = new LocalTransform(position, rotation, scale);
        }
    }
}
