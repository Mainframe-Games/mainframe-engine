using System.Numerics;

namespace MainframeEngine;

/// <summary>When an <see cref="AnimationPlayer"/> advances (Godot's <c>callback_mode_process</c>).</summary>
public enum AnimationCallbackMode : byte
{
    /// <summary>In <see cref="Node.OnPhysicsProcess"/>, on the fixed step (animated physics bodies).</summary>
    Physics,

    /// <summary>In <see cref="Node.OnProcess"/>, every frame.</summary>
    Idle,

    /// <summary>Only through <see cref="AnimationPlayer.Advance"/>.</summary>
    Manual,
}

/// <summary>When an <see cref="AnimationPlayer"/> calls <see cref="MethodTrack"/> keys (Godot's <c>callback_mode_method</c>).</summary>
public enum AnimationMethodCallMode : byte
{
    /// <summary>After all of the player's tracks are applied this update (in key order).</summary>
    Deferred,

    /// <summary>As playback passes the key, before this update's values are applied.</summary>
    Immediate,
}

/// <summary>A crossfade time for one pair of animations (<see cref="AnimationPlayer.BlendTimes"/>; Godot's blend times).</summary>
public sealed class AnimationBlendTime : Resource
{
    [Export]
    public string From { get; set; } = "";

    [Export]
    public string To { get; set; } = "";

    /// <summary>Seconds.</summary>
    [Export(Range = "0,10,0.01")]
    public float Seconds { get; set; }
}

/// <summary>An <see cref="AnimationPlayer"/>'s playback for a late-joining peer (<see cref="AnimationPlayer.GetSyncState"/>).</summary>
public readonly record struct AnimationSyncState(string Animation, double Position, bool Playing);

/// <summary>
/// Plays <see cref="Animation"/>s from its <see cref="Libraries"/> on the nodes under <see cref="RootNode"/> (Godot's
/// <c>AnimationPlayer</c>, ADR 0207): <see cref="Play"/>, <see cref="Queue"/>, <see cref="Stop"/>, <see cref="Seek"/>,
/// per-clip loop modes, <see cref="SpeedScale"/>, a crossfade when the animation changes, and signals for start, finish,
/// change and named events (<see cref="EventTrack"/>).
/// </summary>
/// <remarks>
/// <para>Tracks bind once per animation (node and bone lookups, by path and name) when it first plays; each frame then finds
/// the key segment from a cursor, interpolates and writes <see cref="Node3D"/> transforms or <see cref="Skeleton3D"/> bone
/// poses through typed calls. Steady playback, crossfades and events allocate nothing.</para>
/// <para>Bones are not written during the update but when their skeleton is next read, at the latest at the end of the frame's
/// process, with those of the tree's other players on all cores (#366). The result is the same.</para>
/// <para>Playback is deterministic: the pose and the events depend only on the clip and the time, so peers that start the
/// same clips from replicated state agree without replicating the player. It runs on dedicated servers too
/// (<see cref="HeadlessHost"/>): nothing here needs a renderer.</para>
/// <para>Crossfades: during a blend both animations play; values both animate mix (vectors lerp, rotations slerp); a channel
/// only the new one animates is set as is; one only the old one animates blends toward the bone's rest (or, for a node,
/// the value it had when the blend started). A <see cref="Play"/> during a crossfade blends from the pose as it is at that
/// moment. Only the incoming animation raises events.</para>
/// <para>Root motion (ADR 0210): with <see cref="RootMotionTrack"/> set, the horizontal movement and the yaw of one bone
/// (<see cref="RootMotionBone"/>) are taken out of the pose and reported per update by <see cref="GetRootMotionPosition"/>
/// and <see cref="GetRootMotionRotation"/>, for <see cref="CharacterBody3D.ApplyRootMotion"/> (or game code) to move the
/// character with.</para>
/// </remarks>
[EditorIcon("player-play")]
public class AnimationPlayer : Node
{
    private const byte HasFrom = SkeletonPoser.HasFrom, HasTo = SkeletonPoser.HasTo;
    private const byte KindPosition = SkeletonPoser.KindPosition, KindRotation = SkeletonPoser.KindRotation, KindScale = SkeletonPoser.KindScale;
    private const byte KindValue = 3, KindBezier = 4;
    private const int MaxValueComponents = 16;

    private AnimationCallbackMode _callbackMode = AnimationCallbackMode.Idle;
    private Dictionary<Animation, BoundAnimation>? _bound;
    private Slot[] _slots = [];
    private int _slotCount;
    private readonly List<SkeletonPoser> _posers = []; // the skeletons its animations move
    private readonly Playback _first = new();
    private readonly Playback _second = new();
    private Playback? _current;
    private Playback? _from;
    private bool _fromSnapshot; // the outgoing pose is a captured mix (a Play during a crossfade), not an animation
    private double _blendTime;
    private double _blendElapsed;
    private bool _playing;
    private string _assigned = "";
    private Queue<string>? _queue;
    private Pending[] _pending = [];
    private int _pendingCount;
    private ValueSlot[] _values = [];
    private int _valueCount;
    private readonly List<Node> _audioStarted = []; // audio players this player started (stopped by Stop)

    // Root motion (ADR 0210): the resolved skeleton and bone, their rest, and the last update's motion.
    private int _rootSettingsVersion = 1; // bumped when a setting changes; the resolution below is redone then
    private int _rootResolvedVersion;
    private int _rootWarnedVersion;
    private int _rootGeneration; // bumped by every resolution: bound animations rescan their root tracks
    private Skeleton3D? _rootSkeleton;
    private int _rootBone = -1;
    private Vector3 _rootRestPosition;
    private float _rootRestYaw;
    private Vector3 _rootMotionPosition;
    private float _rootMotionYaw;

    public AnimationPlayer()
    {
        UpdateProcessing();
    }

    /// <summary>The animations, by library (a library's <see cref="Resource.ResourceName"/> prefixes its animations' names).</summary>
    [Export]
    public List<AnimationLibrary> Libraries { get; set; } = [];

    /// <summary>The node track paths are relative to (Godot's <c>root_node</c>; default the parent).</summary>
    [Export(NodeType = typeof(Node))]
    public NodePath RootNode
    {
        get;
        set
        {
            field = value;
            _rootSettingsVersion++;
            InvalidateBindings();
        }
    } = "..";

    /// <summary>Played when the node is ready (outside the editor).</summary>
    [Export]
    public string Autoplay { get; set; } = "";

    [Export]
    public AnimationCallbackMode CallbackModeProcess
    {
        get => _callbackMode;
        set
        {
            _callbackMode = value;
            UpdateProcessing();
        }
    }

    /// <summary>The crossfade, in seconds, when <see cref="Play"/> switches animation without a custom blend.</summary>
    [Export(Range = "0,10,0.01")]
    public float PlaybackDefaultBlendTime { get; set; }

    /// <summary>Crossfade times for pairs of animations (From → To), before <see cref="PlaybackDefaultBlendTime"/>.</summary>
    [Export]
    public List<AnimationBlendTime> BlendTimes { get; set; } = [];

    /// <summary>When <see cref="MethodTrack"/> keys are called (G1.4).</summary>
    [Export]
    public AnimationMethodCallMode CallbackModeMethod { get; set; }

    /// <summary>Speed multiplier of every animation (negative plays backwards).</summary>
    [Export(Range = "-64,64,0.01")]
    public float SpeedScale { get; set; } = 1f;

    /// <summary>
    /// The <see cref="Skeleton3D"/> whose <see cref="RootMotionBone"/> carries root motion, relative to <see cref="RootNode"/>
    /// (Godot's <c>root_motion_track</c>; empty: no root motion). Its horizontal movement and yaw are then not applied to
    /// the bone but reported by <see cref="GetRootMotionPosition"/> and <see cref="GetRootMotionRotation"/>. Use the
    /// <see cref="AnimationCallbackMode.Physics"/> callback mode, so the motion is per physics step.
    /// </summary>
    [Export(NodeType = typeof(Skeleton3D))]
    public NodePath RootMotionTrack
    {
        get;
        set
        {
            field = value;
            _rootSettingsVersion++;
        }
    }

    /// <summary>
    /// The bone whose motion moves the character (empty: the skeleton's first root bone). A rig with a bone above the hips
    /// (Unreal's <c>root</c>) uses that; one whose hips are the top bone (Mixamo) uses the hips. Its pose is read relative
    /// to its parent, so it should be a root bone or sit under static ones.
    /// </summary>
    [Export]
    public string RootMotionBone
    {
        get;
        set
        {
            field = value ?? "";
            _rootSettingsVersion++;
        }
    } = "";

    /// <summary>
    /// Vertical movement of the root bone is root motion too (a climb, a jump that leaves the ground). Off (the default),
    /// it stays in the pose: a crouch lowers the hips, the character does not move down.
    /// </summary>
    [Export]
    public bool RootMotionVertical { get; set; }

    /// <summary>An inactive player does not advance or apply anything.</summary>
    [Export]
    public bool Active { get; set; } = true;

    /// <summary>The playing animation's name, or <c>""</c> when stopped, paused or finished (Godot's <c>current_animation</c>).</summary>
    public string CurrentAnimation => _playing && _current?.Bound is { } bound ? bound.Name : "";

    /// <summary>The animation last played or seeked, playing or not (Godot's <c>assigned_animation</c>).</summary>
    public string AssignedAnimation => _assigned;

    /// <summary>The playhead of the assigned animation in seconds.</summary>
    public double CurrentAnimationPosition => _current?.Position ?? 0;

    /// <summary>The assigned animation's length in seconds (fit a clip to a duration with <c>customSpeed</c> or <see cref="SpeedScale"/>).</summary>
    public double CurrentAnimationLength => _current?.Bound?.Animation.Length ?? 0;

    /// <summary>True while a crossfade from the previous animation runs.</summary>
    public bool IsBlending => _from is not null;

    /// <summary>The current speed: <see cref="SpeedScale"/> × the custom speed of <see cref="Play"/> (0 when not playing).</summary>
    public float GetPlayingSpeed() => _playing && _current is { } current ? SpeedScale * current.Speed : 0f;

    public bool IsPlaying() => _playing;

    /// <summary>
    /// How far the root motion bone moved in the last update (ADR 0210), in the skeleton's space, relative to the facing
    /// the character had at the start of the update: rotate it by the skeleton's global basis to get the world motion.
    /// Horizontal only unless <see cref="RootMotionVertical"/>. Zero when there is no root motion or nothing played; each
    /// update replaces it (read it once per update, as <see cref="CharacterBody3D.ApplyRootMotion"/> does).
    /// </summary>
    public Vector3 GetRootMotionPosition() => _rootMotionPosition;

    /// <summary>The root motion bone's turn about the skeleton's up axis in the last update (identity without root motion).</summary>
    public Quaternion GetRootMotionRotation() =>
        _rootMotionYaw == 0f ? Quaternion.Identity : Quaternion.CreateFromAxisAngle(Vector3.UnitY, _rootMotionYaw);

    /// <summary>The last update's turn about the skeleton's up axis, in radians (counter-clockwise seen from above).</summary>
    internal float RootMotionYaw => _rootMotionYaw;

    /// <summary>The skeleton root motion is read from (resolved from <see cref="RootMotionTrack"/>), or null.</summary>
    internal Skeleton3D? RootMotionSkeleton => _rootSkeleton is { IsFreed: false } skeleton ? skeleton : null;

    /// <summary>Raised when an animation starts (from <see cref="Play"/> or the queue).</summary>
    [Signal]
    public event Action<string>? AnimationStarted;

    /// <summary>Raised when a non-looping animation reaches its end (Godot's; looping animations never finish).</summary>
    [Signal]
    public event Action<string>? AnimationFinished;

    /// <summary>Raised when a queued animation takes over from the one that finished: (old, new).</summary>
    [Signal]
    public event Action<string, string>? AnimationChanged;

    /// <summary>
    /// Raised when playback passes an <see cref="EventTrack"/> key: (animation, event name), at the key's time, in play
    /// direction, across loops. <see cref="Seek"/> does not raise them.
    /// </summary>
    [Signal]
    public event Action<string, string>? AnimationEvent;

    /// <summary>
    /// Plays <paramref name="name"/> (empty: the assigned animation, else <see cref="Autoplay"/>) at
    /// <paramref name="customSpeed"/>, crossfading from the current one over <paramref name="customBlend"/> seconds (negative:
    /// <see cref="PlaybackDefaultBlendTime"/>). Playing the animation that is already playing (or paused) continues it.
    /// </summary>
    public void Play(string name = "", double customBlend = -1, float customSpeed = 1f, bool fromEnd = false)
    {
        if (string.IsNullOrEmpty(name))
            name = _assigned.Length > 0 ? _assigned : Autoplay;
        if (string.IsNullOrEmpty(name))
        {
            Log.Warning($"[AnimationPlayer] '{Name}': Play() without a name, an assigned animation or an autoplay.");
            return;
        }

        if (FindAnimation(name) is not { } animation)
        {
            Log.Error($"[AnimationPlayer] '{Name}': no animation '{name}'.");
            return;
        }

        if (_rootSkeleton is null)
            _rootResolvedVersion = 0; // retry: the skeleton may have been added since
        ResolveRootMotion();
        var bound = Bind(animation, name);
        if (_current is { } current && ReferenceEquals(current.Bound, bound) && !current.Finished)
        {
            // Godot: the same animation continues (resumes when paused).
            current.Speed = fromEnd ? -MathF.Abs(customSpeed) : customSpeed;
            _playing = true;
            return;
        }

        var blend = customBlend >= 0 ? customBlend : BlendTimeFor(_current?.Bound?.Name, name);
        if (blend > 0 && _current?.Bound is not null)
        {
            // A Play during a crossfade blends from the current mix: the pose as it is now, held still.
            _fromSnapshot = _from is not null;
            if (_fromSnapshot)
                CaptureSnapshot();
            _from = _current;
            _current = ReferenceEquals(_current, _first) ? _second : _first;
            _blendTime = blend;
            _blendElapsed = 0;
            CaptureBases();
            CaptureValueBases();
        }
        else
        {
            _from = null;
            _fromSnapshot = false;
            _current ??= _first;
        }

        Start(_current, bound, customSpeed, fromEnd);
        if (_from is null)
            Evaluate(); // the first frame already shows the pose (a crossfade starts from the old one)
        AnimationStarted?.Invoke(name);
    }

    // BlendTimes' entry for the pair, else the default.
    private double BlendTimeFor(string? from, string to)
    {
        if (from is not null)
            foreach (var entry in BlendTimes)
                if (entry is not null && entry.From == from && entry.To == to)
                    return entry.Seconds;
        return PlaybackDefaultBlendTime;
    }

    /// <summary>
    /// The assigned animation, its position and whether it plays: what a game sends a late-joining peer in its own spawn
    /// data (the player itself is not replicated; peers start the same clips from replicated state).
    /// </summary>
    public AnimationSyncState GetSyncState() => new(_assigned, CurrentAnimationPosition, _playing);

    /// <summary>Applies a <see cref="GetSyncState"/> from another peer: plays the animation at its position (no crossfade).</summary>
    public void ApplySyncState(AnimationSyncState state)
    {
        if (string.IsNullOrEmpty(state.Animation) || FindAnimation(state.Animation) is null)
            return;
        Play(state.Animation, customBlend: 0);
        Seek(state.Position, update: true);
        if (!state.Playing)
            Pause();
    }

    /// <summary>Plays <paramref name="name"/> backwards from its end.</summary>
    public void PlayBackwards(string name = "", double customBlend = -1) => Play(name, customBlend, -1f, fromEnd: true);

    /// <summary>Stops advancing; <see cref="Play"/> without a name resumes.</summary>
    public void Pause() => _playing = false;

    /// <summary>
    /// Stops: the queue is cleared and the playhead goes back to the start; unless <paramref name="keepState"/>, the pose at
    /// the start is applied.
    /// </summary>
    public void Stop(bool keepState = false)
    {
        _playing = false;
        _from = null;
        _fromSnapshot = false;
        _queue?.Clear();
        foreach (var audio in _audioStarted)
            StopAudio(audio);
        _audioStarted.Clear();
        if (_current is not { Bound: not null } current)
            return;
        current.Position = 0;
        current.Finished = false;
        current.FireStart = true;
        if (!keepState)
            Evaluate();
    }

    /// <summary>
    /// Moves the playhead of the assigned animation to <paramref name="seconds"/> (clamped to its length); with
    /// <paramref name="update"/> the pose is applied now. Events between are not raised.
    /// </summary>
    public void Seek(double seconds, bool update = false)
    {
        if (_current?.Bound is null)
        {
            if (_assigned.Length == 0 || FindAnimation(_assigned) is not { } animation)
                return;
            _current ??= _first;
            Start(_current, Bind(animation, _assigned), 1f, fromEnd: false);
        }

        var playback = _current!;
        var length = (double)playback.Bound!.Animation.Length;
        playback.Position = Math.Clamp(seconds, 0, Math.Max(length, 0));
        playback.FireStart = false;
        playback.Finished = false;
        if (update)
            Evaluate();
    }

    /// <summary>Plays <paramref name="name"/> after the current (non-looping) animation finishes.</summary>
    public void Queue(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        (_queue ??= new Queue<string>()).Enqueue(name);
    }

    public void ClearQueue() => _queue?.Clear();

    /// <summary>The queued animation names.</summary>
    public IReadOnlyCollection<string> GetQueue() => _queue is null ? [] : _queue.ToArray();

    /// <summary>Advances by <paramref name="delta"/> seconds now (<see cref="AnimationCallbackMode.Manual"/>, tools, tests).</summary>
    public void Advance(double delta) => Process(delta);

    /// <summary>The animation named <paramref name="name"/> (<c>"library/animation"</c> outside the default library), or null.</summary>
    public Animation? GetAnimation(string name) => FindAnimation(name);

    public bool HasAnimation(string name) => FindAnimation(name) is not null;

    /// <summary>Appends every animation's name (library-prefixed) to <paramref name="into"/>.</summary>
    public void GetAnimationNames(List<string> into)
    {
        foreach (var library in Libraries)
        {
            if (library is null)
                continue;
            foreach (var animation in library.Animations)
                if (animation is not null)
                    into.Add(library.ResourceName.Length == 0 ? animation.ResourceName : $"{library.ResourceName}/{animation.ResourceName}");
        }
    }

    /// <summary>Adds (or replaces) a library under <paramref name="name"/> (<c>""</c>: the default library).</summary>
    public void AddAnimationLibrary(string name, AnimationLibrary library)
    {
        ArgumentNullException.ThrowIfNull(library);
        library.ResourceName = name ?? "";
        var index = Libraries.FindIndex(l => l?.ResourceName == library.ResourceName);
        if (index >= 0)
            Libraries[index] = library;
        else
            Libraries.Add(library);
    }

    /// <summary>The library named <paramref name="name"/> (<c>""</c>: the default), or null.</summary>
    public AnimationLibrary? GetAnimationLibrary(string name) => Libraries.Find(l => l?.ResourceName == (name ?? ""));

    protected override void OnReady()
    {
        base.OnReady();
        if (Autoplay.Length > 0 && Tree is { EditMode: false })
            Play(Autoplay);
    }

    protected override void OnProcess(in GameTime gameTime)
    {
        if (_callbackMode == AnimationCallbackMode.Idle)
            Process(gameTime.DeltaTime);
    }

    protected override void OnPhysicsProcess(float delta)
    {
        if (_callbackMode == AnimationCallbackMode.Physics)
            Process(delta);
    }

    private void UpdateProcessing()
    {
        SetProcess(_callbackMode == AnimationCallbackMode.Idle);
        SetPhysicsProcess(_callbackMode == AnimationCallbackMode.Physics);
    }

    // ── Playback ───────────────────────────────────────────────────────────────

    private void Start(Playback playback, BoundAnimation bound, float speed, bool fromEnd)
    {
        playback.Bound = bound;
        playback.Speed = fromEnd ? -MathF.Abs(speed) : speed;
        playback.Position = fromEnd ? bound.Animation.Length : 0;
        playback.FireStart = true;
        playback.Finished = false;
        _assigned = bound.Name;
        _playing = true;
    }

    private void Process(double delta)
    {
        _rootMotionPosition = Vector3.Zero; // consumed per update
        _rootMotionYaw = 0f;
        if (!_playing || !Active || _current?.Bound is null)
            return;
        ResolveRootMotion();

        var blendDone = false;
        if (_from is { } from)
        {
            _blendElapsed += Math.Abs(delta * SpeedScale);
            blendDone = _blendElapsed >= _blendTime || from.Bound is null;
            if (!blendDone && !_fromSnapshot)
                AdvancePlayback(from, delta, events: false);
        }

        var current = _current;
        var finished = AdvancePlayback(current, delta, events: true);
        if (_rootSkeleton is not null)
        {
            // Crossfades mix the two clips' motion by the blend weight (a held snapshot does not move).
            var fromMoves = _from is not null && !_fromSnapshot && !blendDone;
            var weight = _from is null ? 1f : (float)Math.Clamp(_blendElapsed / _blendTime, 0, 1);
            _rootMotionPosition = fromMoves ? Vector3.Lerp(_from!.RootPosition, current.RootPosition, weight) : current.RootPosition * weight;
            _rootMotionYaw = fromMoves ? float.Lerp(_from!.RootYaw, current.RootYaw, weight) : current.RootYaw * weight;
        }

        Evaluate(); // a finished blend applies once more at full weight, then the old animation is dropped
        if (blendDone)
        {
            _from = null;
            _fromSnapshot = false;
        }

        string? finishedName = null, nextName = null;
        if (finished)
        {
            current.Finished = true;
            _playing = false;
            finishedName = current.Bound!.Name;
            if (_queue is { Count: > 0 } queue)
            {
                nextName = queue.Dequeue();
                Play(nextName);
            }
        }

        RaisePendingEvents();
        if (finishedName is not null)
        {
            AnimationFinished?.Invoke(finishedName);
            if (nextName is not null && _playing)
                AnimationChanged?.Invoke(finishedName, nextName);
        }
    }

    // Moves the playhead; collects the events it passes. True when a non-looping animation reached its end.
    private bool AdvancePlayback(Playback playback, double delta, bool events)
    {
        var animation = playback.Bound!.Animation;
        var length = Math.Max((double)animation.Length, 0);
        var step = delta * SpeedScale * playback.Speed;
        var previous = playback.Position;
        var next = previous + step;
        var inclusive = playback.FireStart;
        playback.FireStart = false;
        playback.RootPosition = Vector3.Zero;
        playback.RootYaw = 0f;
        var bound = events ? playback.Bound : null;
        var finished = false;
        switch (animation.LoopMode)
        {
            case AnimationLoopMode.None:
                if (step > 0 && next >= length)
                {
                    next = length;
                    finished = true;
                }
                else if (step < 0 && next <= 0)
                {
                    next = 0;
                    finished = true;
                }

                Pass(playback, bound, previous, next, inclusive, true);
                break;
            case AnimationLoopMode.Linear when length > 0:
                if (step >= 0)
                {
                    while (next >= length)
                    {
                        Pass(playback, bound, previous, length, inclusive, false);
                        previous = 0;
                        inclusive = true;
                        next -= length;
                    }
                }
                else
                {
                    while (next < 0)
                    {
                        Pass(playback, bound, previous, 0, inclusive, true);
                        previous = length;
                        inclusive = false;
                        next += length;
                    }
                }

                Pass(playback, bound, previous, next, inclusive, true);
                break;
            case AnimationLoopMode.PingPong when length > 0:
                for (var bounces = 0; (next > length || next < 0) && bounces < 64; bounces++)
                {
                    var edge = next > length ? length : 0;
                    Pass(playback, bound, previous, edge, inclusive, true);
                    next = 2 * edge - next;
                    previous = edge;
                    inclusive = false;
                    playback.Speed = -playback.Speed;
                }

                Pass(playback, bound, previous, next, inclusive, true);
                break;
            default:
                next = 0;
                break;
        }

        playback.Position = next;
        return finished;
    }

    // One stretch of clip time without a wrap: its events and its root motion.
    private void Pass(Playback playback, BoundAnimation? events, double from, double to, bool includeFrom, bool includeTo)
    {
        Collect(events, from, to, includeFrom, includeTo);
        if (_rootSkeleton is not null && from != to)
            AccumulateRootMotion(playback, from, to);
    }

    // Queues the event, method and audio keys between from and to (in play direction): raised after the pose is applied
    // (Immediate method keys are called now).
    private void Collect(BoundAnimation? bound, double from, double to, bool includeFrom, bool includeTo)
    {
        if (bound is null || (bound.Events.Length == 0 && bound.Methods.Length == 0 && bound.Audio.Length == 0) || (from == to && !includeFrom))
            return;
        var forward = to >= from;
        foreach (var track in bound.Events)
        {
            var times = track.Times;
            var count = Math.Min(times.Length, track.Names.Length);
            for (var k = 0; k < count; k++)
            {
                var i = forward ? k : count - 1 - k;
                if (Crosses(times[i], from, to, forward, includeFrom, includeTo))
                    AddPending(new Pending { Animation = bound.Name, Event = track.Names[i] });
            }
        }

        for (var m = 0; m < bound.Methods.Length; m++)
        {
            var track = bound.Methods[m];
            var times = track.Track.Times;
            var count = Math.Min(times.Length, track.Infos.Length);
            for (var k = 0; k < count; k++)
            {
                var i = forward ? k : count - 1 - k;
                if (track.Infos[i] is not { } info || !Crosses(times[i], from, to, forward, includeFrom, includeTo))
                    continue;
                if (CallbackModeMethod == AnimationMethodCallMode.Immediate)
                    Call(track.Target, info, track.Arguments[i]);
                else
                    AddPending(new Pending { Target = track.Target, Method = info, Arguments = track.Arguments[i] });
            }
        }

        for (var a = 0; a < bound.Audio.Length; a++)
        {
            var track = bound.Audio[a];
            var times = track.Track.Times;
            var count = times.Length;
            for (var k = 0; k < count; k++)
            {
                var i = forward ? k : count - 1 - k;
                if (Crosses(times[i], from, to, forward, includeFrom, includeTo))
                    AddPending(new Pending { Target = track.Target, AudioTrack = track.Track, AudioKey = i });
            }
        }
    }

    private static bool Crosses(double t, double from, double to, bool forward, bool includeFrom, bool includeTo) => forward
        ? (includeFrom ? t >= from : t > from) && (includeTo ? t <= to : t < to)
        : (includeFrom ? t <= from : t < from) && (includeTo ? t >= to : t > to);

    private void AddPending(in Pending pending)
    {
        if (_pendingCount == _pending.Length)
            Array.Resize(ref _pending, Math.Max(8, _pending.Length * 2));
        _pending[_pendingCount++] = pending;
    }

    private void RaisePendingEvents()
    {
        var count = _pendingCount;
        _pendingCount = 0;
        for (var i = 0; i < count; i++)
        {
            var pending = _pending[i];
            _pending[i] = default;
            if (pending.Method is { } method)
                Call(pending.Target, method, pending.Arguments);
            else if (pending.AudioTrack is { } audio)
                PlayAudio(pending.Target, audio, pending.AudioKey);
            else if (pending.Event is { } name)
                AnimationEvent?.Invoke(pending.Animation!, name);
        }
    }

    private static void Call(Node? target, Serialization.AnimationMethodInfo method, object?[]? arguments)
    {
        if (target is { IsFreed: false })
            method.Invoke(target, arguments ?? []);
    }

    // An audio key: the target player takes the key's stream and plays from its start offset.
    private void PlayAudio(Node? target, AudioTrack track, int key)
    {
        if (target is not { IsFreed: false } || key >= track.Streams.Length || track.Streams[key] is not { } stream)
            return;
        var offset = key < track.StartOffsets.Length ? track.StartOffsets[key] : 0f;
        switch (target)
        {
            case AudioPlayer player:
                player.Stream = stream;
                player.Play(offset);
                break;
            case AudioPlayer2D player2D:
                player2D.Stream = stream;
                player2D.Play(offset);
                break;
            case AudioPlayer3D player3D:
                player3D.Stream = stream;
                player3D.Play(offset);
                break;
            default:
                return;
        }

        if (!_audioStarted.Contains(target))
            _audioStarted.Add(target);
    }

    private static void StopAudio(Node target)
    {
        if (target.IsFreed)
            return;
        switch (target)
        {
            case AudioPlayer player:
                player.Stop();
                break;
            case AudioPlayer2D player2D:
                player2D.Stop();
                break;
            case AudioPlayer3D player3D:
                player3D.Stop();
                break;
        }
    }

    // ── Evaluation ─────────────────────────────────────────────────────────────

    // Samples the playing animation(s) into the slots and writes the mixed values to the targets.
    private void Evaluate()
    {
        if (_current?.Bound is not { } current)
            return;
        var slots = _slots.AsSpan(0, _slotCount);
        for (var i = 0; i < slots.Length; i++)
            slots[i].Flags = 0;
        var values = _values.AsSpan(0, _valueCount);
        for (var i = 0; i < values.Length; i++)
            values[i].Flags = 0;

        if (_fromSnapshot && _from is not null)
        {
            for (var i = 0; i < slots.Length; i++)
            {
                ref var slot = ref slots[i];
                if (!slot.HasSnapshot)
                    continue;
                slot.FromV = slot.SnapshotV;
                slot.FromQ = slot.SnapshotQ;
                slot.Flags |= HasFrom;
            }

            for (var i = 0; i < values.Length; i++)
            {
                ref var value = ref values[i];
                if (!value.HasSnapshot)
                    continue;
                value.Snapshot.AsSpan(0, value.Components).CopyTo(value.From);
                value.Flags |= HasFrom;
            }
        }
        else if (_from is { Bound: { } fromBound } from)
        {
            Sample(fromBound, from.Position, to: false);
        }
        Sample(current, _current.Position, to: true);

        var weight = _from is null ? 1f : (float)Math.Clamp(_blendElapsed / _blendTime, 0, 1);
        var stale = false;
        for (var i = 0; i < slots.Length; i++)
        {
            ref var slot = ref slots[i];
            if (slot.Flags == 0)
                continue;
            if (_from is null && (slot.Flags & HasTo) == 0)
                continue;
            if (slot.Target is not { } target || target.IsFreed)
            {
                stale = true;
                continue;
            }

            var hasTo = (slot.Flags & HasTo) != 0;
            var hasFrom = (slot.Flags & HasFrom) != 0;
            if (slot.Kind == KindRotation)
            {
                target.Rotation = hasTo ? hasFrom ? Quaternion.Slerp(slot.FromQ, slot.ToQ, weight) : slot.ToQ : Quaternion.Slerp(slot.FromQ, slot.BaseQ, weight);
            }
            else
            {
                var v = hasTo ? hasFrom ? Vector3.Lerp(slot.FromV, slot.ToV, weight) : slot.ToV : Vector3.Lerp(slot.FromV, slot.BaseV, weight);
                if (slot.Kind == KindPosition)
                    target.Position = v;
                else
                    target.Scale = v;
            }
        }

        foreach (var poser in _posers)
        {
            if (poser.Skeleton.IsFreed)
            {
                stale = true;
                continue;
            }

            var from = _fromSnapshot || _from is null ? default : LayerOf(_from, poser);
            var to = LayerOf(_current, poser);
            poser.Request(from, to, _from is not null, _from is not null && _fromSnapshot, weight, RootOf(poser.Skeleton));
        }

        stale |= ApplyValues(values, weight);
        if (stale)
            InvalidateBindings(); // a target was freed: bind again on the next Play
    }

    // What an animation does to one skeleton at its playhead; without tracks when it does not move it.
    private static SkeletonPoser.Layer LayerOf(Playback playback, SkeletonPoser poser)
    {
        if (playback.Bound is not { } bound)
            return default;
        foreach (var bones in bound.Bones)
            if (ReferenceEquals(bones.Poser, poser))
                return new SkeletonPoser.Layer
                {
                    Tracks = bones.Tracks,
                    Time = playback.Position,
                    Length = bound.Animation.Length,
                    Loops = bound.Animation.LoopMode != AnimationLoopMode.None,
                };
        return default;
    }

    private SkeletonPoser.RootBone RootOf(Skeleton3D skeleton) => ReferenceEquals(skeleton, _rootSkeleton)
        ? new SkeletonPoser.RootBone { Bone = _rootBone, RestPosition = _rootRestPosition, RestYaw = _rootRestYaw, Vertical = RootMotionVertical }
        : new SkeletonPoser.RootBone { Bone = -1 };

    // Mixes and writes the value slots (G1.2): floats lerp, discrete values switch at half the blend.
    private bool ApplyValues(Span<ValueSlot> values, float weight)
    {
        var stale = false;
        Span<float> mixed = stackalloc float[MaxValueComponents];
        for (var i = 0; i < values.Length; i++)
        {
            ref var value = ref values[i];
            if (value.Flags == 0 || (_from is null && (value.Flags & HasTo) == 0))
                continue;
            if (value.Binding.Owner is Node { IsFreed: true })
            {
                stale = true;
                continue;
            }

            var n = value.Components;
            var hasTo = (value.Flags & HasTo) != 0;
            var hasFrom = (value.Flags & HasFrom) != 0;
            var from = value.From;
            var target = hasTo ? value.To : value.Base; // only the outgoing animation animates it: blend toward its base
            if (hasTo && !hasFrom)
            {
                value.To.AsSpan(0, n).CopyTo(mixed);
            }
            else if (value.Binding.Discrete)
            {
                (weight < 0.5f ? from : target).AsSpan(0, n).CopyTo(mixed);
            }
            else
            {
                for (var c = 0; c < n; c++)
                    mixed[c] = from[c] + (target[c] - from[c]) * weight;
            }

            value.Binding.Write(mixed[..n]);
        }

        return stale;
    }

    private void Sample(BoundAnimation bound, double time, bool to)
    {
        var tracks = bound.Tracks;
        var flag = to ? HasTo : HasFrom;
        var length = bound.Animation.Length;
        var loop = bound.Animation.LoopMode != AnimationLoopMode.None;
        for (var i = 0; i < tracks.Length; i++)
        {
            ref var track = ref tracks[i];
            if (!track.Track.Enabled)
                continue;
            if (track.Kind >= KindValue)
            {
                ref var value = ref _values[track.Slot];
                var into = (to ? value.To : value.From).AsSpan(0, value.Components);
                var written = track.Track switch
                {
                    ValueTrack v => v.Sample(time, ref track.Cursor, length, loop, value.Binding.Discrete, into),
                    BezierTrack b => WriteOne(into, b.Sample(time, ref track.Cursor)),
                    _ => false,
                };
                if (written)
                    value.Flags |= flag;
                continue;
            }

            ref var slot = ref _slots[track.Slot];
            switch (track.Track)
            {
                case Position3DTrack position:
                    if (to)
                        slot.ToV = position.Sample(time, ref track.Cursor, length, loop);
                    else
                        slot.FromV = position.Sample(time, ref track.Cursor, length, loop);
                    break;
                case Rotation3DTrack rotation:
                    if (to)
                        slot.ToQ = rotation.Sample(time, ref track.Cursor, length, loop);
                    else
                        slot.FromQ = rotation.Sample(time, ref track.Cursor, length, loop);
                    break;
                case Scale3DTrack scale:
                    if (to)
                        slot.ToV = scale.Sample(time, ref track.Cursor, length, loop);
                    else
                        slot.FromV = scale.Sample(time, ref track.Cursor, length, loop);
                    break;
            }

            slot.Flags |= flag;
        }
    }

    private static bool WriteOne(Span<float> into, float value)
    {
        into[0] = value;
        return true;
    }

    // The values channels blend toward when only the outgoing animation animates them: a bone's rest, a node's current value.
    private void CaptureBases()
    {
        for (var i = 0; i < _slotCount; i++)
        {
            ref var slot = ref _slots[i];
            if (slot.Target is not { IsFreed: false } target)
                continue;
            slot.BaseV = slot.Kind == KindScale ? target.Scale : target.Position;
            slot.BaseQ = target.Rotation;
        }

        foreach (var poser in _posers)
            if (!poser.Skeleton.IsFreed)
                poser.CaptureBases();
    }

    // The value slots' bases: what each property holds when a crossfade starts.
    private void CaptureValueBases()
    {
        for (var i = 0; i < _valueCount; i++)
        {
            ref var value = ref _values[i];
            if (value.Binding.Owner is not Node { IsFreed: true })
                value.Binding.Read(value.Base);
        }
    }

    // The pose every channel shows now (read back from the targets), the outgoing side of a crossfade started during one.
    private void CaptureSnapshot()
    {
        for (var i = 0; i < _valueCount; i++)
        {
            ref var value = ref _values[i];
            value.HasSnapshot = value.Binding.Owner is not Node { IsFreed: true };
            if (value.HasSnapshot)
                value.Binding.Read(value.Snapshot);
        }

        for (var i = 0; i < _slotCount; i++)
        {
            ref var slot = ref _slots[i];
            slot.HasSnapshot = false;
            if (slot.Target is not { IsFreed: false } target)
                continue;
            slot.SnapshotV = slot.Kind == KindScale ? target.Scale : target.Position;
            slot.SnapshotQ = target.Rotation;
            slot.HasSnapshot = true;
        }

        foreach (var poser in _posers)
            if (!poser.Skeleton.IsFreed)
                poser.CaptureSnapshot();
    }

    // ── Root motion (ADR 0210) ─────────────────────────────────────────────────

    // Finds the skeleton and bone of RootMotionTrack/RootMotionBone when a setting changed (or Play retries a failed lookup).
    private void ResolveRootMotion()
    {
        if (_rootResolvedVersion == _rootSettingsVersion && _rootSkeleton is not { IsFreed: true })
            return;
        var warn = _rootWarnedVersion != _rootSettingsVersion; // once per setting change, not on every retry
        _rootResolvedVersion = _rootSettingsVersion;
        _rootGeneration++;
        _rootSkeleton = null;
        _rootBone = -1;
        if (RootMotionTrack.IsEmpty)
            return;

        var root = RootNode.IsEmpty ? this : GetNodeOrNull(RootNode);
        if (root?.GetNodeOrNull(RootMotionTrack) is not Skeleton3D skeleton)
        {
            if (warn)
                Log.Warning($"[AnimationPlayer] '{Name}': RootMotionTrack '{RootMotionTrack}' is not a Skeleton3D under '{RootNode}'; no root motion.");
            _rootWarnedVersion = _rootSettingsVersion;
            return;
        }

        var bone = RootMotionBone.Length > 0 ? skeleton.FindBone(RootMotionBone) : FirstRootBone(skeleton);
        if (bone < 0)
        {
            if (warn)
                Log.Warning($"[AnimationPlayer] '{Name}': the skeleton has no bone '{RootMotionBone}'; no root motion.");
            _rootWarnedVersion = _rootSettingsVersion;
            return;
        }

        _rootSkeleton = skeleton;
        _rootBone = bone;
        skeleton.GetBoneRest(bone).Decompose(out _rootRestPosition, out var restRotation, out _);
        _rootRestYaw = Yaw(restRotation);
    }

    private static int FirstRootBone(Skeleton3D skeleton)
    {
        for (var i = 0; i < skeleton.GetBoneCount(); i++)
            if (skeleton.GetBoneParent(i) < 0)
                return i;
        return -1;
    }

    // The root bone's position and rotation tracks of an animation (rescanned after a binding or resolution change), and
    // the clip's whole turn: the sum of its key-to-key turns, so a clip that turns more than half a circle loops right.
    private void ResolveRootTracks(BoundAnimation bound)
    {
        if (bound.RootGeneration == _rootGeneration)
            return;
        bound.RootGeneration = _rootGeneration;
        bound.RootPosition = null;
        bound.RootRotation = null;
        bound.FullYaw = 0f;
        if (_rootSkeleton is not { } skeleton)
            return;

        var root = RootNode.IsEmpty ? this : GetNodeOrNull(RootNode);
        var boneName = skeleton.GetBoneName(_rootBone);
        foreach (var track in bound.Animation.Tracks)
        {
            if (track is not (Position3DTrack or Rotation3DTrack) || !track.Enabled || root?.GetNodeOrNull(track.Path) != skeleton)
                continue;
            if (track is Position3DTrack position && position.Bone == boneName)
                bound.RootPosition = position;
            else if (track is Rotation3DTrack rotation && rotation.Bone == boneName)
                bound.RootRotation = rotation;
        }

        if (bound.RootRotation is { } turns)
        {
            var length = (double)bound.Animation.Length;
            var cursor = -1;
            var previous = RootYawAt(turns, 0, ref cursor);
            var times = turns.Times;
            for (var k = 0; k < times.Length; k++)
            {
                if (times[k] <= 0 || times[k] >= length)
                    continue;
                var yaw = RootYawAt(turns, times[k], ref cursor);
                bound.FullYaw += WrapAngle(yaw - previous);
                previous = yaw;
            }

            bound.FullYaw += WrapAngle(RootYawAt(turns, length, ref cursor) - previous);
        }
    }

    // The root motion of one stretch of clip time without a wrap, added to the playback's motion of this update: the turn,
    // and the movement turned from the clip's facing at `from` into the character's facing (its turn so far this update).
    private void AccumulateRootMotion(Playback playback, double from, double to)
    {
        var bound = playback.Bound!;
        ResolveRootTracks(bound);
        if (bound.RootPosition is null && bound.RootRotation is null)
            return;

        var yawFrom = 0f;
        var turn = 0f;
        if (bound.RootRotation is { } rotation)
        {
            yawFrom = RootYawAt(rotation, from, ref bound.RootRotationCursor);
            var length = (double)bound.Animation.Length;
            if (from == 0 && to == length)
                turn = bound.FullYaw;
            else if (from == length && to == 0)
                turn = -bound.FullYaw;
            else
                turn = WrapAngle(RootYawAt(rotation, to, ref bound.RootRotationCursor) - yawFrom);
        }

        if (bound.RootPosition is { } position)
        {
            var moved = position.Sample(to, ref bound.RootPositionCursor) - position.Sample(from, ref bound.RootPositionCursor);
            if (!RootMotionVertical)
                moved.Y = 0f;
            playback.RootPosition += RotateY(moved, playback.RootYaw - yawFrom);
        }

        playback.RootYaw += turn;
    }

    // The clip's facing at `time`: the bone's yaw relative to its rest.
    private float RootYawAt(Rotation3DTrack track, double time, ref int cursor) =>
        WrapAngle(Yaw(track.Sample(time, ref cursor)) - _rootRestYaw);

    /// <summary>The root bone's pose rotation without its turn: the yaw (twist about the parent's up axis) back at the rest's.</summary>
    internal static Quaternion WithoutRootYaw(Quaternion rotation, float restYaw)
    {
        var turn = WrapAngle(Yaw(rotation) - restYaw);
        return turn == 0f ? rotation : Quaternion.Normalize(Quaternion.CreateFromAxisAngle(Vector3.UnitY, -turn) * rotation);
    }

    /// <summary>The twist of <paramref name="rotation"/> about +Y, in radians (−π, π]; the same whichever side the swing is on.</summary>
    internal static float Yaw(Quaternion rotation)
    {
        if (rotation.W < 0)
            rotation = -rotation;
        return rotation.Y == 0f && rotation.W == 0f ? 0f : WrapAngle(2f * MathF.Atan2(rotation.Y, rotation.W));
    }

    private static float WrapAngle(float radians)
    {
        if (radians > MathF.PI)
            radians -= MathF.Tau;
        else if (radians <= -MathF.PI)
            radians += MathF.Tau;
        return radians;
    }

    // Turns `v` by `radians` about +Y (counter-clockwise seen from above: +Z towards +X).
    private static Vector3 RotateY(Vector3 v, float radians)
    {
        if (radians == 0f)
            return v;
        var (sin, cos) = MathF.SinCos(radians);
        return new Vector3(cos * v.X + sin * v.Z, v.Y, cos * v.Z - sin * v.X);
    }

    // ── Binding ────────────────────────────────────────────────────────────────

    private Animation? FindAnimation(ReadOnlySpan<char> name)
    {
        var libraries = Libraries;
        for (var i = 0; i < libraries.Count; i++)
        {
            if (libraries[i] is not { } library)
                continue;
            var prefix = library.ResourceName;
            if (prefix.Length == 0)
            {
                if (library.Get(name) is { } animation)
                    return animation;
            }
            else if (name.Length > prefix.Length + 1 && name.StartsWith(prefix) && name[prefix.Length] == '/' &&
                     library.Get(name[(prefix.Length + 1)..]) is { } prefixed)
            {
                return prefixed;
            }
        }

        return null;
    }

    private void InvalidateBindings()
    {
        if (_bound is null)
            return;
        foreach (var bound in _bound.Values)
            bound.Version = -1;
    }

    // The animation's tracks resolved against the nodes under RootNode (cached; rebuilt when the animation changed or a
    // target was freed).
    private BoundAnimation Bind(Animation animation, string name)
    {
        _bound ??= new Dictionary<Animation, BoundAnimation>(ReferenceEqualityComparer.Instance);
        if (!_bound.TryGetValue(animation, out var bound))
            _bound[animation] = bound = new BoundAnimation(animation);
        if (bound.Version == animation.Version)
            return bound;

        bound.Version = animation.Version;
        bound.Name = name;
        bound.RootGeneration = -1;
        var root = RootNode.IsEmpty ? this : GetNodeOrNull(RootNode);
        var tracks = new List<BoundTrack>(animation.Tracks.Count);
        var bones = new List<(SkeletonPoser Poser, List<BoundTrack> Tracks)>();
        var events = new List<EventTrack>();
        var methods = new List<BoundMethodTrack>();
        var audio = new List<BoundAudioTrack>();
        var missing = 0;
        foreach (var track in animation.Tracks)
        {
            if (track is null)
                continue;
            if (track is EventTrack eventTrack)
            {
                events.Add(eventTrack);
                continue;
            }

            if (track is ValueTrack or BezierTrack)
            {
                if (BindValue(root, track, name) is { } valueSlot)
                    tracks.Add(new BoundTrack { Track = track, Slot = valueSlot, Cursor = -1, Kind = track is ValueTrack ? KindValue : KindBezier });
                else
                    missing++;
                continue;
            }

            if (track is MethodTrack methodTrack)
            {
                if (BindMethods(root, methodTrack, name) is { } bound2)
                    methods.Add(bound2);
                else
                    missing++;
                continue;
            }

            if (track is AudioTrack audioTrack)
            {
                if (root?.GetNodeOrNull(track.Path) is AudioPlayer or AudioPlayer2D or AudioPlayer3D)
                    audio.Add(new BoundAudioTrack { Track = audioTrack, Target = root.GetNodeOrNull(track.Path) });
                else
                    missing++;
                continue;
            }

            var (kind, bone) = track switch
            {
                Position3DTrack p => (KindPosition, p.Bone),
                Rotation3DTrack r => (KindRotation, r.Bone),
                Scale3DTrack s => (KindScale, s.Bone),
                _ => ((byte)255, ""),
            };
            if (kind == 255)
                continue;
            var target = root?.GetNodeOrNull(track.Path) as Node3D;
            var boneIndex = -1;
            if (target is not null && bone.Length > 0)
                boneIndex = target is Skeleton3D skeleton ? skeleton.FindBone(bone) : -1;
            if (target is null || (bone.Length > 0 && boneIndex < 0))
            {
                missing++;
                continue;
            }

            if (boneIndex < 0)
            {
                tracks.Add(new BoundTrack { Track = track, Slot = SlotFor(target, kind), Cursor = -1, Kind = kind });
                continue;
            }

            var poser = PoserFor((Skeleton3D)target);
            var index = bones.FindIndex(b => ReferenceEquals(b.Poser, poser));
            if (index < 0)
            {
                index = bones.Count;
                bones.Add((poser, []));
            }

            bones[index].Tracks.Add(new BoundTrack { Track = track, Slot = poser.SlotFor(boneIndex, kind), Cursor = -1, Kind = kind });
        }

        if (missing > 0)
            Log.Warning($"[AnimationPlayer] '{Name}': {missing} track(s) of '{name}' have no target under '{RootNode}'; they are skipped.");
        bound.Tracks = [.. tracks];
        bound.Bones = [.. bones.Select(b => new BoundBones(b.Poser, [.. b.Tracks]))];
        bound.Events = [.. events];
        bound.Methods = [.. methods];
        bound.Audio = [.. audio];
        return bound;
    }

    // A value or bezier track's property binding, shared by every animation that animates the same property; -1 when the
    // node or property is missing or cannot be animated (reported once per bind).
    private int? BindValue(Node? root, AnimationTrack track, string animation)
    {
        var property = track is ValueTrack v ? v.Property : ((BezierTrack)track).Property;
        if (root?.GetNodeOrNull(track.Path) is not { } target)
            return null;
        for (var i = 0; i < _valueCount; i++)
            if (ReferenceEquals(_values[i].Binding.Owner, target) && _values[i].Property == property)
                return i;
        var binding = PropertyBinding.Create(target, property, out var problem);
        if (binding is null || binding.Components > MaxValueComponents || (track is BezierTrack && binding.Components != 1))
        {
            Log.Warning($"[AnimationPlayer] '{Name}': track '{track.Path}:{property}' of '{animation}' is skipped: {problem ?? "a bezier track animates one float"}.");
            return null;
        }

        if (track is ValueTrack value && value.Components != binding.Components)
        {
            Log.Warning($"[AnimationPlayer] '{Name}': track '{track.Path}:{property}' of '{animation}' has {value.Components} float(s) per key, the property {binding.Components}; it is skipped.");
            return null;
        }

        if (_valueCount == _values.Length)
            Array.Resize(ref _values, Math.Max(8, _values.Length * 2));
        var n = binding.Components;
        _values[_valueCount] = new ValueSlot
        {
            Binding = binding,
            Property = property,
            Components = n,
            From = new float[n],
            To = new float[n],
            Base = new float[n],
            Snapshot = new float[n],
        };
        return _valueCount++;
    }

    // A method track's keys resolved to the target's [AnimationMethod]s, with their arguments parsed once.
    private BoundMethodTrack? BindMethods(Node? root, MethodTrack track, string animation)
    {
        if (root?.GetNodeOrNull(track.Path) is not { } target)
            return null;
        var type = Serialization.TypeRegistry.GetNearest(target.GetType());
        var count = track.Times.Length;
        var infos = new Serialization.AnimationMethodInfo?[count];
        var arguments = new object?[]?[count];
        for (var i = 0; i < count; i++)
        {
            var method = i < track.Methods.Length ? track.Methods[i] : "";
            if (type?.FindAnimationMethod(method) is not { } info)
            {
                Log.Warning($"[AnimationPlayer] '{Name}': '{animation}' calls '{method}' on '{track.Path}', which has no [AnimationMethod] of that name; the key is skipped.");
                continue;
            }

            try
            {
                arguments[i] = info.ParseArguments(i < track.Arguments.Length ? track.Arguments[i] : "[]");
                infos[i] = info;
            }
            catch (Exception e) when (e is FormatException or System.Text.Json.JsonException)
            {
                Log.Warning($"[AnimationPlayer] '{Name}': '{animation}' key {i} of '{track.Path}': {e.Message}; the key is skipped.");
            }
        }

        return new BoundMethodTrack { Track = track, Target = target, Infos = infos, Arguments = arguments };
    }

    private SkeletonPoser PoserFor(Skeleton3D skeleton)
    {
        foreach (var poser in _posers)
            if (ReferenceEquals(poser.Skeleton, skeleton))
                return poser;
        if (_posers.RemoveAll(p => p.Skeleton.IsFreed) > 0)
            InvalidateBindings(); // other animations may still refer to them
        var added = new SkeletonPoser(skeleton);
        _posers.Add(added);
        return added;
    }

    private int SlotFor(Node3D target, byte kind)
    {
        for (var i = 0; i < _slotCount; i++)
            if (ReferenceEquals(_slots[i].Target, target) && _slots[i].Kind == kind)
                return i;
        if (_slotCount == _slots.Length)
            Array.Resize(ref _slots, Math.Max(16, _slots.Length * 2));
        _slots[_slotCount] = new Slot { Target = target, Kind = kind, BaseQ = Quaternion.Identity, BaseV = kind == KindScale ? Vector3.One : Vector3.Zero };
        return _slotCount++;
    }

    private sealed class Playback
    {
        public BoundAnimation? Bound;
        public double Position;
        public float Speed = 1f;

        /// <summary>The next advance raises events at the start position too (the first frame of a play).</summary>
        public bool FireStart;

        /// <summary>A non-looping animation reached its end (playing it again restarts it).</summary>
        public bool Finished;

        /// <summary>This update's root motion: movement (character space at the update's start) and turn.</summary>
        public Vector3 RootPosition;

        public float RootYaw;
    }

    private sealed class BoundAnimation(Animation animation)
    {
        public readonly Animation Animation = animation;
        public string Name = animation.ResourceName;
        public int Version = -1;
        public BoundTrack[] Tracks = [];
        public BoundBones[] Bones = [];
        public EventTrack[] Events = [];
        public BoundMethodTrack[] Methods = [];
        public BoundAudioTrack[] Audio = [];

        // Root motion (ADR 0210): the root bone's tracks, their own cursors, and the clip's whole turn.
        public int RootGeneration = -1;
        public Position3DTrack? RootPosition;
        public Rotation3DTrack? RootRotation;
        public int RootPositionCursor = -1;
        public int RootRotationCursor = -1;
        public float FullYaw;
    }

    // The tracks of one skeleton's bones.
    private readonly record struct BoundBones(SkeletonPoser Poser, BoundTrack[] Tracks);

    private sealed class BoundMethodTrack
    {
        public MethodTrack Track = null!;
        public Node Target = null!;
        public Serialization.AnimationMethodInfo?[] Infos = [];
        public object?[]?[] Arguments = [];
    }

    private struct BoundAudioTrack
    {
        public AudioTrack Track;
        public Node? Target;
    }

    // An event, method call or audio key passed this update, raised after the pose is applied.
    private struct Pending
    {
        public string? Animation;
        public string? Event;
        public Node? Target;
        public Serialization.AnimationMethodInfo? Method;
        public object?[]? Arguments;
        public AudioTrack? AudioTrack;
        public int AudioKey;
    }

    // One animated property (G1.2), shared by every animation that animates it: its binding and float buffers.
    private struct ValueSlot
    {
        public PropertyBinding Binding;
        public string Property;
        public int Components;
        public byte Flags;
        public float[] From, To, Base, Snapshot;
        public bool HasSnapshot;
    }

    // One animated channel (a node's position, rotation or scale) shared by every animation that animates it.
    private struct Slot
    {
        public Node3D? Target;
        public byte Kind;
        public byte Flags;
        public Vector3 FromV, ToV, BaseV, SnapshotV;
        public Quaternion FromQ, ToQ, BaseQ, SnapshotQ;
        public bool HasSnapshot;
    }
}
