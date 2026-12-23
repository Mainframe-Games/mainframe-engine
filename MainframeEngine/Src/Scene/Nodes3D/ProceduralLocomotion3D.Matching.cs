using System.Numerics;

namespace MainframeEngine;

// Motion matching (G1g.4c): with a Database, the walker plays the frames whose features best match where it is going and
// where its feet are, searched every SearchInterval. The feet stay the node's own (planted where the ground is, stepping on
// stairs, catching shoves), and the clip plays in time with their clock; the clip gives the pelvis's turn and tilt and the
// upper body. With MatchLegs (G1g.4f) the clip drives the legs too: the gait's steps are as uneven as the clip's (its measured
// step asymmetry, G1g.4g), a swinging foot follows the clip's ankle and the pelvis its height, while the node still locks planted feet,
// probes landings on the real ground and sizes strides to the body's speed. A switch of frames is hidden by the inertializer (the upper body) and a decaying offset (the pelvis, which
// the legs are solved under). Pure fields and arrays between Capture and Show: it runs on the job workers with the rest of
// the pose maths, and allocates nothing.
public sealed partial class ProceduralLocomotion3D
{
    /// <summary>The trajectory's time constant (s): the query's velocity and facing reach the intent's like this.</summary>
    private const float TrajectoryTime = 0.3f;

    /// <summary>Frames either side of the one playing that a search leaves out (seconds × frame rate).</summary>
    private const float SkipAround = 0.25f;

    /// <summary>A switch lands at least this many frames before its clip's end.</summary>
    private const int EndMargin = 10;

    private static readonly HumanoidBone[] MatchedSpine =
        [HumanoidBone.Spine, HumanoidBone.Chest, HumanoidBone.UpperChest, HumanoidBone.Neck, HumanoidBone.Head];

    private static readonly HumanoidBone[] MatchedArms =
    [
        HumanoidBone.LeftShoulder, HumanoidBone.LeftUpperArm, HumanoidBone.LeftLowerArm, HumanoidBone.LeftHand,
        HumanoidBone.RightShoulder, HumanoidBone.RightUpperArm, HumanoidBone.RightLowerArm, HumanoidBone.RightHand,
    ];

    private readonly HumanoidPose _matchA = new();
    private readonly HumanoidPose _matchB = new();
    private readonly HumanoidPose _matched = new(); // the clip's pose now (the pelvis's yaw from its root)
    private readonly Vector3[] _ankleLast = new Vector3[2];
    private bool _ankleSet;
    private float _matchCursor = -1f; // the frame playing (fractional); < 0: none
    private int _matchClipEnd;
    private float _matchWeight; // 0–1, eased over BlendTime
    private float _searchLeft;
    private Vector3 _hipsMatchOffset; // degrees (yaw, pitch, roll): a switch's jump, decaying
    private float _matchCost;
    private int _matchSwitches;
    private bool _matching;
    private bool _matchWanted; // captured: the walker may play the database this frame
    private string? _matchTag;
    private Vector3 _wantVelocity; // captured: the velocity the intent asks for (world, horizontal)
    private float _wantYaw; // captured: the facing it asks for (radians, world)
    private Vector3 _bodyPosition; // captured
    private float _matchedHipsY; // the clip's hips height (canonical offset from rest)
    private readonly float[] _clipRaise = new float[2]; // a swinging foot's height over its lift-off to landing line, from the clip
    private readonly Vector3[] _clipSide = new Vector3[2]; // and its sideways step off that line (world)
    private bool _steep; // the drive is slowing for stairs or a steep ramp
    private float _lengthAsymmetry; // the clip's uneven step lengths in use: (right − left) / (right + left), eased

    /// <summary>
    /// A motion database to play (G1g.4; <c>mfe anim motiondb build</c>): while the walker moves in a style the database
    /// has clips for (tagged with the style's name, or <see cref="MatchingStyle"/>), the clip frames that best match its
    /// trajectory and feet give its pelvis and upper body, and its feet step to the clip's timing. Standing, staggering,
    /// reacting, down, or in a style the database lacks (an injury's limp), it is the procedural gait. Null: the gait alone.
    /// </summary>
    [ExportGroup("Motion matching")]
    [Export]
    public MotionDatabase? Database
    {
        get;
        set
        {
            field = value;
            _matchCursor = -1f;
            _matchWeight = 0f;
            _matching = false;
        }
    }

    /// <summary>The database tag to play instead of the style's name (empty: the style's name). A limp always plays its own.</summary>
    [Export]
    public string MatchingStyle { get; set; } = string.Empty;

    /// <summary>Seconds between searches at full detail (longer at lower detail).</summary>
    [Export(Range = "0.03,1,0.01")]
    public float SearchInterval { get; set; } = 0.1f;

    /// <summary>How much better (normalised feature cost) a frame must be than carrying on, to switch to it.</summary>
    [Export(Range = "0,5,0.01")]
    public float SwitchMargin { get; set; } = 0.1f;

    /// <summary>
    /// The database drives the legs too (G1g.4f): the steps are as uneven as the clip's (its
    /// <see cref="MotionDatabase.StepAsymmetry"/> shifts the gait's clock; even on stairs), a swinging foot follows the clip's ankle (its height and sideways path), and the pelvis takes the clip's
    /// height where it is lower than the gait's (a crouch, a dip). The node still locks planted feet, lands them on the real
    /// ground (ramps, kerbs, stairs) and sizes strides to the body's speed and turn; reactions, injury and the Far level of
    /// detail go back to the gait. Off: the clip drives the pelvis's turn and the upper body only, over the gait's legs.
    /// Play a database built on this character's model.
    /// </summary>
    [Export]
    public bool MatchLegs { get; set; }

    /// <summary>
    /// How much of the clip's leg style <see cref="MatchLegs"/> applies (G1g.4h; 0–3): 1 as the clip has it, 2 and 3
    /// exaggerate it, 0 leaves the gait's legs. It scales the clip's uneven step timing and step lengths, its swing against
    /// the gait's, and its pelvis dip. The limits stay: a foot's strike moves at most a quarter of a cycle, a landing at
    /// most <see cref="MaxStepOffset"/> of the leg, the pelvis drops at most 4 % of the leg, and stairs keep even steps.
    /// </summary>
    [Export(Range = "0,3,0.05")]
    public float MatchLegsStrength { get; set; } = 1f;

    /// <summary>The most a clip's uneven steps move a strike (a share of the cycle): past it the short swing cannot reach its landing.</summary>
    private const float MaxStrikeShift = 0.25f;

    /// <summary>The most a landing moves along the travel for a clip's uneven step lengths, as a share of the leg.</summary>
    private const float MaxStepOffset = 0.18f;

    /// <summary>The fastest a foot swings (m/s, over a stride) for steps made more uneven than the clip's.</summary>
    private const float MaxSwingSpeed = 5.5f;

    /// <summary>The longest step a clip's uneven step lengths ask for, as a share of the leg.</summary>
    private const float MaxStep = 1f;

    /// <summary>The walker is playing its <see cref="Database"/>.</summary>
    public bool IsMatching => _matching;

    /// <summary>The database frame playing, or −1.</summary>
    public int MatchedFrame => _matchCursor < 0f ? -1 : (int)_matchCursor;

    /// <summary>The name of the database clip playing, or null.</summary>
    public string? MatchedClip => _matchCursor < 0f || Database is not { } database ? null : database.Clips[database.ClipAt((int)_matchCursor)].Name;

    /// <summary>The last search's cost (normalised features, squared distance).</summary>
    public float MatchCost => _matchCost;

    /// <summary>How many times a search switched frames.</summary>
    public int MatchSwitches => _matchSwitches;

    private void ResetMatching()
    {
        _matchCursor = -1f;
        _matchWeight = 0f;
        _matching = false;
        _ankleSet = false;
        _hipsMatchOffset = Vector3.Zero;
    }

    private float LegsStrength => Math.Clamp(MatchLegsStrength, 0f, 3f);

    // The legs follow the clip this frame.
    private bool LegsFromClip => MatchLegs && _matching && _matchCursor >= 0f && _detail < LocomotionDetail.Far && Database is not null;

    // On the main thread: whether the database may play, and the intent the query's trajectory heads for.
    private void CaptureMatching()
    {
        _bodyPosition = _body!.GlobalPosition;
        var style = _active!;
        _matchTag = string.IsNullOrEmpty(MatchingStyle) || style.Asymmetry > 0f ? style.ResourceName : MatchingStyle;
        _matchWanted = Database is { } database && _cycling && !_staggering && _push == Vector3.Zero && _reactionLeft < 0f &&
                       !string.IsNullOrEmpty(_matchTag) && database.FrameCount > 0 && database.HasTag(_matchTag);
        var want = Flat3(_velocity);
        if (DriveBody && _character is not null)
        {
            var direction = _direction;
            if (_moveTarget is { } target)
                direction = Flat(target - _bodyPosition);
            want = direction * (_speed > 0f ? _speed : (_requested ?? style).DefaultSpeed);
        }

        _wantVelocity = want;
        _wantYaw = want.LengthSquared() > 0.01f ? YawOf(want) : _turnTo is { } turn ? YawOf(turn) : _facingYaw;
    }

    // Plays and searches the database: advances the frame playing, searches every SearchInterval (or at a clip's end), and
    // samples the clip's pose into _matched.
    private void Match(float delta)
    {
        if (Database is not { } database)
        {
            ResetMatching();
            return;
        }

        var want = _matchWanted;
        _matchWeight = delta > 0f ? MoveTowards(_matchWeight, want ? 1f : 0f, delta / BlendTime) : want ? 1f : 0f;
        if (delta > 0f)
            _hipsMatchOffset *= 1f - Blend(delta, BlendTime * 0.3f);
        Span<float> query = stackalloc float[MotionFeatures.Count];
        Query(database, delta, query);
        if (!want && _matchWeight <= 0f)
        {
            _matchCursor = -1f;
            _matching = false;
            return;
        }

        if (_matchCursor >= 0f && delta > 0f)
        {
            // Played at the body's speed (within reason), and a little faster or slower to keep the clip's steps (its phase,
            // from its stored contacts) in time with the feet's clock: the feet stay the node's.
            var clipSpeed = database.RootSpeed((int)_matchCursor);
            var rate = clipSpeed > 0.3f ? Math.Clamp(CurrentSpeed / clipSpeed, 0.7f, 1.4f) : 1f;
            var clipPhase = database.GaitPhase((int)_matchCursor);
            if (!float.IsNaN(clipPhase))
            {
                var behind = _core.Phase - clipPhase;
                behind -= MathF.Round(behind);
                rate *= 1f + Math.Clamp(behind * 4f, -0.3f, 0.3f);
            }

            _matchCursor = MathF.Min(_matchCursor + database.FrameRate * delta * rate, _matchClipEnd - 1);
        }

        _searchLeft -= delta;
        var mustSearch = want && (_matchCursor < 0f || _matchCursor >= _matchClipEnd - 1);
        if (want && (mustSearch || _searchLeft <= 0f))
            Search(database, query, mustSearch);
        if (_matchCursor < 0f)
        {
            _matching = false;
            return;
        }

        _matching = want;
        SampleMatched(database);
    }

    // The query: the trajectory the intent asks for (the velocity and facing reach it with TrajectoryTime), the feet where
    // the node has them, and the body's velocity, in the root space of the body's facing; normalised as the database's.
    private void Query(MotionDatabase database, float delta, Span<float> query)
    {
        var yaw = _facingYaw * Deg;
        var v0 = Flat3(_velocity);
        var frames = MotionFeatures.TrajectoryFrames;
        for (var k = 0; k < frames.Length; k++)
        {
            var t = frames[k] / database.FrameRate;
            var e = MathF.Exp(-t / TrajectoryTime);
            var position = MotionFeatures.ToRoot(_wantVelocity * t + (v0 - _wantVelocity) * (TrajectoryTime * (1f - e)), yaw);
            query[k * 2] = position.X;
            query[k * 2 + 1] = position.Z;
            var facing = _wantYaw + WrapAngle(_facingYaw - _wantYaw) * e;
            var direction = MotionFeatures.ToRoot(new Vector3(MathF.Sin(facing), 0f, MathF.Cos(facing)), yaw);
            query[6 + k * 2] = direction.X;
            query[6 + k * 2 + 1] = direction.Z;
        }

        for (var s = 0; s < 2; s++)
        {
            var ankle = FootTarget((Foot)s);
            var at = MotionFeatures.ToRoot(ankle - _bodyPosition, yaw);
            var velocity = _ankleSet && delta > 0f ? MotionFeatures.ToRoot((ankle - _ankleLast[s]) / delta, yaw) : Vector3.Zero;
            _ankleLast[s] = ankle;
            Write(query, 12 + s * 3, at);
            Write(query, 18 + s * 3, velocity);
        }

        _ankleSet = true;
        Write(query, 24, MotionFeatures.ToRoot(v0, yaw));
        var mean = database.FeatureMean;
        var scale = database.FeatureScale;
        for (var i = 0; i < MotionFeatures.Count; i++)
            query[i] = (query[i] - mean[i]) / scale[i];

        static void Write(Span<float> into, int at, Vector3 value)
        {
            into[at] = value.X;
            into[at + 1] = value.Y;
            into[at + 2] = value.Z;
        }
    }

    private void Search(MotionDatabase database, ReadOnlySpan<float> query, bool mustSearch)
    {
        _searchLeft = SearchInterval * _detail switch
        {
            LocomotionDetail.Reduced => 1.5f,
            LocomotionDetail.Far => 3f,
            _ => 1f,
        };
        var current = (int)_matchCursor;
        var carryOn = current >= 0 && !mustSearch ? MotionSearch.Cost(database.FeaturesOf(current), query) : float.MaxValue;
        var skip = (int)(SkipAround * database.FrameRate);
        var found = database.Search(query, out var cost, _matchTag, current >= 0 ? current - skip : 0, current >= 0 ? current + skip : 0,
            carryOn == float.MaxValue ? float.MaxValue : MathF.Max(carryOn - SwitchMargin, 0f));
        _matchCost = found >= 0 ? cost : carryOn;
        if (found < 0)
            return;
        var clip = database.Clips[database.ClipAt(found)];
        var end = clip.Start + clip.Count;
        found = Math.Max(Math.Min(found, end - 1 - EndMargin), clip.Start);
        if (current >= 0 && _matchWeight > 0f)
        {
            // The pelvis carries on from what it showed: the jump decays (the legs are solved under it, so the inertializer,
            // which would slide the feet, does not take it); the upper body goes through the inertializer.
            var was = _matched.Hips;
            _matchCursor = found;
            SampleMatched(database);
            var now = _matched.Hips;
            _hipsMatchOffset += new Vector3(Mathf.Wrap(was.Yaw - now.Yaw, -180f, 180f), was.Pitch - now.Pitch, was.Roll - now.Roll);
            _switchPending = true;
        }

        _matchCursor = found;
        _matchClipEnd = end;
        _matchSwitches++;
    }

    // The clip's pose at the cursor, between its two frames; the pelvis's yaw relative to the clip's root.
    private void SampleMatched(MotionDatabase database)
    {
        var f0 = (int)_matchCursor;
        var f1 = Math.Min(f0 + 1, _matchClipEnd - 1);
        var t = _matchCursor - f0;
        database.GetPose(f0, _matchA);
        database.GetPose(f1, _matchB);
        foreach (var bone in MatchedSpine)
            _matched[bone] = Mix(_matchA[bone], _matchB[bone], t);
        foreach (var bone in MatchedArms)
            _matched[bone] = Mix(_matchA[bone], _matchB[bone], t);
        var (a, b) = (_matchA.Hips, _matchB.Hips);
        _matchedHipsY = a.Offset.Y + (b.Offset.Y - a.Offset.Y) * t;
        var yawA = Mathf.Wrap(a.Yaw - database.RootYaw(f0), -180f, 180f);
        var yawB = Mathf.Wrap(b.Yaw - database.RootYaw(f1), -180f, 180f);
        _matched.Hips = new HipsPose(default, yawA + (yawB - yawA) * t, a.Pitch + (b.Pitch - a.Pitch) * t, a.Roll + (b.Roll - a.Roll) * t);
    }

    // The clip's swing of a foot nearest the cursor (the one under way, or else the closer of the last and the next), sampled
    // at the node's own swing progress: the clip's ankle against its straight line from lift-off to landing, its height
    // into _clipRaise and its sideways step into _clipSide (world). Zero at lift-off and landing, so the node's feet land
    // where it probed. False if the clip has no whole swing near the cursor.
    private bool ClipSwing(int s, float progress)
    {
        var database = Database!;
        var foot = (Foot)s;
        var f = (int)_matchCursor;
        var clip = database.Clips[database.ClipAt(f)];
        var (start, end) = (clip.Start, clip.Start + clip.Count);
        var (lift, land) = (f, f);
        if (database.IsPlanted(f, foot))
        {
            // In stance at the cursor: the nearer swing, before or after.
            var (back, ahead) = (f, f);
            while (back > start && database.IsPlanted(back, foot))
                back--;
            while (ahead < end - 1 && database.IsPlanted(ahead, foot))
                ahead++;
            var useBack = !database.IsPlanted(back, foot) && (database.IsPlanted(ahead, foot) || f - back <= ahead - f);
            if (!useBack && database.IsPlanted(ahead, foot))
                return false;
            (lift, land) = useBack ? (back, back) : (ahead, ahead);
        }

        while (lift > start && !database.IsPlanted(lift, foot))
            lift--;
        while (land < end - 1 && !database.IsPlanted(land, foot))
            land++;
        if (!database.IsPlanted(lift, foot) || !database.IsPlanted(land, foot) || land - lift < 2)
            return false;

        var at = lift + progress * (land - lift);
        var f0 = Math.Min((int)at, land - 1);
        var now = Vector3.Lerp(Ankle(database, f0, s), Ankle(database, f0 + 1, s), at - f0);
        var line = Vector3.Lerp(Ankle(database, lift, s), Ankle(database, land, s), progress);
        _clipRaise[s] = MathF.Max(now.Y - line.Y, 0f);
        _clipSide[s] = MotionFeatures.ToRoot(new Vector3(now.X - line.X, 0f, 0f), -_facingYaw * Deg);
        return true;
    }

    // A foot's ankle at a frame, in the frame's root space (metres: the features un-normalised).
    private static Vector3 Ankle(MotionDatabase database, int frame, int s)
    {
        var features = database.FeaturesOf(frame);
        var mean = database.FeatureMean;
        var scale = database.FeatureScale;
        var i = 12 + s * 3;
        return new Vector3(features[i] * scale[i] + mean[i], features[i + 1] * scale[i + 1] + mean[i + 1], features[i + 2] * scale[i + 2] + mean[i + 2]);
    }

    // The pelvis between the gait's and the clip's (plus a switch's decaying jump), by the matching weight.
    private HipsPose MatchedHips(HipsPose gait)
    {
        var data = _matched.Hips;
        var t = _matchWeight;
        return gait with
        {
            Yaw = gait.Yaw + (data.Yaw + _hipsMatchOffset.X - gait.Yaw) * t,
            Pitch = gait.Pitch + (data.Pitch + _hipsMatchOffset.Y - gait.Pitch) * t,
            Roll = gait.Roll + (data.Roll + _hipsMatchOffset.Z - gait.Roll) * t,
        };
    }

    // Bones between the gait's and the clip's, by the matching weight; a hit's sway still bends the spine and chest.
    private void MatchBones(HumanoidPose pose, HumanoidBone[] bones)
    {
        foreach (var bone in bones)
        {
            var data = _matched[bone];
            if (bone is HumanoidBone.Spine or HumanoidBone.Chest)
                data = data with { Flex = data.Flex + _sway.X * SwayFlexSign * 0.5f, Abduct = data.Abduct + _sway.Y * SwayAbductSign * 0.5f };
            pose[bone] = Mix(pose[bone], data, _matchWeight);
        }
    }

    private static JointAngles Mix(JointAngles a, JointAngles b, float t) =>
        new(a.Flex + (b.Flex - a.Flex) * t, a.Abduct + (b.Abduct - a.Abduct) * t, a.Twist + (b.Twist - a.Twist) * t);
}
