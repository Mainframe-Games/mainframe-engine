using System.Numerics;

namespace MainframeEngine;

/// <summary>The parts of a humanoid <see cref="ProceduralLocomotion3D"/> writes (<see cref="ProceduralLocomotion3D.WriteMask"/>).</summary>
[Flags]
public enum LocomotionParts : byte
{
    None = 0,

    /// <summary>Upper and lower legs, feet, toes.</summary>
    Legs = 1,

    /// <summary>The hips (rotation and position).</summary>
    Pelvis = 2,

    /// <summary>Spine, chest, upper chest.</summary>
    Spine = 4,

    /// <summary>Neck and head.</summary>
    Head = 8,

    /// <summary>Shoulders, arms, hands.</summary>
    Arms = 16,

    All = Legs | Pelvis | Spine | Head | Arms,
}

/// <summary>How much work a <see cref="ProceduralLocomotion3D"/> does a frame, by its distance to the camera (<see cref="ProceduralLocomotion3D.Detail"/>).</summary>
public enum LocomotionDetail : byte
{
    /// <summary>Every frame: ground probes while a foot flies, the planted feet's roll, the head held level.</summary>
    Full,

    /// <summary>Every frame; a landing is probed once, at lift-off, and the head is not held level.</summary>
    Reduced,

    /// <summary>Every second frame; the feet on flat ground at the body's floor (no probes), no foot roll.</summary>
    Far,

    /// <summary>The gait's clock and feet go on (flat ground); nothing is written. Resumes through the inertializer.</summary>
    Off,
}

/// <summary>
/// Procedural locomotion for a humanoid (G1g.1): walks, runs, sneaks and limps a <see cref="Skeleton3D"/> or a rig of
/// <see cref="Node3D"/> joints from intent (a direction, a speed, a point to reach) with no clips. Feet plant where a
/// ray finds the ground and stay there until they lift, so they never slide; the pelvis sits as high as both legs reach;
/// the legs are solved to the feet. A child of the character's body (<see cref="Body"/>, the parent by default).
/// </summary>
/// <remarks>
/// <para>With <see cref="DriveBody"/> the node steers a <see cref="CharacterBody3D"/>'s horizontal velocity and turns the
/// body to face its travel, in its own physics step (the body's <c>MoveAndSlide</c> uses it the next step, as with root
/// motion; gravity stays the game's). Without it, game code moves the body and the gait follows whatever the body does.</para>
/// <para>The pose is written each frame from the body's render pose at <see cref="Node.ProcessPriority"/> 900 (after an
/// <see cref="AnimationPlayer"/>, before a <see cref="PhysicalBoneSimulator3D"/>), through <see cref="HumanoidRig"/>,
/// only the <see cref="WriteMask"/> parts, blended by <see cref="Weight"/>. Allocates nothing per frame.</para>
/// <para>A rig the node cannot map writes nothing: <see cref="ConfigurationWarning"/> says why (and the log once).</para>
/// </remarks>
[EditorIcon("walk", Family = EditorIconFamily.Space3D)]
public sealed partial class ProceduralLocomotion3D : Node3D
{
    private const float Gravity = 9.81f;
    private const float Rad = MathF.PI / 180f;
    private const float Deg = 180f / MathF.PI;
    private const float StartSpeed = 0.15f; // m/s: the cycle starts above this
    private const float StopSpeed = 0.08f; // and ends below this

    private struct FootState
    {
        public bool Planted;
        public Vector3 Position; // world: the contact (ankle above it by the ankle height); in swing, with the lift
        public Vector3 Normal;
        public float Yaw; // world, radians (0 = +Z)
        public Vector3 From;
        public float FromYaw;
        public Vector3 Target;
        public Vector3 TargetNormal;
        public float TargetYaw;
        public float Progress; // 0–1 in swing
        public float Duration; // step mode: seconds for the swing
        public int TreadSide; // a landing moved off an edge: +1 onto the tread ahead, −1 back, 0 not yet (locked from mid-swing)
        public bool Aimed; // the landing was probed in this swing (below Full detail it is not re-probed)
    }

    private readonly FootState[] _feet = new FootState[2];
    private readonly HumanoidPose _pose = new();
    private readonly Vector3[] _hipOffset = new Vector3[2];
    private readonly float[] _ankleHeight = new float[2];
    private readonly float[] _toeReach = new float[2]; // ankle to the ball of the foot (the toes joint), horizontally
    private readonly float[] _toeDrop = new float[2]; // ankle down to the ball of the foot
    private readonly Vector3[] _roll = new Vector3[2]; // the ankle's rise from rolling on the ball or heel (world)
    private readonly float[] _pitch = new float[2]; // the foot's pitch last frame (degrees)
    private readonly float[] _liftPitch = new float[2]; // its pitch when it left the ground
    private readonly bool[] _wasPlanted = new bool[2];
    private bool _pitchSet;
    private float _flightTime = -1f; // seconds since a run's take-off (−1: on the ground)
    private float _flightStartY;
    private float _flightLength;
    private const float MaxPitchRate = 600f; // degrees per second
    private readonly float[] _knee = new float[2]; // the knee last frame (degrees)
    private const float MaxSwingKneeRate = 900f; // degrees per second
    private readonly float[] _upperLength = new float[2];
    private readonly float[] _lowerLength = new float[2];
    private readonly bool[] _virtualFoot = new bool[2];

    private HumanoidRig? _rig;
    private Node3D? _body;
    private CharacterBody3D? _character;
    private GaitStyle[] _builtIns = [];
    private GaitStyle? _requested;
    private GaitStyle? _active;
    private ulong _mask;
    private Vector3 _restHips;
    private float _legLength;
    private bool _ready;
    private bool _initialised;

    // Intent.
    private Vector3 _direction;
    private float _speed = -1f;
    private Vector3? _turnTo;
    private bool _turnStarted;
    private int _turnLead = -1; // the foot a TurnTo steps with first (the turn's side), until it has stepped
    private bool _pivotTurn; // a half turn: two pivot steps
    private int _pivotSteps;
    private Vector3? _moveTarget;
    private Vector3 _drive;
    private float _stopDistance;

    // The body's motion (render pose).
    private Vector3 _lastPosition;
    private bool _blocked; // Blocked has fired for the step ahead
    private float _lastBodyY; // the body's height last frame, to keep the hips still in the world when it climbs a step
    private Vector3 _velocity;
    private Vector3 _acceleration;
    private float _heading;
    private float _yawRate;

    // The gait.
    private GaitCore _core;
    private GaitSample _sample;
    private bool _cycling;
    private bool _moved;
    private float _cycleWeight;
    private float _leanPitch;
    private float _leanRoll;
    private float _hipsY;
    private const float HipsFollow = 0.05f; // s: the hips' time constant towards the height the legs give
    private const float MaxHipsSpeed = 1.2f; // m/s: faster body or target moves are steps, not motion
    private bool _hipsSet;
    private int _lastStepped = -1;

    // Switches (G1g.2): the pose shown, the two before it, and the inertializer that hides a switch's jump.
    private readonly Inertializer _inertializer = new();
    private readonly HumanoidPose _shown = new();
    private HumanoidPose _last = new();
    private HumanoidPose _beforeLast = new();
    private readonly HumanoidPose _source = new();
    private readonly HumanoidPose _sourceBefore = new();
    private bool _hasLast;
    private bool _switchPending;
    private readonly float[] _injury = new float[2]; // per leg, 0–1 (Injure, leg hits)
    private ulong _blending; // the bones the inertializer's last switch covered
    private ulong _takeOver; // bones the node starts writing: their switch starts from what the rig shows
    private float _weight = -1f; // the weight applied, easing to Weight

    // Layers (G1g.2c): bones out of WriteMask belong to another writer (an AnimationPlayer's clip, game code). The node
    // reads what it wrote this frame (before its own write) and last frame, so parts taken over start with their velocity,
    // and parts handed back blend into it: a second inertializer adds the decaying offset to the other writer's pose.
    private readonly Inertializer _handOff = new();
    private readonly HumanoidPose _other = new();
    private readonly HumanoidPose _otherBefore = new();
    private ulong _watched; // bones _other read last frame (their _otherBefore is valid)
    private ulong _released; // bones handed back whose offset still decays
    private ulong _releasing; // bones dropped from the mask since the last frame
    private ulong _resumed; // bones taken back while their hand-off still decayed
    private HumanoidPose _handShown = new(); // what the hand-off wrote last frame, and the frame before
    private HumanoidPose _handShownBefore = new();
    private readonly HumanoidPose _handSource = new();
    private readonly HumanoidPose _handSourceBefore = new();
    private readonly Quaternion[] _handWritten = new Quaternion[HumanoidBones.Count]; // the joints' rotations it wrote
    private Vector3 _handHips;

    // Look-at (G1g.2c): the point, the turn shown (degrees: yaw to the left, pitch up, from the facing) and how much of it.
    private Vector3? _lookTarget;
    private Vector2 _look;
    private float _lookAmount;
    private float _lookOn; // 0–1 linear, eased into _lookAmount

    // Reactions (G1g.3): the velocity a shove left on the body, its capture offset, the upper body's sway, and the
    // simulated upper body.
    private Vector3 _push;
    private Vector3 _capture;
    private Vector3 _captureShown; // the capture offset the feet aim at: follows _capture at CaptureRate
    private bool _staggering;
    private Vector2 _sway; // degrees: bend towards the facing, towards the left
    private Vector2 _swayRate;
    private PhysicalBoneSimulator3D? _simulator;
    private string[] _reactionBones = [];
    private float _reactionLeft = -1f; // seconds the upper body still simulates (−1: not)

    // Crowds (G1g.2d): what the pose job reads instead of nodes (captured on the main thread), and the level of detail.
    private Transform3D _space;
    private float _facingYaw;
    private bool _facingRead; // ReadFacing
    private readonly bool[] _landed = new bool[2]; // by StepFeet, for the signals of FinishFeet
    private bool _stopped;
    private Vector3 _facingNow;
    private float _yawNow;
    private float _bodyY;
    private float _frameDelta;
    private LocomotionDetail _detail;
    private bool _blendAll; // the next switch blends the legs and pelvis too (a change of detail)
    private float _skipped; // seconds of frames a Far walker skipped
    private readonly int _parity = s_parity++ & 1; // the frames a Far walker updates on
    private static int s_parity;
    internal int CrowdSlot = -1;

    /// <summary>The seconds this frame's pose covers (a Far walker's skipped frames included).</summary>
    internal float FrameDelta => _frameDelta;

    // Falls and get-up (G1g.3b).
    private enum Down : byte { Standing, Fallen, Aligning, GettingUp }
    private Down _down;
    private float _downTime; // seconds in the state
    private float _restTime; // seconds the ragdoll has been still
    private bool _faceDown;
    private float _driveStrength;
    private float _holdStrength;
    private Vector3 _alignedAt;
    private Transform3D[] _lying = []; // the ragdoll's bodies where they lay, put back after the body moves under them
    private bool _putBack; // where the body is moving under the lying hips
    private float _groundFit; // the hips' height offset that puts the lowest part on the ground (metres, canonical)

    public ProceduralLocomotion3D()
    {
        ProcessPriority = 900; // after the AnimationPlayer, before the physical bone simulator (1000)
    }

    /// <summary>The character's body (a <see cref="CharacterBody3D"/> to drive; empty: the parent).</summary>
    [Export]
    public NodePath Body { get; set; } = new();

    /// <summary>A humanoid <see cref="Skeleton3D"/> to animate (or leave empty and set <see cref="JointsRoot"/>).</summary>
    [Export]
    public NodePath Skeleton { get; set; } = new();

    /// <summary>The style requested by name (<see cref="Request(string)"/>): <c>walk</c>, <c>run</c>, <c>sneak</c>, <c>limp</c> or one of <see cref="Styles"/>.</summary>
    [Export]
    public string Style { get; set; } = "walk";

    /// <summary>Styles to pick by name besides the built-in four (a style named like a built-in replaces it).</summary>
    [Export]
    public GaitStyle[] Styles { get; set; } = [];

    /// <summary>When the body's speed leaves the style's range, use the faster (or slower) style of <see cref="Styles"/> whose range holds it.</summary>
    [Export]
    public bool AutoGait { get; set; } = true;

    /// <summary>The node sets the body's horizontal velocity and turns it (false: game code moves the body).</summary>
    [Export]
    public bool DriveBody { get; set; } = true;

    /// <summary>
    /// Off: the node writes nothing and leaves the body alone. Turned back on, it takes the pose over from what the rig
    /// shows through the inertializer.
    /// </summary>
    [Export]
    public bool Enabled
    {
        get;
        set
        {
            if (value && !field)
            {
                _hasLast = false;
                _switchPending = true;
            }

            field = value;
        }
    } = true;

    /// <summary>How much of the procedural pose is written over what is already there (0–1; a change eases in over <see cref="BlendTime"/>).</summary>
    [Export(Range = "0,1,0.01")]
    public float Weight
    {
        get;
        set => field = Math.Clamp(value, 0f, 1f);
    } = 1f;

    /// <summary>
    /// The parts the node writes; the rest stay the game's or an <see cref="AnimationPlayer"/>'s (an upper-body clip over
    /// the gait: the player runs first and the node leaves those bones alone). The legs are solved for the node's own
    /// pelvis. A change hands parts over both ways through the inertializer: parts taken start from the other writer's pose
    /// and velocity, parts given back blend from the node's pose into the other writer's over <see cref="BlendTime"/>.
    /// </summary>
    [Export]
    public LocomotionParts WriteMask
    {
        get;
        set
        {
            field = value;
            var mask = MaskOf(value);
            if (_ready && mask != _mask)
            {
                _takeOver |= mask & ~_mask;
                _switchPending |= (mask & ~_mask) != 0;
                _releasing |= _mask & ~mask;
                _releasing &= ~mask;
                _resumed |= mask & _released; // taken back mid hand-off: from what the hand-off showed
                _released &= ~mask;
            }

            _mask = mask;
        }
    } = LocomotionParts.All;

    /// <summary>Seconds a discrete switch (a start, a stop, a style, parts taken over) takes to blend out (inertialization).</summary>
    [Export(Range = "0.05,1,0.01")]
    public float BlendTime
    {
        get => _inertializer.BlendTime;
        set => _inertializer.BlendTime = _handOff.BlendTime = value;
    }

    /// <summary>The leg a style's <see cref="GaitStyle.Asymmetry"/> favours.</summary>
    [Export]
    public Foot HurtLeg { get; set; } = Foot.Right;

    /// <summary>The character's mass (kg): a shove's impulse over it is the speed it gives the body (<see cref="ApplyImpulse"/>).</summary>
    [Export(Range = "1,500,1")]
    public float Mass
    {
        get;
        set => field = MathF.Max(value, 1f);
    } = 70f;

    /// <summary>
    /// An optional <see cref="PhysicalBoneSimulator3D"/> on the skeleton: a hit simulates its spine, neck, head and arm
    /// bodies for <see cref="ReactionTime"/>, pulled by its drives (set its <see cref="PhysicalBoneSimulator3D.DriveStrength"/>)
    /// towards the pose this node writes, then hands them back through the inertializer. Give the chest's body a
    /// <see cref="PhysicalBone3D.HoldStrength"/> (0.5) and the simulator a <see cref="PhysicalBoneSimulator3D.HoldStrength"/>:
    /// local drives alone sag under gravity. Put its bodies on a layer the character's body neither collides with nor
    /// masks.
    /// </summary>
    [Export]
    public NodePath Simulator
    {
        get;
        set
        {
            field = value;
            if (_ready)
                BindSimulator();
        }
    } = new();

    /// <summary>Seconds a hit keeps the upper body simulated (<see cref="Simulator"/>).</summary>
    [Export(Range = "0.1,5,0.05")]
    public float ReactionTime { get; set; } = 1f;

    /// <summary>The root of a rig of <see cref="Node3D"/> joints (when <see cref="Skeleton"/> is empty).</summary>
    [ExportGroup("Joints")]
    [Export]
    public NodePath JointsRoot { get; set; } = new();

    /// <summary>Where a leg without a foot joint ends, in its lower leg's local space (zero: the upper leg's length on).</summary>
    [Export]
    public Vector3 LegEndOffset { get; set; }

    [Export] public NodePath Hips { get; set; } = new();
    [Export] public NodePath Spine { get; set; } = new();
    [Export] public NodePath Chest { get; set; } = new();
    [Export] public NodePath Head { get; set; } = new();
    [Export] public NodePath LeftUpperLeg { get; set; } = new();
    [Export] public NodePath LeftLowerLeg { get; set; } = new();
    [Export] public NodePath LeftFoot { get; set; } = new();
    [Export] public NodePath RightUpperLeg { get; set; } = new();
    [Export] public NodePath RightLowerLeg { get; set; } = new();
    [Export] public NodePath RightFoot { get; set; } = new();
    [Export] public NodePath LeftUpperArm { get; set; } = new();
    [Export] public NodePath LeftLowerArm { get; set; } = new();
    [Export] public NodePath RightUpperArm { get; set; } = new();
    [Export] public NodePath RightLowerArm { get; set; } = new();

    /// <summary>A foot touched down: the foot, its contact point and the ground's normal (world).</summary>
    [Signal] public event Action<Foot, Vector3, Vector3>? FootPlanted;

    /// <summary>The style in use changed (a request, or <see cref="AutoGait"/>): its name.</summary>
    [Signal] public event Action<string>? GaitChanged;

    /// <summary>The body came to rest with both feet down.</summary>
    [Signal] public event Action? Stopped;

    /// <summary>A <see cref="MoveTo"/> point was reached.</summary>
    [Signal] public event Action? Arrived;

    /// <summary>A shove too big to catch knocked the character down: it is a passive ragdoll (needs a <see cref="Simulator"/>).</summary>
    [Signal] public event Action? Fallen;

    /// <summary>The character stood up again after a fall, and walks on.</summary>
    [Signal] public event Action? GotUp;

    /// <summary>
    /// A step higher than the style's <see cref="GaitStyle.StepHeight"/> is ahead: with <see cref="DriveBody"/> the body
    /// stops before it on both feet. Fires once, when the body has stopped; again only after the way was clear.
    /// </summary>
    [Signal] public event Action? Blocked;

    /// <summary>Why the node does nothing (an unmappable rig, a missing body), or null.</summary>
    public string? ConfigurationWarning { get; private set; }

    /// <summary>The rig the node animates, once ready (null when it cannot map one).</summary>
    public HumanoidRig? Rig => _rig;

    /// <summary>
    /// The skeleton's humanoid map, when the names alone do not find it (tools pass the model's <c>.mfmeta</c> map); null:
    /// detected from the bone names. Read when the node enters the tree.
    /// </summary>
    public HumanoidMap? Map { get; set; }

    /// <summary>The style in use (after <see cref="AutoGait"/>).</summary>
    public GaitStyle? CurrentStyle => _active;

    /// <summary>Where in the cycle (0–1; the left foot touches down at 0).</summary>
    public float Phase => _core.Phase;

    /// <summary>The body's horizontal speed (m/s, from its render pose).</summary>
    public float CurrentSpeed => _velocity.Length();

    /// <summary>The gait is cycling (moving), not standing or stepping in place.</summary>
    public bool IsMoving => _cycling;

    /// <summary>The parameters in use (blended).</summary>
    public GaitParameters Parameters => _core.Current;

    /// <summary>The body's lean applied this frame (degrees: forward, and into a turn to the left).</summary>
    public (float Pitch, float Roll) Lean => (_leanPitch, _leanRoll);

    /// <summary>A shove's capture point is outside the feet: they step towards it.</summary>
    public bool IsStaggering => _staggering;

    /// <summary>The velocity a shove still adds to the body (m/s, world, horizontal).</summary>
    public Vector3 PushVelocity => _push;

    /// <summary>Down after a fall: a ragdoll, or getting up.</summary>
    public bool IsDown => _down != Down.Standing;

    /// <summary>Getting up after a fall, and from lying face down (else face up).</summary>
    public bool IsGettingUp => _down == Down.GettingUp;

    /// <summary>The last get-up started from lying face down.</summary>
    public bool GotUpFromFaceDown => _faceDown;

    /// <summary>The upper body is simulated after a hit (<see cref="Simulator"/>).</summary>
    public bool IsReacting => _reactionLeft >= 0f;

    /// <summary>The upper body's sway from hits (degrees): bend towards the facing, and towards the character's left.</summary>
    public Vector2 Sway => _sway;

    /// <summary>The foot is down.</summary>
    public bool IsFootPlanted(Foot foot) => _feet[(int)foot].Planted;

    /// <summary>Where the foot is down (world contact point), or where it is in its swing.</summary>
    public Vector3 PlantedPosition(Foot foot) => _feet[(int)foot].Position;

    /// <summary>The ankle (or leg end) position the leg is solved to this frame (world).</summary>
    public Vector3 FootTarget(Foot foot) =>
        _feet[(int)foot].Position + _feet[(int)foot].Normal * _ankleHeight[(int)foot] + _roll[(int)foot];

    // ── Requests ──────────────────────────────────────────────────────────

    /// <summary>Uses the style named <paramref name="style"/> (a built-in or one of <see cref="Styles"/>); unknown names are logged and ignored.</summary>
    public void Request(string style)
    {
        Style = style;
        if (_ready)
            Resolve(style);
    }

    /// <summary>
    /// How hurt <paramref name="foot"/>'s leg is (0–1): what <see cref="Injure"/> and hits on it added, and at least the
    /// active style's <see cref="GaitStyle.Asymmetry"/> on <see cref="HurtLeg"/> (a limp's leg is hurt). An injured
    /// standing leg braces less: a push towards it fades slower and a smaller one knocks the character down.
    /// </summary>
    public float GetInjury(Foot foot)
    {
        var s = foot == Foot.Left ? 0 : 1;
        var limp = foot == HurtLeg && _active is { } style ? style.Asymmetry : 0f;
        return MathF.Max(_injury[s], limp);
    }

    /// <summary>
    /// Hurts <paramref name="foot"/>'s leg by <paramref name="amount"/> (0–1, added; negative heals). Past
    /// <see cref="LimpInjury"/> the character limps on its worst leg (<see cref="HurtLeg"/>, the <c>limp</c> style, blended).
    /// </summary>
    public void Injure(Foot foot, float amount)
    {
        var s = foot == Foot.Left ? 0 : 1;
        _injury[s] = Math.Clamp(_injury[s] + amount, 0f, 1f);
        var worst = _injury[0] >= _injury[1] ? Foot.Left : Foot.Right;
        if (_injury[worst == Foot.Left ? 0 : 1] < LimpInjury)
            return;
        HurtLeg = worst;
        if (Style != "limp")
            Request(Gait.Limp);
    }

    /// <summary>The injury from which a leg makes the character limp (<see cref="Injure"/>).</summary>
    public const float LimpInjury = 0.4f;

    /// <summary>A hit on a leg of this impulse (N·s, horizontal) injures it fully (<see cref="ApplyImpulse"/>).</summary>
    private const float LegHitFull = 150f;

    /// <summary>Uses a built-in style.</summary>
    public void Request(Gait gait) => Request(gait switch
    {
        Gait.Run => "run",
        Gait.Sneak => "sneak",
        Gait.Limp => "limp",
        _ => "walk",
    });

    /// <summary>Moves in <paramref name="direction"/> (world, flattened; zero stops). Cancels a <see cref="MoveTo"/>.</summary>
    public void SetDirection(Vector3 direction)
    {
        _moveTarget = null;
        _direction = Flat(direction);
        if (_direction != Vector3.Zero)
        {
            _turnTo = null;
            _turnLead = -1;
            _pivotTurn = false;
        }
    }

    /// <summary>The speed to move at (m/s; 0 or less: the style's <see cref="GaitStyle.DefaultSpeed"/>).</summary>
    public void SetSpeed(float speed) => _speed = speed;

    /// <summary>Turns on the spot to face <paramref name="direction"/> (world, flattened), stepping (needs <see cref="DriveBody"/>).</summary>
    public void TurnTo(Vector3 direction)
    {
        var flat = Flat(direction);
        _turnTo = flat == Vector3.Zero ? null : flat;
        _turnStarted = false;
    }

    /// <summary>Walks to <paramref name="point"/> and stops within <paramref name="stopDistance"/> of it (needs <see cref="DriveBody"/>); <see cref="Arrived"/> fires there.</summary>
    public void MoveTo(Vector3 point, float stopDistance = 0.3f)
    {
        _moveTarget = point;
        _stopDistance = MathF.Max(stopDistance, 0.01f);
        _turnTo = null;
    }

    /// <summary>Stops on both feet.</summary>
    public void Stop()
    {
        _moveTarget = null;
        _direction = Vector3.Zero;
    }

    /// <summary>
    /// Turns the head towards a world point (null: back to the facing): head, neck and chest share the turn, the head most,
    /// each within its <see cref="HumanoidLimits"/> (a point behind is as far round as they go). Eased in and out and
    /// followed at a person's speed; a rig of nodes with only a head (and a spine) turns those. Not
    /// <see cref="Node3D.LookAt(Vector3, Vector3?)"/>, which turns the node itself.
    /// </summary>
    public void LookAt(Vector3? point) => _lookTarget = point;

    /// <summary>The point <see cref="LookAt(Vector3?)"/> was given, or null.</summary>
    public Vector3? LookTarget => _lookTarget;

    /// <summary>How much of the turn towards <see cref="LookAt(Vector3?)"/>'s point is shown (0–1).</summary>
    [Export(Range = "0,1,0.01")]
    public float LookAtWeight
    {
        get;
        set => field = Math.Clamp(value, 0f, 1f);
    } = 1f;

    /// <summary>
    /// Solve the pose on the job workers (<see cref="Jobs"/>), batched with every other walker of the tree that does: the
    /// first of them to process each frame updates them all, probes and signals on the main thread, the pose maths as a
    /// job, the rig writes on the main thread again. The poses are the same either way. A walker with a
    /// <see cref="Simulator"/>, and every walker in the editor, updates on its own.
    /// </summary>
    [ExportGroup("Crowds")]
    [Export]
    public bool UseJobs { get; set; } = true;

    /// <summary>Metres from the camera within which the walker is <see cref="LocomotionDetail.Full"/> detail.</summary>
    [Export(Range = "0,1000,0.5")]
    public float FullDetailDistance { get; set; } = 25f;

    /// <summary>Metres from the camera within which the walker is at least <see cref="LocomotionDetail.Reduced"/> detail.</summary>
    [Export(Range = "0,1000,0.5")]
    public float ReducedDetailDistance { get; set; } = 60f;

    /// <summary>Metres from the camera within which the walker is at least <see cref="LocomotionDetail.Far"/> detail; beyond, <see cref="LocomotionDetail.Off"/>.</summary>
    [Export(Range = "0,10000,1")]
    public float FarDetailDistance { get; set; } = 150f;

    /// <summary>
    /// The level of detail this frame, by the body's distance to its viewport's camera (<see cref="FullDetailDistance"/>,
    /// <see cref="ReducedDetailDistance"/>, <see cref="FarDetailDistance"/>); outside the camera's view and beyond
    /// <see cref="FullDetailDistance"/>, <see cref="LocomotionDetail.Off"/>. Full when there is no camera.
    /// </summary>
    public LocomotionDetail Detail => _detail;

    /// <summary>
    /// A hit or shove of <paramref name="impulse"/> (N·s, world) at <paramref name="position"/> (world). Its horizontal
    /// part over <see cref="Mass"/> pushes the body (with <see cref="DriveBody"/>), and the feet step towards where that
    /// push would come to rest (its capture point) until they catch it: a stagger. Above the hips it bends the upper body
    /// away from the hit, and with a <see cref="Simulator"/> the upper body takes it as an active ragdoll.
    /// </summary>
    public void ApplyImpulse(Vector3 impulse, Vector3 position)
    {
        if (!_ready || _body is null)
            return;
        if (_down == Down.Fallen)
        {
            // A ragdoll on the ground: the nearest body takes it, and it lies longer.
            Nearest(position)?.ApplyImpulse(impulse * (1.5f * Nearest(position)!.Mass / Mass), position);
            _restTime = 0f;
            return;
        }

        if (_down != Down.Standing)
            return;
        var change = new Vector3(impulse.X, 0f, impulse.Z) / Mass;
        if (DriveBody && _character is not null)
            _push += change;

        // Higher hits bend the upper body more: none at the hips, all of it at the shoulders.
        var hipsY = _body.GlobalPosition.Y + _legLength;
        var height = Math.Clamp((position.Y - hipsY) / (0.6f * _legLength), 0f, 1f);
        var facing = Facing();
        // A hit below the hips is on a leg, the one on its side, and hurts it.
        if (position.Y < hipsY - 0.1f * _legLength)
        {
            var side = Vector3.Dot(position - _body.GlobalPosition, Left(facing)) >= 0f ? Foot.Left : Foot.Right;
            Injure(side, new Vector2(impulse.X, impulse.Z).Length() / LegHitFull);
        }

        _swayRate += new Vector2(Vector3.Dot(change, facing), Vector3.Dot(change, Left(facing))) * (SwayKick * height);

        if (_simulator is { } simulator && height > 0f && _reactionBones.Length > 0)
        {
            if (_reactionLeft < 0f)
                simulator.PhysicalBonesStartSimulation(_reactionBones);
            _reactionLeft = ReactionTime;
            // The struck body takes 1.5 times the body's change of speed: it moves before the rest of the body follows.
            if (Nearest(position) is { } struck)
                struck.ApplyImpulse(impulse * (1.5f * struck.Mass / Mass), position);
        }
    }

    // The simulated body nearest a point.
    private PhysicalBone3D? Nearest(Vector3 position)
    {
        PhysicalBone3D? struck = null;
        var nearest = float.MaxValue;
        foreach (var bone in _simulator!.PhysicalBones)
        {
            if (!bone.IsSimulatingPhysics)
                continue;
            var distance = Vector3.DistanceSquared(bone.GlobalPosition, position);
            if (distance < nearest)
                (nearest, struck) = (distance, bone);
        }

        return struck;
    }

    /// <summary>The most a hit bends the upper body (degrees, each way).</summary>
    private const float MaxSway = 35f;

    // The canonical spine's flex bends it forward and its abduct to the character's left (ShoveSwaysTheUpperBody).
    private const float SwayFlexSign = 1f;
    private const float SwayAbductSign = 1f;

    /// <summary>Degrees per second of upper-body bend per m/s of shove at the shoulders.</summary>
    private const float SwayKick = 160f;

    /// <summary>The sway spring: natural frequency (rad/s) and damping ratio.</summary>
    private const float SwayFrequency = 7f;

    private const float SwayDamping = 0.55f;

    /// <summary>A capture offset this long (m) or more, outside the support, makes the feet step.</summary>
    private const float StaggerOffset = 0.08f;

    // ── Setup ─────────────────────────────────────────────────────────────

    protected override void OnReady()
    {
        base.OnReady();
        _mask = MaskOf(WriteMask);
        _builtIns = [GaitStyle.Create(Gait.Walk), GaitStyle.Create(Gait.Run), GaitStyle.Create(Gait.Sneak), GaitStyle.Create(Gait.Limp)];
        ConfigurationWarning = Bind();
        if (ConfigurationWarning is { } warning)
        {
            Log.Warning($"[Animation] ProceduralLocomotion3D '{Name}': {warning}");
            _rig = null;
            return;
        }

        Measure();
        BindSimulator();
        _ready = true;
        Resolve(Style);
    }

    private string? Bind()
    {
        _body = Body.IsEmpty ? ParentNode3D : GetNodeOrNull<Node3D>(Body);
        if (_body is null)
            return "it needs a Node3D body (Body, or the parent).";
        _character = _body as CharacterBody3D;

        try
        {
            if (!Skeleton.IsEmpty)
            {
                if (GetNodeOrNull<Skeleton3D>(Skeleton) is not { } skeleton)
                    return $"no Skeleton3D at '{Skeleton}'.";
                var map = Map ?? HumanoidMap.Detect(skeleton, null, out _);
                if (Missing(map, feet: true) is { } missing)
                    return $"the skeleton has no {missing}.";
                _rig = new HumanoidRig(skeleton, map);
                return null;
            }

            if (JointsRoot.IsEmpty || GetNodeOrNull<Node3D>(JointsRoot) is not { } root)
                return JointsRoot.IsEmpty ? "set Skeleton or JointsRoot." : $"no Node3D at '{JointsRoot}'.";
            var overrides = new Dictionary<string, string>();
            foreach (var (bone, path) in JointPaths())
            {
                if (path.IsEmpty)
                    continue;
                if (GetNodeOrNull<Node3D>(path) is not { } joint)
                    return $"no joint node at '{path}' ({bone}).";
                overrides[bone.ToString()] = root.GetPathTo(joint).ToString();
            }

            var jointMap = HumanoidMap.Detect(root, overrides, out _);
            if (Missing(jointMap, feet: false) is { } absent)
                return $"the joints have no {absent}.";
            _rig = new HumanoidRig(root, jointMap, LegEndOffset == Vector3.Zero ? null : LegEndOffset);
            return null;
        }
        catch (ArgumentException e)
        {
            return e.Message;
        }
    }

    // The simulator and the bones a hit simulates, by their skeleton names.
    private void BindSimulator()
    {
        if (_reactionLeft >= 0f)
            _simulator?.PhysicalBonesStopSimulation();
        _reactionLeft = -1f;
        _simulator = null;
        _reactionBones = [];
        if (Simulator.IsEmpty)
            return;
        _simulator = GetNodeOrNull<PhysicalBoneSimulator3D>(Simulator);
        if (_simulator is null || _rig?.JointsRoot is not null)
        {
            Log.Warning($"[Animation] ProceduralLocomotion3D '{Name}': no PhysicalBoneSimulator3D on its skeleton at '{Simulator}'.");
            _simulator = null;
            return;
        }

        if (_simulator.DriveStrength <= 0f)
            Log.Warning($"[Animation] ProceduralLocomotion3D '{Name}': the simulator's DriveStrength is 0, so a hit leaves the upper body limp.");
        // The spine and every bone under it (arms, head, fingers): a held body jointed to a simulated one would fight it.
        var skeleton = _rig!.Skeleton;
        var spine = _rig.GetRigBone(HumanoidBone.Spine);
        var names = new List<string>();
        for (var bone = 0; bone < skeleton.GetBoneCount() && spine >= 0; bone++)
        {
            var up = bone;
            while (up >= 0 && up != spine)
                up = skeleton.GetBoneParent(up);
            if (up == spine)
                names.Add(skeleton.GetBoneName(bone));
        }

        _reactionBones = [.. names];
    }

    private static readonly ulong ReactionMask = BuildMask(LocomotionParts.Spine | LocomotionParts.Head | LocomotionParts.Arms);

    private static string? Missing(HumanoidMap map, bool feet)
    {
        string? missing = null;
        foreach (var bone in RequiredBones)
        {
            if (!feet && bone is HumanoidBone.LeftFoot or HumanoidBone.RightFoot)
                continue;
            if (map.Get(bone) is null)
                missing = missing is null ? bone.ToString() : $"{missing}, {bone}";
        }

        return missing;
    }

    private static readonly HumanoidBone[] RequiredBones =
    [
        HumanoidBone.Hips, HumanoidBone.LeftUpperLeg, HumanoidBone.LeftLowerLeg, HumanoidBone.LeftFoot,
        HumanoidBone.RightUpperLeg, HumanoidBone.RightLowerLeg, HumanoidBone.RightFoot,
    ];

    private IEnumerable<(HumanoidBone, NodePath)> JointPaths()
    {
        yield return (HumanoidBone.Hips, Hips);
        yield return (HumanoidBone.Spine, Spine);
        yield return (HumanoidBone.Chest, Chest);
        yield return (HumanoidBone.Head, Head);
        yield return (HumanoidBone.LeftUpperLeg, LeftUpperLeg);
        yield return (HumanoidBone.LeftLowerLeg, LeftLowerLeg);
        yield return (HumanoidBone.LeftFoot, LeftFoot);
        yield return (HumanoidBone.RightUpperLeg, RightUpperLeg);
        yield return (HumanoidBone.RightLowerLeg, RightLowerLeg);
        yield return (HumanoidBone.RightFoot, RightFoot);
        yield return (HumanoidBone.LeftUpperArm, LeftUpperArm);
        yield return (HumanoidBone.LeftLowerArm, LeftLowerArm);
        yield return (HumanoidBone.RightUpperArm, RightUpperArm);
        yield return (HumanoidBone.RightLowerArm, RightLowerArm);
    }

    // The leg geometry in canonical space, from the rest pose (the hips' T-pose is their rest).
    private void Measure()
    {
        var rig = _rig!;
        _restHips = rig.RestCanonicalPosition(HumanoidBone.Hips);
        _legLength = rig.Proportions.LegLength;
        for (var s = 0; s < 2; s++)
        {
            var (upper, lower, foot) = Leg((Foot)s);
            var hip = rig.RestCanonicalPosition(upper);
            var knee = rig.RestCanonicalPosition(lower);
            var ankle = rig.RestCanonicalPosition(foot);
            _hipOffset[s] = hip - _restHips;
            _upperLength[s] = Vector3.Distance(hip, knee);
            _lowerLength[s] = Vector3.Distance(knee, ankle);
            _virtualFoot[s] = rig.IsVirtual(foot);
            _ankleHeight[s] = _virtualFoot[s] ? 0f : MathF.Max(ankle.Y, 0f);
            var toes = s == 0 ? HumanoidBone.LeftToes : HumanoidBone.RightToes;
            var reach = rig.GetRigBone(toes) >= 0 ? rig.RestCanonicalPosition(toes) - ankle : Vector3.Zero;
            _toeReach[s] = MathF.Max(MathF.Sqrt(reach.X * reach.X + reach.Z * reach.Z), 1.2f * _ankleHeight[s]);
            _toeDrop[s] = reach == Vector3.Zero ? _ankleHeight[s] : Math.Clamp(-reach.Y, 0f, _ankleHeight[s]);
        }
    }

    private void Resolve(string name)
    {
        var style = Find(name);
        if (style is null)
        {
            Log.Warning($"[Animation] ProceduralLocomotion3D '{Name}': no gait style named '{name}'.");
            return;
        }

        _requested = style;
        SetActive(style);
    }

    private GaitStyle? Find(string name)
    {
        foreach (var style in Styles)
            if (style is not null && string.Equals(style.ResourceName, name, StringComparison.OrdinalIgnoreCase))
                return style;
        foreach (var style in _builtIns)
            if (string.Equals(style.ResourceName, name, StringComparison.OrdinalIgnoreCase))
                return style;
        return null;
    }

    private void SetActive(GaitStyle style)
    {
        if (ReferenceEquals(style, _active))
            return;
        if (_active is not null)
            _switchPending = true;
        _active = style;
        GaitChanged?.Invoke(style.ResourceName);
    }

    private static (HumanoidBone Upper, HumanoidBone Lower, HumanoidBone Foot) Leg(Foot foot) => foot == Foot.Left
        ? (HumanoidBone.LeftUpperLeg, HumanoidBone.LeftLowerLeg, HumanoidBone.LeftFoot)
        : (HumanoidBone.RightUpperLeg, HumanoidBone.RightLowerLeg, HumanoidBone.RightFoot);

    private static readonly ulong SolvedBones = BuildMask(LocomotionParts.Legs | LocomotionParts.Pelvis);

    // Every mask, built once: WriteMask can change each frame.
    private static readonly ulong[] Masks = BuildMasks();

    private static ulong MaskOf(LocomotionParts parts) => Masks[(int)(parts & LocomotionParts.All)];

    private static ulong[] BuildMasks()
    {
        var masks = new ulong[(int)LocomotionParts.All + 1];
        for (var i = 0; i < masks.Length; i++)
            masks[i] = BuildMask((LocomotionParts)i);
        return masks;
    }

    private static ulong BuildMask(LocomotionParts parts)
    {
        var mask = 0UL;
        void Add(params HumanoidBone[] bones)
        {
            foreach (var bone in bones)
                mask |= 1UL << (int)bone;
        }

        if ((parts & LocomotionParts.Pelvis) != 0)
            Add(HumanoidBone.Hips);
        if ((parts & LocomotionParts.Legs) != 0)
            Add(HumanoidBone.LeftUpperLeg, HumanoidBone.LeftLowerLeg, HumanoidBone.LeftFoot, HumanoidBone.LeftToes,
                HumanoidBone.RightUpperLeg, HumanoidBone.RightLowerLeg, HumanoidBone.RightFoot, HumanoidBone.RightToes);
        if ((parts & LocomotionParts.Spine) != 0)
            Add(HumanoidBone.Spine, HumanoidBone.Chest, HumanoidBone.UpperChest);
        if ((parts & LocomotionParts.Head) != 0)
            Add(HumanoidBone.Neck, HumanoidBone.Head);
        if ((parts & LocomotionParts.Arms) != 0)
            Add(HumanoidBone.LeftShoulder, HumanoidBone.LeftUpperArm, HumanoidBone.LeftLowerArm, HumanoidBone.LeftHand,
                HumanoidBone.RightShoulder, HumanoidBone.RightUpperArm, HumanoidBone.RightLowerArm, HumanoidBone.RightHand);
        return mask;
    }

    // ── Driving the body ─────────────────────────────────────────────────

    protected override void OnPhysicsProcess(float delta)
    {
        if (!_ready || !Enabled || !DriveBody || _character is not { } body || _active is not { } style || delta <= 0f)
            return;
        if (Tree is { EditMode: true } && !IsSimulated)
            return;
        if (_down != Down.Standing)
        {
            Lie(body, delta);
            return;
        }

        var position = body.GlobalPosition;
        var direction = _direction;
        var wanted = _speed > 0f ? _speed : (_requested ?? style).DefaultSpeed;
        if (_moveTarget is { } target)
        {
            var to = Flat3(target - position);
            var distance = to.Length();
            if (distance <= _stopDistance)
            {
                _moveTarget = null;
                _direction = Vector3.Zero;
                direction = Vector3.Zero;
                Arrived?.Invoke();
            }
            else
            {
                direction = to / distance;
                wanted = MathF.Min(wanted, MathF.Sqrt(2f * style.Deceleration * MathF.Max(distance - _stopDistance * 0.5f, 0f)));
            }
        }

        // The body climbs what the gait climbs (CharacterBody3D.MaxStepHeight); a step too high ahead: stop before it, and
        // say so once stopped.
        body.MaxStepHeight = style.StepHeight * (_legLength / GaitStyle.ReferenceLegLength);
        var ahead = direction != Vector3.Zero && wanted > 0f ? StepTooHigh(body, direction, style) : float.PositiveInfinity;
        var steep = direction != Vector3.Zero && wanted > 0f ? SteepSpeed(body, direction, style) : float.PositiveInfinity;
        _steep = float.IsFinite(steep) || (MatchLegs && (_core.Current.StrikeShift != 0f || _lengthAsymmetry != 0f) && direction != Vector3.Zero &&
                                           (EdgeAhead(body, direction) || (LegsStrength > 1f && EdgeAhead(body, direction, 1.7f))));
        wanted = MathF.Min(wanted, steep);
        if (float.IsFinite(ahead))
            wanted = MathF.Min(wanted, MathF.Sqrt(2f * style.Deceleration * MathF.Max(ahead - BlockedGap * _legLength, 0f)));

        // The commanded velocity, not the body's: MoveAndSlide clips that against slopes and steps.
        var velocity = body.Velocity;
        var horizontal = _drive;
        var speed = horizontal.Length();
        var facing = Facing();
        var turnRate = style.TurnRate * Rad;

        if (direction != Vector3.Zero)
        {
            var heading = speed > 0.05f ? horizontal / speed : facing;
            // From a standstill facing away, turn on the spot first.
            if (speed < 0.3f && Vector3.Dot(facing, direction) < 0.5f)
            {
                wanted = 0f;
                heading = facing;
            }

            heading = TurnTowards(heading, direction, turnRate * delta);
            var rate = wanted > speed ? style.Acceleration : style.Deceleration;
            speed = MoveTowards(speed, wanted, rate * delta);
            horizontal = heading * speed;
        }
        else
        {
            var slower = MoveTowards(speed, 0f, style.Deceleration * delta);
            horizontal = speed > 1e-5f ? horizontal * (slower / speed) : Vector3.Zero;
            speed = slower;
        }

        _drive = horizontal;
        Settle(position, delta);
        body.Velocity = new Vector3(horizontal.X + _push.X, velocity.Y, horizontal.Z + _push.Z);
        if (!float.IsFinite(ahead))
            _blocked = false;
        else if (!_blocked && speed < 0.05f)
        {
            _blocked = true;
            Blocked?.Invoke();
        }

        // A new TurnTo: the foot on the turn's side steps first; from 135° on, it is a half turn in two pivot steps.
        if (_turnTo is { } turnGoal && !_turnStarted)
        {
            _turnStarted = true;
            var angle = SignedAngle(facing, turnGoal);
            _turnLead = angle > 0f ? (int)Foot.Left : (int)Foot.Right;
            _pivotTurn = MathF.Abs(angle) >= HalfTurn && speed < 0.3f;
            _pivotSteps = 0;
        }

        // Face the travel; standing, face TurnTo (or the direction about to be walked) in steps the feet can follow.
        Vector3? face = speed > 0.05f ? horizontal / speed : _turnTo ?? (direction != Vector3.Zero ? direction : null);
        if (face is { } wantFace)
        {
            var inPlace = speed < 0.3f;
            var rate = !inPlace ? turnRate
                : _pivotTurn ? PivotStepAngle / PivotStepDuration()
                : style.TurnStepAngle * Rad / (2f * StepDuration());
            var angle = SignedAngle(facing, wantFace);
            var turn = Math.Clamp(angle, -rate * delta, rate * delta);
            if (MathF.Abs(turn) > 1e-6f)
                body.Rotation = Quaternion.Normalize(Quaternion.CreateFromAxisAngle(Vector3.UnitY, turn) * body.Rotation);
            if (_turnTo is not null && MathF.Abs(angle - turn) < 0.2f * Rad)
            {
                _turnTo = null;
                _turnLead = -1;
            }
        }
    }

    /// <summary>How far from a step too high the body stops (leg lengths, from its centre).</summary>
    private const float BlockedGap = 0.45f;

    // On stairs or a steep ramp people take shorter steps, a tread or two each: the speed at which a step rises no more
    // than 60 % of the style's step height, from the grade over a leg length or so ahead and behind (no limit on gentle ground).
    private float SteepSpeed(CharacterBody3D body, Vector3 direction, GaitStyle style)
    {
        var travel = Flat(direction);
        var here = body.GlobalPosition;
        var floor = GroundY(here, here.Y);
        if (!float.IsFinite(floor))
            return float.PositiveInfinity;
        var grade = 0f;
        // Behind too: on a landing at the top the trailing foot is still on the stairs.
        for (var i = -1; i <= 2; i++)
        {
            if (i == 0)
                continue;
            var distance = 0.6f * MathF.Abs(i) * _legLength;
            var ground = GroundY(here + travel * (i * 0.6f * _legLength), floor);
            if (float.IsFinite(ground))
                grade = MathF.Max(grade, MathF.Abs(ground - floor) / distance);
        }

        // A planted foot on another level than the body (the last tread, leaving stairs) counts as steep for the leash.
        var split = false;
        for (var s = 0; s < 2; s++)
            split |= _feet[s].Planted && MathF.Abs(_feet[s].Position.Y - floor) > 0.05f;
        if (grade < 0.2f && !split)
            return float.PositiveInfinity;
        // At the style's own cadence (the cadence at the capped speed would cap it again, lower).
        var speed = float.PositiveInfinity;
        if (grade >= 0.2f)
            speed = 0.6f * style.StepHeight * (_legLength / GaitStyle.ReferenceLegLength) / grade *
                2f * MathF.Max(style.Evaluate(style.DefaultSpeed, _legLength).Cadence, 0.5f);

        // A leash: steps one tread at a time can fall behind the body, which then slows until the front planted foot
        // is no more than 0.55 of a leg behind it (stopped at 0.85), and the back one 0.5 (stopped at 0.72, before the
        // hip overextends or the leg is out of reach and its foot would drag).
        float front = float.NegativeInfinity, back = float.PositiveInfinity;
        for (var s = 0; s < 2; s++)
            if (_feet[s].Planted)
            {
                var lead = Vector3.Dot(Flat3(_feet[s].Position - here), travel);
                (front, back) = (MathF.Max(front, lead), MathF.Min(back, lead));
            }

        if (float.IsFinite(front))
        {
            var leash = MathF.Min((0.85f * _legLength + front) / (0.3f * _legLength), (0.72f * _legLength + back) / (0.22f * _legLength));
            speed = MathF.Min(speed, style.DefaultSpeed * Math.Clamp(leash, 0f, 1f));
        }

        return speed;
    }

    // A step's edge within two leg lengths ahead (the top of stairs, a kerb): the ground there is off the line through the
    // ground here and half as far. Seen early enough for uneven steps to even out before the feet reach it (further, by
    // reach, for steps a strength over 1 made more uneven).
    private bool EdgeAhead(CharacterBody3D body, Vector3 direction, float reach = 1f)
    {
        var travel = Flat(direction) * reach;
        var here = body.GlobalPosition;
        var floor = GroundY(here, here.Y);
        var mid = GroundY(here + travel * (0.9f * _legLength), floor);
        var far = GroundY(here + travel * (1.8f * _legLength), floor);
        return float.IsFinite(floor) && float.IsFinite(mid) && float.IsFinite(far) && MathF.Abs(far - floor - 2f * (mid - floor)) > 0.08f * _legLength;
    }

    // The distance to a step higher than the style climbs, ahead along the travel within stopping distance, or infinity:
    // a ray just over the step height hits it, and one at chest height does not (that is a wall, the body's own business).
    private float StepTooHigh(CharacterBody3D body, Vector3 direction, GaitStyle style)
    {
        if (GetWorld3D() is not { DirectSpaceState: { } space })
            return float.PositiveInfinity;
        var scale = _legLength / GaitStyle.ReferenceLegLength;
        var speed = _drive.Length();
        var reach = speed * speed / (2f * style.Deceleration) + (BlockedGap + 0.5f) * _legLength;
        var travel = Flat(direction);
        var low = body.GlobalPosition + Vector3.UnitY * (style.StepHeight * scale + 0.03f);
        var mask = body.CollisionMask;
        if (!space.RayCast(low, low + travel * reach, out var hit, mask, body) || MathF.Abs(hit.Normal.Y) > 0.5f)
            return float.PositiveInfinity;
        var chest = body.GlobalPosition + Vector3.UnitY * (1.4f * _legLength);
        if (space.RayCast(chest, chest + travel * (reach + 0.1f * _legLength), out _, mask, body))
            return float.PositiveInfinity;
        return Vector3.Dot(hit.Position - body.GlobalPosition, travel);
    }

    // A shove's push decays as the planted feet catch it (its capture point on their support), and carries on while it is
    // outside it: the feet then step there (RestSpot and the landings aim at the capture point).
    private void Settle(Vector3 position, float delta)
    {
        if (_push == Vector3.Zero)
            return;
        var omega = Balance.Omega(_legLength);
        var capture = Balance.CaptureOffset(_push, omega);
        var outside = Outside(position + capture);
        // Walking, the body is itself off its support between steps: what counts is how far the push takes it further.
        var supported = outside <= Outside(position) + 0.02f;
        // The leg on the side the push goes to takes it: injured, it braces less, so the push fades slower and a smaller
        // one falls.
        var hurt = GetInjury(Vector3.Dot(_push, Left(Facing())) >= 0f ? Foot.Left : Foot.Right);
        _push = Balance.Settle(_push, omega * (supported ? 1f - InjuredBrace * hurt : 1f), supported, delta);
        if (_push.LengthSquared() < 1e-4f)
            _push = Vector3.Zero;
        _capture = Balance.CaptureOffset(_push, omega);
        _staggering = !supported && _capture.Length() > StaggerOffset;
        // No step reaches a capture point this far from the body, whichever foot is down: with a ragdoll, it falls.
        if (_capture.Length() > FallReach * _legLength * (1f - InjuredFall * hurt) && _simulator is not null)
            Fall();
    }

    /// <summary>How fast the feet's aim follows the capture point (m/s).</summary>
    private const float CaptureRate = 3f;

    /// <summary>How much slower a push fades towards a fully injured leg (share of ω).</summary>
    private const float InjuredBrace = 0.6f;

    /// <summary>The capture offset (leg lengths from the body) past which a step cannot catch the push.</summary>
    private const float FallReach = 0.9f;

    /// <summary>How much nearer the feet a fully injured leg falls (share of the leg's length).</summary>
    private const float InjuredFall = 0.5f;

    // Every body simulates, its drives and holds fade out, and the push goes to the bodies by their height (the feet keep
    // their footing, the upper body goes over).
    private void Fall()
    {
        var simulator = _simulator!;
        if (_reactionLeft < 0f)
            (_driveStrength, _holdStrength) = (simulator.DriveStrength, simulator.HoldStrength);
        _reactionLeft = -1f;
        simulator.PhysicalBonesStartSimulation();
        var feet = _body!.GlobalPosition.Y;
        foreach (var bone in simulator.PhysicalBones)
            bone.LinearVelocity += _push * Math.Clamp((bone.GlobalPosition.Y - feet) / _legLength, 0f, 1.5f);
        _push = _capture = _captureShown = _drive = Vector3.Zero;
        _staggering = false;
        _sway = _swayRate = Vector2.Zero;
        (_down, _downTime, _restTime) = (Down.Fallen, 0f, 0f);
        Fallen?.Invoke();
    }

    /// <summary>Seconds the drives and holds take to fade out in a fall.</summary>
    private const float FallFade = 0.3f;

    /// <summary>A ragdoll lies at least this long (s), and still (every body under <see cref="RestSpeed"/> m/s) for <see cref="RestFor"/>.</summary>
    private const float LieTime = 1f;

    private const float RestSpeed = 0.2f;
    private const float RestFor = 0.4f;

    /// <summary>A ragdoll still moving gets up after this long (s) anyway.</summary>
    private const float MaxLie = 4f;

    // Down: the body stands still. Fallen, the drives fade and the ragdoll comes to rest; then the body moves under its
    // hips, facing the way it will stand, while the bodies still simulate (so the pose the rig shows stays where it lies).
    private void Lie(CharacterBody3D body, float delta)
    {
        body.Velocity = new Vector3(0f, body.Velocity.Y, 0f);
        if (_down == Down.Fallen && _simulator is { PhysicalBones.Length: > 0 } simulator)
        {
            _downTime += delta;
            var fade = MathF.Max(0f, 1f - _downTime / FallFade);
            simulator.DriveStrength = _driveStrength * fade;
            simulator.HoldStrength = _holdStrength * fade;
            // The pelvis at rest is the body at rest (hands and feet of a limp ragdoll keep twitching).
            var still = simulator.PhysicalBones[0].LinearVelocity.LengthSquared() < RestSpeed * RestSpeed;
            _restTime = still ? _restTime + delta : 0f;
            if (_downTime >= LieTime && (_restTime >= RestFor || _downTime >= MaxLie))
                Align(body);
        }
    }

    private void Align(CharacterBody3D body)
    {
        var rig = _rig!;
        var space = rig.SpaceTransform;
        Vector3 At(HumanoidBone bone) => space.TransformPoint(rig.GetJointGlobalPose(rig.GetRigBone(bone)).Origin);
        var hips = At(HumanoidBone.Hips);
        var head = At(rig.GetRigBone(HumanoidBone.Head) >= 0 ? HumanoidBone.Head : HumanoidBone.Spine);
        var chest = rig.GetRigBone(HumanoidBone.Chest) >= 0 ? HumanoidBone.Chest : HumanoidBone.Spine;
        _faceDown = (space.Basis * rig.CurrentDirection(chest, Vector3.UnitZ)).Y < 0f;
        // Face down it stands facing where its head lay; face up, sitting up, it faces its feet.
        var facing = Flat(_faceDown ? head - hips : hips - head);
        var (ground, _) = Probe(hips);
        // The bodies are nodes under the character body and move with it: keep where they lie.
        var bones = _simulator!.PhysicalBones;
        if (_lying.Length != bones.Length)
            _lying = new Transform3D[bones.Length];
        for (var i = 0; i < bones.Length; i++)
            _lying[i] = bones[i].GlobalTransform;
        _putBack = false;
        _alignedAt = new Vector3(hips.X, ground.Y, hips.Z);
        body.GlobalPosition = _alignedAt;
        body.Rotation = Quaternion.Normalize(Quaternion.CreateFromAxisAngle(Vector3.UnitY, SignedAngle(Facing(), facing)) * body.Rotation);
        body.Velocity = Vector3.Zero;
        (_down, _downTime) = (Down.Aligning, 0f);
    }

    private float Outside(Vector3 point) =>
        Balance.Outside(point, _feet[0].Position, _feet[0].Planted, _feet[1].Position, _feet[1].Planted, Balance.FootRadius, out _);

    // ── Each frame ───────────────────────────────────────────────────────

    protected override void OnEnterTree()
    {
        base.OnEnterTree();
        LocomotionCrowd.Of(Tree!).Add(this);
    }

    protected override void OnExitTree()
    {
        Tree?.LocomotionCrowd?.Remove(this);
        base.OnExitTree();
    }

    protected override void OnProcess(in GameTime gameTime)
    {
        if (InCrowd && Tree is { } tree)
        {
            LocomotionCrowd.Of(tree).Process(gameTime.DeltaTime);
            return;
        }

        if (!Prepare(gameTime.DeltaTime))
            return;
        ReadForFeet();
        StepFeet();
        if (!FinishFeet())
            return;
        BuildPose(_frameDelta);
        Show(_rig!, _frameDelta);
    }

    /// <summary>The walker updates with the tree's crowd (<see cref="UseJobs"/>).</summary>
    internal bool InCrowd => UseJobs && _simulator is null && Tree is { EditMode: false };

    // A frame is Prepare, ReadForFeet, StepFeet, FinishFeet, then the pose (BuildPose, Show). Only StepFeet and the pose may run on a worker.

    // The frame up to the feet: the body's motion and the style (signals fire here). False when nothing more happens this frame.
    internal bool Prepare(float delta)
    {
        if (!_ready || !Enabled || _body is null || _active is null)
            return false;
        if (Tree is { EditMode: true } && !IsSimulated)
            return false;
        if (!_initialised)
        {
            Initialise();
            return false;
        }

        if (delta <= 0f)
            return false;
        // Down or getting up: on the main thread, written there (a walker with a simulator is not in a crowd anyway).
        if (_down != Down.Standing)
        {
            GetUp(delta);
            return false;
        }

        ChooseDetail();
        // Far: every second frame, with the time of both.
        if (_detail == LocomotionDetail.Far && ((long)(Tree?.ProcessFrames ?? 0) & 1) != _parity)
        {
            _skipped += delta;
            return false;
        }

        delta += _skipped;
        _skipped = 0f;
        EndReaction(delta);
        // A swinging foot's landing moves with the capture point, never at once (a shove mid-swing would snap the leg).
        var towards = _capture - _captureShown;
        var most = CaptureRate * delta;
        _captureShown = towards.LengthSquared() > most * most ? _captureShown + Vector3.Normalize(towards) * most : _capture;
        TrackBody(delta);
        ChooseStyle();
        _frameDelta = delta;
        return true;
    }

    /// <summary>
    /// Works out what <see cref="StepFeet"/> reads of the tree and the physics, so that a worker only reads. Call after every walker's
    /// <see cref="Prepare"/>, whose signals may have moved this one.
    /// </summary>
    internal void ReadForFeet()
    {
        ReadFacing();
        _ = _body!.GlobalPosition;
        GetWorld3D()?.PhysicsSpace?.FlushForQuery();
    }

    /// <summary>Whether the walker's ground probes may run on a worker.</summary>
    internal bool FeetOnWorker => GetWorld3D()?.PhysicsSpace is not { ConcurrentQueries: false };

    /// <summary>After the feet, on the main thread: their signals, then what the pose maths reads. False when there is no pose to build and write.</summary>
    internal bool FinishFeet()
    {
        _facingRead = false; // a handler may turn the body, and ask for things that depend on where it faces
        for (var s = 0; s < 2; s++)
        {
            if (!_landed[s])
                continue;
            _landed[s] = false;
            FootPlanted?.Invoke((Foot)s, _feet[s].Position, _feet[s].Normal);
        }

        if (_stopped)
        {
            _stopped = false;
            Stopped?.Invoke();
        }

        // A handler may have taken the walker out of the tree.
        if (_detail == LocomotionDetail.Off || Tree is null)
            return false;
        Capture();
        return true;
    }

    /// <summary>
    /// Whether a worker may write the rig this frame: a skeleton that no other walker of the frame writes (two walkers with
    /// their own <see cref="WriteMask"/> can share one). Joints that are nodes are written on the main thread. Call after every
    /// walker's <see cref="FinishFeet"/>: signals fire there, and a handler may ask for a clip's pose.
    /// </summary>
    internal bool ClaimSkeleton(ulong frame)
    {
        if (_rig!.JointsRoot is not null || _rig.Skeleton is not { } skeleton || skeleton.WalkerFrame == frame)
            return false;
        skeleton.WalkerFrame = frame;
        skeleton.ExpectWrite();
        return true;
    }

    /// <summary>On a worker, for a walker with <see cref="ClaimSkeleton"/>: the rig's write and its bones' matrices.</summary>
    internal void ShowOnWorker(float delta)
    {
        Show(_rig!, delta);
        _rig!.Skeleton.SolveGlobals();
    }

    // What the pose maths reads of the nodes, read here on the main thread.
    private void Capture()
    {
        _space = _rig!.SpaceTransform;
        _facingYaw = FacingYaw();
        _bodyY = _body!.GlobalPosition.Y;
        CaptureMatching();
    }

    // The level of detail from the distance to the viewport's camera (Full while a push lasts). A change blends every written part (legs included:
    // the feet's ground and roll change); turning Off forgets the pose shown, so coming back blends from the rig's.
    private void ChooseDetail()
    {
        var detail = LocomotionDetail.Full;
        // A pushed walker is Full until the push is spent: its catching steps need every frame and the landings re-probed.
        if (_push == Vector3.Zero && Tree is { } tree && GetViewport() is { } viewport && LocomotionCrowd.Of(tree).CameraOf(viewport, out var camera, out var frustum))
        {
            var at = _body!.GlobalPosition;
            var distance = Vector3.Distance(at, camera);
            var reach = _legLength;
            var seen = frustum.Intersects(new Aabb(at - new Vector3(reach, 0f, reach), at + new Vector3(reach, 2.2f * reach, reach)));
            detail = distance < FullDetailDistance ? LocomotionDetail.Full
                : !seen || distance >= FarDetailDistance ? LocomotionDetail.Off
                : distance < ReducedDetailDistance ? LocomotionDetail.Reduced
                : LocomotionDetail.Far;
        }

        if (detail == _detail)
            return;
        if (detail == LocomotionDetail.Off)
        {
            _hasLast = false;
            _watched = 0;
        }
        else if (_detail != LocomotionDetail.Off)
        {
            _blendAll = true;
        }

        _switchPending = true;
        _detail = detail;
    }

    // Aligned, the ragdoll is held again and the node takes the whole pose from what the rig shows into the get-up, fitted
    // to the ground; at its end it stands on both feet and the gait takes over, both through the inertializer.
    private void GetUp(float delta)
    {
        if (_down == Down.Fallen)
            return;
        var rig = _rig!;
        if (_down == Down.Aligning)
        {
            // A character body moves to a set position over the next physics step and renders interpolated: hand over once it
            // shows there, so the pose read from the ragdoll is relative to where the body is.
            _downTime += delta;
            var space = rig.SpaceTransform;
            var shown = space.TransformPoint(rig.GetJointGlobalPose(rig.GetRigBone(HumanoidBone.Hips)).Origin);
            if (Flat3(_body!.GlobalPosition - _alignedAt).LengthSquared() > 1e-4f)
                return;
            if (!_putBack)
            {
                var bones = _simulator!.PhysicalBones;
                for (var i = 0; i < bones.Length && i < _lying.Length; i++)
                    bones[i].Teleport(_lying[i]);
                _putBack = true;
                return;
            }

            if (Flat3(shown - _alignedAt).LengthSquared() > 0.01f && _downTime < 0.5f)
                return;
            _simulator!.PhysicalBonesStopSimulation();
            (_simulator.DriveStrength, _simulator.HoldStrength) = (_driveStrength, _holdStrength);
            (_down, _downTime) = (Down.GettingUp, 0f);
            _groundFit = float.NaN;
            _takeOver = _mask;
            _switchPending = true;
        }

        _downTime += delta;
        var length = GetUpMotion.Length(_faceDown);
        if (_downTime >= length)
        {
            Stand(delta);
            return;
        }

        GetUpMotion.Sample(_faceDown, _downTime, _pose);
        // The hips as high as puts the lowest part on the ground (not on the switch's frame: the rig still shows the
        // ragdoll the inertializer starts from).
        if (!_switchPending)
        {
            _pose.Hips = _pose.Hips with { Offset = new Vector3(0f, float.IsNaN(_groundFit) ? 0f : _groundFit, 0f) };
            rig.ApplyPose(_pose, _mask, 1f);
            var lift = LowestAboveGround();
            _groundFit = (float.IsNaN(_groundFit) ? 0f : _groundFit) - lift;
        }

        _pose.Hips = _pose.Hips with { Offset = new Vector3(0f, float.IsNaN(_groundFit) ? -0.8f * _restHips.Y : _groundFit, 0f) };
        Show(rig, delta);
    }

    // How far the lowest part of the body (a foot's sole, a knee, a hand, the torso's surface) is above the ground (m).
    private float LowestAboveGround()
    {
        var rig = _rig!;
        var space = rig.SpaceTransform;
        var ground = _body!.GlobalPosition.Y;
        var lowest = float.MaxValue;
        foreach (var (bone, radius) in GroundParts)
            if (rig.GetRigBone(bone) is var index and >= 0)
            {
                var r = bone is HumanoidBone.LeftFoot or HumanoidBone.RightFoot ? _ankleHeight[bone == HumanoidBone.LeftFoot ? 0 : 1] : radius;
                lowest = MathF.Min(lowest, space.TransformPoint(rig.GetJointGlobalPose(index).Origin).Y - r);
            }

        return lowest == float.MaxValue ? 0f : lowest - ground;
    }

    private static readonly (HumanoidBone Bone, float Radius)[] GroundParts =
    [
        (HumanoidBone.LeftFoot, 0f), (HumanoidBone.RightFoot, 0f), (HumanoidBone.LeftToes, 0.02f), (HumanoidBone.RightToes, 0.02f),
        (HumanoidBone.LeftLowerLeg, 0.06f), (HumanoidBone.RightLowerLeg, 0.06f), (HumanoidBone.LeftHand, 0.03f),
        (HumanoidBone.RightHand, 0.03f), (HumanoidBone.Hips, 0.1f), (HumanoidBone.Chest, 0.12f), (HumanoidBone.Head, 0.1f),
    ];

    // Standing again: both feet planted at their rest spots, the gait from its standing pose.
    private void Stand(float delta)
    {
        _down = Down.Standing;
        _lastPosition = _body!.GlobalPosition;
        _velocity = _acceleration = Vector3.Zero;
        _cycling = false;
        _cycleWeight = 0f;
        _hipsSet = false;
        PlantFeet();
        _takeOver = _mask;
        _switchPending = true;
        WritePose(delta);
        GotUp?.Invoke();
    }

    // After ReactionTime the simulated upper body is held again, and the node takes it back from the pose it shows.
    private void EndReaction(float delta)
    {
        if (_reactionLeft < 0f)
            return;
        _reactionLeft -= delta;
        if (_reactionLeft > 0f)
            return;
        _reactionLeft = -1f;
        _simulator?.PhysicalBonesStopSimulation();
        _takeOver |= ReactionMask & _mask;
        _switchPending = true;
    }

    private void Initialise()
    {
        _initialised = true;
        _lastPosition = _body!.GlobalPosition;
        PlantFeet();
        WritePose(0f);
    }

    private void PlantFeet()
    {
        _lastBodyY = _lastPosition.Y;
        _heading = FacingYaw();
        var p = _active!.Evaluate(0f, _legLength);
        for (var s = 0; s < 2; s++)
        {
            var (spot, normal) = RestSpot(s, p.TrackWidth);
            // A whole new state: after a fall a foot can still hold the swing it was in.
            var yaw = _heading + ToeOut(s, p.ToeOut);
            _feet[s] = new FootState
            {
                Planted = true,
                Position = spot,
                Normal = normal,
                Yaw = yaw,
                From = spot,
                FromYaw = yaw,
                Target = spot,
                TargetNormal = normal,
                TargetYaw = yaw,
            };
        }

        _pitchSet = false;
        ResetMatching();

        _core.Reset();
        _sample = _core.Step(p, 0f, default, HurtLeg);
    }

    private void TrackBody(float delta)
    {
        var position = _body!.GlobalPosition;
        var moved = Flat3(position - _lastPosition);
        _lastPosition = position;
        if (moved.Length() > 2f)
            moved = Vector3.Zero; // a teleport
        // The gait follows the body's own motion, not a shove's (the capture point's steps take the push): while pushed it
        // follows the drive (the rendered pose lags the physics step, so the push cannot be taken out of what it shows).
        var raw = _push != Vector3.Zero && DriveBody && _character is not null ? _drive : moved / delta;
        var previous = _velocity;
        _velocity = Vector3.Lerp(_velocity, raw, Blend(delta, 0.05f));
        _acceleration = Vector3.Lerp(_acceleration, (_velocity - previous) / delta, Blend(delta, 0.1f));
        var speed = _velocity.Length();
        if (speed > 0.2f)
        {
            var heading = YawOf(_velocity);
            var turned = WrapAngle(heading - _heading);
            _heading = heading;
            _yawRate += (turned / delta - _yawRate) * Blend(delta, 0.08f);
        }
        else
        {
            _heading = FacingYaw();
            _yawRate += (0f - _yawRate) * Blend(delta, 0.08f);
        }
    }

    private void ChooseStyle()
    {
        if (!AutoGait || _requested is not { } requested)
            return;
        var speed = CurrentSpeed;
        var active = _active!;
        if (!ReferenceEquals(active, requested))
        {
            // Back to the requested style once well inside its range.
            if ((speed < requested.MaxSpeed - 0.1f && speed > requested.MinSpeed + 0.1f) || !Holds(active, speed, 0.1f))
                SetActive(Holds(requested, speed, 0.1f) ? requested : PickFor(requested, speed) ?? requested);
            return;
        }

        if (speed > requested.MaxSpeed + 0.05f || speed < requested.MinSpeed - 0.05f)
            SetActive(PickFor(requested, speed) ?? requested);
    }

    // A style whose range holds the speed, faster than the requested one when above it, slower when below.
    private GaitStyle? PickFor(GaitStyle requested, float speed)
    {
        var faster = speed > requested.MaxSpeed;
        foreach (var style in Styles)
            if (Fits(style))
                return style;
        foreach (var style in _builtIns)
            if (Fits(style))
                return style;
        return null;

        bool Fits(GaitStyle? style) => style is not null && !ReferenceEquals(style, requested) && style.Asymmetry <= 0f &&
                                       Holds(style, speed, 0f) &&
                                       (faster ? style.MinSpeed >= requested.MaxSpeed - 0.01f : style.MaxSpeed <= requested.MinSpeed + 0.01f);
    }

    private static bool Holds(GaitStyle style, float speed, float margin) =>
        speed >= style.MinSpeed - margin && speed <= style.MaxSpeed + margin;

    // ── Feet ─────────────────────────────────────────────────────────────

    /// <summary>The gait's clock, the feet and their ground probes, after <see cref="ReadForFeet"/>; on any thread.</summary>
    internal void StepFeet()
    {
        var delta = _frameDelta;
        var style = _active!;
        var speed = CurrentSpeed;
        var travel = speed > 1e-3f ? _velocity / speed : Facing();
        var incline = Incline(travel);
        var target = style.Evaluate(speed, _legLength, incline);
        var motion = new GaitMotion(speed, Vector3.Dot(_acceleration, travel), _yawRate);
        // A matched clip's uneven steps (a limp) time the node's own clock (G1g.4g); the core eases it between clips. Not
        // on stairs: their steps are a tread each, fitted for even timing.
        // shortcut: stairs are known from the body's drive only, a walker following another body keeps uneven steps on them; upgrade when one needs it.
        // The step lengths likewise (a shorter step on one side); both scaled by MatchLegsStrength (G1g.4h).
        var lengthAsymmetry = 0f;
        if (LegsFromClip && !_steep)
        {
            var strength = LegsStrength * _matchWeight;
            // More uneven than the clip, the leg with the longer stance still swings no faster than MaxSwingSpeed (its
            // swing covers a stride in what is left of the cycle; faster, its hip spins to make the landing): a fast walk's
            // steps stay as uneven as the clip's.
            var clip = Database!.StepAsymmetry((int)_matchCursor) * _matchWeight;
            var most = MathF.Max(MathF.Abs(clip), Math.Clamp(1f - target.DutyFactor - speed / MaxSwingSpeed, 0f, MaxStrikeShift));
            target.StrikeShift = Math.Clamp(clip * LegsStrength, -most, most);
            lengthAsymmetry = Math.Clamp(Database.StepLengthAsymmetry((int)_matchCursor) * strength, -0.8f, 0.8f);
        }

        _lengthAsymmetry = MoveTowards(_lengthAsymmetry, lengthAsymmetry, MathF.Max(delta, 0f));

        if (!_cycling && speed > StartSpeed)
            StartCycle(target, travel);
        else if (_cycling && speed < StopSpeed)
        {
            _cycling = false;
            _switchPending = true;
        }

        KeepInReach();
        if (_cycling)
        {
            _sample = _core.Step(target, delta, motion, HurtLeg);
            _cycleWeight = MathF.Min(1f, _cycleWeight + delta / GaitCore.BlendTime);
            var fromClip = LegsFromClip;
            for (var s = 0; s < 2; s++)
                CycleFoot(s, _sample.Of((Foot)s), delta, fromClip);
        }
        else
        {
            // Standing: the clock blends to the standing parameters; the feet step to their rest spots one at a time.
            _sample = _core.Step(target, delta, motion, HurtLeg);
            _cycleWeight = MathF.Max(0f, _cycleWeight - delta / GaitCore.BlendTime);
            StandingFeet(delta);
        }
    }

    // A planted foot the leg can no longer reach (a shove, a body that jumps to speed) is dragged after the hip, so the
    // leg never pulls away from it. shortcut: drags instead of a catch-up step; G1g.3's stagger replaces it.
    private void KeepInReach()
    {
        var facing = Facing();
        var facingYaw = FacingYaw();
        var left = Left(facing);
        var body = _body!.GlobalPosition;
        for (var s = 0; s < 2; s++)
        {
            ref var foot = ref _feet[s];
            if (!foot.Planted)
                continue;
            var hip = body + left * ((s == 0 ? 0.5f : -0.5f) * _core.Current.TrackWidth);
            var away = Flat3(foot.Position - hip);
            var limit = (_upperLength[s] + _lowerLength[s]) * 0.9f;
            var distance = away.Length();
            if (distance > limit)
                foot.Position -= away * ((distance - limit) / distance);

            // Stepping, a planted foot pivots on its ball as the body turns past it, so the leg never twists past
            // MaxPlantedTwist; in a half turn the standing foot pivots with the body (other standing turns step instead).
            if (!_cycling && !_pivotTurn)
                continue;
            var twist = _pivotTurn && !_cycling ? PivotTwist : MaxPlantedTwist;
            var want = facingYaw + ToeOut(s, _core.Current.ToeOut);
            var off = WrapAngle(foot.Yaw - want);
            if (MathF.Abs(off) > twist)
            {
                var yaw = want + MathF.CopySign(twist, off);
                var ball = foot.Position + new Vector3(MathF.Sin(foot.Yaw), 0f, MathF.Cos(foot.Yaw)) * _toeReach[s];
                foot.Position = ball + Vector3.Transform(foot.Position - ball, Quaternion.CreateFromAxisAngle(Vector3.UnitY, WrapAngle(yaw - foot.Yaw)));
                foot.Yaw = yaw;
            }
        }
    }

    /// <summary>The most a planted foot's yaw stays away from the facing (radians) before it pivots on its ball.</summary>
    private const float MaxPlantedTwist = 30f * Rad;

    /// <summary>A run's landing ahead of the body, as a share of the walk's (half the stance's travel).</summary>
    private const float RunLanding = 0.8f;

    /// <summary>A TurnTo this far or more (radians) is a half turn: two pivot steps.</summary>
    private const float HalfTurn = 135f * Rad;

    /// <summary>A half turn's step (radians): each of its two steps turns the body this far.</summary>
    private const float PivotStepAngle = 90f * Rad;

    /// <summary>How far a pivoting foot lags the body (radians).</summary>
    private const float PivotTwist = 10f * Rad;

    /// <summary>A stagger step's duration, as a share of a standing step's.</summary>
    private const float StaggerStep = 0.6f;

    private float PivotStepDuration() => 2.2f * StepDuration(); // the body turns under the checks' 180°/s

    private void StartCycle(in GaitParameters target, Vector3 travel)
    {
        _cycling = true;
        _moved = true;
        _switchPending = true; // the clock jumps to the first step's phase
        // The first foot to step: one already swinging; else the one away from the direction of travel, or the one further back.
        int first;
        if (!_feet[0].Planted)
            first = 0;
        else if (!_feet[1].Planted)
            first = 1;
        else
        {
            var side = Vector3.Dot(travel, Left(Facing()));
            if (MathF.Abs(side) > 0.2f)
                first = side > 0f ? 1 : 0;
            else
            {
                var behind = Vector3.Dot(_feet[0].Position - _feet[1].Position, travel);
                first = behind < -0.01f ? 0 : 1;
            }
        }

        // The left foot lifts at phase = duty, the right at duty − 0.5 (no limp: the strikes are half a cycle apart). The
        // clock starts 40 % into the first foot's swing, so the standing foot lifts before the body leaves it behind; the
        // swing itself still starts from the ground (its progress catches up).
        var duty = target.DutyFactor;
        _core.Current = target;
        _core.Reset((first == 0 ? duty : duty - 0.5f) + 0.4f * (1f - duty));
    }

    private void CycleFoot(int s, in FootTiming timing, float delta, bool fromClip = false)
    {
        ref var foot = ref _feet[s];
        var p = _core.Current;
        if (foot.Planted && !timing.InStance)
            Lift(ref foot);
        if (foot.Planted)
            return;

        // The swing never jumps: its progress follows the clock's, forward only and at most 2.5× its pace, so a change of
        // duty factor (walk to run) or a late lift-off finishes the swing instead of snapping the foot.
        var swingTime = MathF.Max(timing.SwingTime, 0.05f);
        var wanted = timing.InStance ? 1f : timing.SwingProgress;
        foot.Progress = MathF.Min(MathF.Max(foot.Progress, MathF.Min(wanted, foot.Progress + 2.5f * delta / swingTime)), 1f);
        if (foot.Progress >= 1f)
        {
            Land(s, ref foot);
            return;
        }

        // Re-aim the landing every frame on the body's arc, probed (below Full detail, only at lift-off).
        if (!timing.InStance && (_detail == LocomotionDetail.Full || !foot.Aimed))
        {
            foot.Aimed = true;
            var timeToLand = (1f - foot.Progress) * swingTime;
            var meanStance = p.Cadence > 1e-5f ? p.DutyFactor / p.Cadence : 0f;
            // A run lands nearer under the body (a heel far ahead is out of the leg's reach at flight height, and the
            // pelvis would drop to it at touch-down); the walk under the hips at mid-stance.
            meanStance *= RunLanding + (1f - RunLanding) * Math.Clamp((p.DutyFactor - 0.4f) / 0.15f, 0f, 1f);
            var lateral = (s == 0 ? 0.5f : -0.5f) * p.TrackWidth;
            var landing = GaitCore.PredictLanding(_body!.GlobalPosition, _velocity, _yawRate, timeToLand, meanStance, lateral, Facing()) + _captureShown;
            // A clip's uneven step lengths: the uneven strikes already make the steps 2·StrikeShift uneven; the rest comes
            // from landing the right foot further ahead and the left as much further back (or the other way).
            if (_lengthAsymmetry != 0f && p.Cadence > 1e-5f)
            {
                var speed = CurrentSpeed;
                var stride = speed / p.Cadence;
                // The longer step stays within MaxStep of the leg, or the standing foot is dragged after the hip.
                var reach = MathF.Max(2f * MaxStep * _legLength / MathF.Max(stride, 1e-3f) - 1f, MathF.Abs(2f * p.StrikeShift));
                var ahead = (Math.Clamp(_lengthAsymmetry, -reach, reach) - 2f * p.StrikeShift) * 0.25f * stride;
                var most = MaxStepOffset * _legLength;
                landing += (speed > 1e-3f ? Flat3(_velocity) / speed : Facing()) * (Math.Clamp(ahead, -most, most) * (s == 1 ? 1f : -1f));
            }

            (foot.Target, foot.TargetNormal) = Probe(landing);
            // Along the travel, but never more than MaxPlantedTwist from where the body will face (backwards or sideways
            // the feet stay with the body).
            var facingThen = FacingYaw() + _yawRate * timeToLand;
            var along = _heading + _yawRate * timeToLand;
            foot.TargetYaw = facingThen + Math.Clamp(WrapAngle(along - facingThen), -MaxPlantedTwist, MaxPlantedTwist) + ToeOut(s, p.ToeOut);
            FitTread(s, ref foot);
            KeepWithinAStep(s, ref foot);
        }

        // A step up or down keeps the gait's swing over the edge (the clip's was over flat ground).
        fromClip = fromClip && MathF.Abs(foot.Target.Y - foot.From.Y) <= 0.03f && ClipSwing(s, foot.Progress);
        SwingOver(s, ref foot, p.SwingHeight, fromClip ? _clipRaise[s] : -1f);
        if (fromClip)
            foot.Position += _clipSide[s] * MathF.Min(_matchWeight * LegsStrength, 0.2f * _legLength / MathF.Max(_clipSide[s].Length(), 1e-4f));
        KeepToItsSide(s, ref foot, p.TrackWidth);
    }

    // A swing's straight line from lift-off to landing passes inside the body in a sharp turn (behind on the old heading,
    // ahead on the new one), which crosses the legs: mid-swing the foot is kept on its own side of the body.
    private void KeepToItsSide(int s, ref FootState foot, float trackWidth)
    {
        var left = Left(Facing());
        var side = s == 0 ? 1f : -1f;
        var lateral = side * Vector3.Dot(foot.Position - _body!.GlobalPosition, left);
        var least = 0.3f * trackWidth;
        if (lateral < least)
            foot.Position += left * (side * (least - lateral) * Lift(foot.Progress));
    }

    private void StandingFeet(float delta)
    {
        var p = _core.Current;
        var anySwinging = false;
        for (var s = 0; s < 2; s++)
        {
            ref var foot = ref _feet[s];
            if (foot.Planted)
                continue;
            anySwinging = true;
            (foot.Target, foot.TargetNormal) = RestSpot(s, p.TrackWidth);
            var stepLimit = _pivotTurn ? PivotStepAngle + 10f * Rad : _active!.TurnStepAngle * Rad;
            foot.TargetYaw = foot.FromYaw + Math.Clamp(WrapAngle(FacingYaw() + ToeOut(s, p.ToeOut) - foot.FromYaw), -stepLimit, stepLimit);
            if (foot.Duration <= 0f)
                foot.Duration = MathF.Max((1f - foot.Progress) * StepDuration(), 0.1f) / MathF.Max(1f - foot.Progress, 0.05f);
            foot.Progress = MathF.Min(1f, foot.Progress + delta / foot.Duration);
            if (foot.Progress >= 1f)
            {
                Land(s, ref foot);
                continue;
            }

            SwingOver(s, ref foot, _active!.SwingHeight * 0.6f * (_legLength / GaitStyle.ReferenceLegLength));
        }

        if (anySwinging)
            return;

        // Step the foot furthest from its rest spot (alternating on a tie), one at a time.
        var worst = -1;
        var worstError = 0f;
        var facingYaw = FacingYaw();
        var left0 = Left(Facing());
        for (var s = 0; s < 2; s++)
        {
            var (spot, _) = RestSpot(s, p.TrackWidth);
            var offset = Flat3(spot - _feet[s].Position).Length();
            var yaw = MathF.Abs(WrapAngle(facingYaw + ToeOut(s, p.ToeOut) - _feet[s].Yaw));
            var error = MathF.Max(offset / 0.03f, yaw / (12f * Rad));
            // A stagger steps with the foot on the push's side first.
            if (_staggering && Vector3.Dot(_capture, left0) * (s == 0 ? 1f : -1f) > 0f)
                error += 0.5f;
            if (error > 1f && (error > worstError + 0.25f || worst >= 0 && s != _lastStepped && error > worstError - 0.25f))
            {
                worst = s;
                worstError = error;
            }
        }

        // A turn steps with the foot on its side first; a half turn takes two pivot steps, that foot then the other.
        if (_pivotTurn)
        {
            worst = _pivotSteps < 2 ? (_pivotSteps == 0 ? _turnLead : 1 - _turnLead) : -1;
            if (worst < 0)
                _pivotTurn = false;
            else
                _pivotSteps++;
        }
        else if (worst >= 0 && _turnLead >= 0)
        {
            var (spot, _) = RestSpot(_turnLead, p.TrackWidth);
            var leadOff = MathF.Max(Flat3(spot - _feet[_turnLead].Position).Length() / 0.03f,
                MathF.Abs(WrapAngle(facingYaw + ToeOut(_turnLead, p.ToeOut) - _feet[_turnLead].Yaw)) / (12f * Rad));
            if (leadOff > 1f)
                worst = _turnLead;
            _turnLead = -1;
        }

        if (worst >= 0)
        {
            ref var foot = ref _feet[worst];
            Lift(ref foot);
            foot.Duration = _pivotTurn ? PivotStepDuration() : _staggering ? StaggerStep * StepDuration() : StepDuration();
            // No step turns a foot further than the style's step angle (a pivot step's for a half turn).
            var limit = _pivotTurn ? PivotStepAngle + 10f * Rad : _active!.TurnStepAngle * Rad;
            var wantYaw = facingYaw + ToeOut(worst, p.ToeOut);
            foot.TargetYaw = foot.Yaw + Math.Clamp(WrapAngle(wantYaw - foot.Yaw), -limit, limit);
            _lastStepped = worst;
            return;
        }

        if (_moved && CurrentSpeed < 0.05f && _turnTo is null)
        {
            _moved = false;
            _stopped = true;
        }
    }

    private static void Lift(ref FootState foot)
    {
        foot.Planted = false;
        foot.From = foot.Position;
        foot.FromYaw = foot.Yaw;
        foot.Target = foot.Position;
        foot.TargetNormal = foot.Normal;
        foot.TargetYaw = foot.Yaw;
        foot.Progress = 0f;
        foot.Duration = 0f;
        foot.TreadSide = 0;
        foot.Aimed = false;
    }

    // The swing's height over its progress.
    private static float Lift(float progress) => MathF.Sin(MathF.PI * progress);

    private static void Swing(ref FootState foot, float lift)
    {
        var t = foot.Progress;
        var ease = t * t * (3f - 2f * t);
        foot.Position = Vector3.Lerp(foot.From, foot.Target, ease) + Vector3.UnitY * lift;
        foot.Yaw = foot.FromYaw + WrapAngle(foot.TargetYaw - foot.FromYaw) * ease;
        foot.Normal = Vector3.Normalize(Vector3.Lerp(Vector3.UnitY, foot.TargetNormal, ease));
    }

    // A swing to a different height: going up, the foot rises over the first half of the swing and moves over the edge
    // after; going down it moves over first and drops in the last 30 %. Its sole (heel to toe tip, and a little ahead of
    // the toes) never goes below the ground under it, so it never cuts a step's edge.
    private void SwingOver(int s, ref FootState foot, float height, float clipRaise = -1f)
    {
        var t = foot.Progress;
        var lift = Lift(t);
        var raise = height * lift;
        if (clipRaise >= 0f)
        {
            // A strength over 1 exaggerates the clip's swing against the gait's mid-swing only: at lift-off and landing
            // it is the clip's own, or the foot snaps down from the exaggerated height.
            var strength = LegsStrength;
            strength = strength > 1f ? 1f + (strength - 1f) * lift : strength;
            raise = Math.Clamp(raise + (clipRaise - raise) * _matchWeight * strength, 0f, MathF.Max(0.35f * _legLength, raise));
        }
        Swing(ref foot, raise);
        var rise = foot.Target.Y - foot.From.Y;
        if (MathF.Abs(rise) > 0.03f)
        {
            if (rise < 0f)
            {
                // Down: over the edge by 70 % of the swing, then down onto the tread.
                var over = Math.Clamp(t / 0.7f, 0f, 1f);
                var across = Vector3.Lerp(foot.From, foot.Target, over * over * (3f - 2f * over));
                (foot.Position.X, foot.Position.Z) = (across.X, across.Z);
            }

            var share = rise > 0f ? Math.Clamp(t / 0.55f, 0f, 1f) : Math.Clamp((t - 0.7f) / 0.3f, 0f, 1f);
            foot.Position.Y = foot.From.Y + rise * share * share * (3f - 2f * share) + raise;
        }

        var forward = new Vector3(MathF.Sin(foot.Yaw), 0f, MathF.Cos(foot.Yaw));
        // Looking 4 cm past the toe tip in the air, none by touch-down (a foot landing just short of a riser).
        var toe = GroundY(foot.Position + forward * (FootTip * _toeReach[s] + 0.04f * lift), foot.Position.Y);
        var heel = GroundY(foot.Position - forward * (FootHeel * _toeReach[s]), foot.Position.Y);
        // Clear by 3 cm at full lift, plus what the foot's pitch about the ankle (toes down, < 0, from toe-off) drops the
        // toes, whatever the lift: it is 0 by touch-down, where the foot is flat or on its heel.
        var down = MathF.Max(-_pitch[s] / Deg, 0f);
        var drop = _toeReach[s] * MathF.Sin(down) + _toeDrop[s] * (1f - MathF.Cos(down)) + (down > 0f ? 0.005f : 0f);
        var floor = MathF.Max(toe, heel) + 0.03f * lift + drop;
        if (foot.Position.Y < floor)
            foot.Position.Y = floor;
    }

    /// <summary>The foot's toe tip and heel from the contact under the ankle, in ankle-to-ball lengths.</summary>
    private const float FootTip = 1.35f, FootHeel = 0.3f;

    // The ground's height under a point, looking down from a step height above <paramref name="near"/>; −∞ if none.
    private float GroundY(Vector3 at, float near)
    {
        if (_detail >= LocomotionDetail.Far)
            return _rig!.SpaceTransform.Origin.Y;
        var top = near + (_active?.StepHeight ?? 0.35f) * (_legLength / GaitStyle.ReferenceLegLength) + 0.05f;
        var mask = _character?.CollisionMask ?? CollisionLayers.All;
        return GetWorld3D() is { DirectSpaceState: { } space } &&
               space.RayCast(new Vector3(at.X, top, at.Z), new Vector3(at.X, near - _legLength, at.Z), out var hit, mask, _character)
            ? hit.Position.Y
            : float.NegativeInfinity;
    }

    // A landing across a step's edge (heel and toe on different treads) moves along the foot onto one tread: the nearer
    // one, chosen until mid-swing and then kept, so the target does not jump late.
    private void FitTread(int s, ref FootState foot)
    {
        var forward = new Vector3(MathF.Sin(foot.TargetYaw), 0f, MathF.Cos(foot.TargetYaw));
        var tip = FootTip * _toeReach[s];
        var back = FootHeel * _toeReach[s];
        var target = foot.Target;
        var normal = foot.TargetNormal;
        var tipOn = OnPlane(target, normal, forward, tip);
        if (tipOn && OnPlane(target, normal, forward, -back))
            return;

        // The edge between heel and toe, by bisection: [inside, outside) of the tread the ankle stands on.
        float a = 0f, b = tipOn ? -back : tip;
        for (var i = 0; i < 5; i++)
        {
            var mid = 0.5f * (a + b);
            if (OnPlane(target, normal, forward, mid))
                a = mid;
            else
                b = mid;
        }

        // Whichever side the edge is on: ahead, the heel clears it; behind, the toe tip stays short of it.
        var edge = 0.5f * (a + b);
        var shiftAhead = edge + back + 0.01f;
        var shiftBehind = edge - tip - 0.01f;
        if (foot.TreadSide == 0 || foot.Progress < 0.5f)
            foot.TreadSide = MathF.Abs(shiftAhead) < MathF.Abs(shiftBehind) ? 1 : -1;
        var shift = foot.TreadSide > 0 ? shiftAhead : shiftBehind;
        (foot.Target, foot.TargetNormal) = Probe(foot.Target + forward * shift);
    }

    // A landing more than a step height above or below the standing foot comes back towards the body, tread by tread
    // (3 cm at a time), until it is within one: on stairs taken too fast, a shorter step rather than a leap.
    private void KeepWithinAStep(int s, ref FootState foot)
    {
        ref readonly var stance = ref _feet[1 - s];
        if (!stance.Planted)
            return;
        var limit = _active!.StepHeight * (_legLength / GaitStyle.ReferenceLegLength);
        var back = Flat3(stance.Position - foot.Target);
        var length = back.Length();
        if (length < 1e-3f || MathF.Abs(foot.Target.Y - stance.Position.Y) <= limit)
            return;
        back /= length;
        var forward = new Vector3(MathF.Sin(foot.TargetYaw), 0f, MathF.Cos(foot.TargetYaw));
        var tip = FootTip * _toeReach[s];
        var heel = FootHeel * _toeReach[s];
        for (var moved = 0.03f; moved < length; moved += 0.03f)
        {
            // The first spot within a step whose whole sole is on its tread.
            var (spot, normal) = Probe(foot.Target + back * moved);
            if (MathF.Abs(spot.Y - stance.Position.Y) <= limit && OnPlane(spot, normal, forward, tip) && OnPlane(spot, normal, forward, -heel))
            {
                (foot.Target, foot.TargetNormal) = (spot, normal);
                return;
            }
        }
    }

    // Whether the ground <paramref name="along"/> metres along the foot is on the plane of the landing under the ankle.
    private bool OnPlane(Vector3 target, Vector3 normal, Vector3 forward, float along)
    {
        var expected = target.Y - along * (normal.X * forward.X + normal.Z * forward.Z) / MathF.Max(normal.Y, 0.2f);
        return MathF.Abs(GroundY(target + forward * along, target.Y) - expected) < 0.02f;
    }

    private void Land(int s, ref FootState foot)
    {
        foot.Planted = true;
        foot.Position = foot.Target;
        foot.Normal = foot.TargetNormal;
        foot.Yaw = foot.FromYaw + WrapAngle(foot.TargetYaw - foot.FromYaw);
        foot.Progress = 0f;
        _landed[s] = true;
    }

    // Where a standing foot goes: beside the body at half the track width, on the ground.
    private (Vector3 Position, Vector3 Normal) RestSpot(int s, float trackWidth)
    {
        var left = Left(Facing());
        var spot = _body!.GlobalPosition + _captureShown + left * ((s == 0 ? 0.5f : -0.5f) * trackWidth);
        return Probe(spot);
    }

    // The ground under a point: one ray from hip height to half a leg below the rig's origin.
    private (Vector3 Position, Vector3 Normal) Probe(Vector3 at)
    {
        var ground = _rig!.SpaceTransform.Origin.Y;
        if (_detail >= LocomotionDetail.Far)
            return (new Vector3(at.X, ground, at.Z), Vector3.UnitY);
        var from = new Vector3(at.X, ground + _legLength * 1.1f, at.Z);
        // A leg below: down stairs the next tread can be more than half a leg under the body.
        var to = new Vector3(at.X, ground - _legLength, at.Z);
        var mask = _character?.CollisionMask ?? CollisionLayers.All;
        if (GetWorld3D() is { DirectSpaceState: { } space } && space.RayCast(from, to, out var hit, mask, _character) && hit.Normal.Y > 0.2f)
            return (hit.Position, Vector3.Normalize(hit.Normal));
        return (new Vector3(at.X, ground, at.Z), Vector3.UnitY);
    }

    // Degrees of slope along the travel (positive uphill), from the planted feet's ground.
    private float Incline(Vector3 travel)
    {
        var normal = Vector3.Zero;
        for (var s = 0; s < 2; s++)
            if (_feet[s].Planted)
                normal += _feet[s].Normal;
        if (normal.LengthSquared() < 1e-6f)
            return 0f;
        normal = Vector3.Normalize(normal);
        return MathF.Atan2(-Vector3.Dot(normal, travel), normal.Y) * Deg;
    }

    private float StepDuration() => 0.25f * MathF.Sqrt(MathF.Max(_legLength, 0.1f) / GaitStyle.ReferenceLegLength);

    // ── The pose ─────────────────────────────────────────────────────────

    // The whole pose on the main thread (the first frame, standing up after a fall).
    private void WritePose(float delta)
    {
        Capture();
        BuildPose(delta);
        Show(_rig!, delta);
    }

    // The pose maths (pelvis, legs, feet, spine, head, arms) into _pose. Touches no node: it may run on a job worker, and
    // reads what Capture read on the main thread.
    internal void BuildPose(float delta)
    {
        var rig = _rig!;
        var p = _core.Current;
        var w = _cycleWeight;
        var pose = _pose;

        // Lean: towards the acceleration and into the turn, eased so it never jumps.
        var ease = delta > 0f ? Blend(delta, 0.08f) : 1f;
        _leanPitch += (_sample.LeanPitch - _leanPitch) * ease;
        _leanRoll += (_sample.LeanRoll - _leanRoll) * ease;

        var hipsYaw = _sample.PelvisYaw * w;
        var hipsRoll = _sample.PelvisRoll * w + _leanRoll;
        var hips = new HipsPose(default, hipsYaw, _leanPitch, hipsRoll);
        Match(delta);
        if (_matchWeight > 0f)
        {
            hips = MatchedHips(hips);
            hipsYaw = hips.Yaw;
        }

        var hipsRotation = HumanoidRig.HipsRotation(hips);

        // World → the rig's canonical space.
        var space = _space;
        var toSpace = space.AffineInverse();
        var toCanonical = Quaternion.Normalize(Quaternion.Conjugate(rig.CharacterRotation) * Quaternion.Conjugate(Quaternion.Normalize(space.Basis.GetRotation())));
        var facingYaw = _facingYaw;

        Span<Vector3> ankle = stackalloc Vector3[2];
        Span<Vector3> groundAnkle = stackalloc Vector3[2];
        Span<Vector3> normal = stackalloc Vector3[2];
        Span<float> footYaw = stackalloc float[2];
        for (var s = 0; s < 2; s++)
        {
            ref readonly var foot = ref _feet[s];
            normal[s] = Vector3.Normalize(Vector3.Transform(foot.Normal, toCanonical));
            var height = _ankleHeight[s];
            ankle[s] = rig.ToCharacterSpace(toSpace.TransformPoint(foot.Position)) + normal[s] * height;
            var ground = foot.Planted ? foot.Position : Vector3.Lerp(foot.From, foot.Target, foot.Progress);
            groundAnkle[s] = rig.ToCharacterSpace(toSpace.TransformPoint(ground)) + normal[s] * height;
            footYaw[s] = WrapAngle(foot.Yaw - facingYaw);

        }

        // The pelvis: as high as both legs reach from the ground under the feet (a swinging foot's ground point moves from
        // lift-off to landing), less the bend, plus the bob; followed smoothly, but never higher than a planted foot allows.
        // A foot behind the hips may roll on its ball and one ahead on its heel, as feet do in double support, so the
        // pelvis dips little between steps: up to 30° and 15° for the height it seeks, 45° and 25° for the planted limit.
        var sway = _sample.PelvisSway * w;
        var soft = float.PositiveInfinity;
        var hard = float.PositiveInfinity;
        for (var s = 0; s < 2; s++)
        {
            var offset = Vector3.Transform(_hipOffset[s], hipsRotation);
            var reach = (_upperLength[s] + _lowerLength[s]) * (_virtualFoot[s] ? 0.995f : 0.985f);
            var hipXz = new Vector3(_restHips.X + sway + offset.X, 0f, _restHips.Z + offset.Z);
            var flat = TwoBoneIk.FromTo(Vector3.UnitY, normal[s]) * Quaternion.CreateFromAxisAngle(Vector3.UnitY, footYaw[s]);
            var forward = Vector3.Transform(Vector3.UnitZ, flat);
            var ahead = (groundAnkle[s].X - hipXz.X) * forward.X + (groundAnkle[s].Z - hipXz.Z) * forward.Z > 0f;
            var hipY = HipHeight(groundAnkle[s], hipXz, reach) - offset.Y;
            var softY = hipY;
            var hardY = hipY;
            if (!_virtualFoot[s])
            {
                // Never above the straight leg over a flat foot: a foot under the hips stands flat.
                var straight = groundAnkle[s].Y + reach - offset.Y;
                softY = MathF.Max(hipY, MathF.Min(straight, HipHeight(groundAnkle[s] + Rolled(s, ahead ? 15f : -30f, flat), hipXz, reach) - offset.Y));
                hardY = MathF.Max(hipY, MathF.Min(straight, HipHeight(groundAnkle[s] + Rolled(s, ahead ? 25f : -45f, flat), hipXz, reach) - offset.Y));
            }

            soft = MathF.Min(soft, softY);
            if (_feet[s].Planted)
                hard = MathF.Min(hard, hardY - 0.002f);
            else
            {
                // A foot about to land (down a step, the hips still high) brings its limit in over the last 80 % of its
                // swing, so the hips are down to it at touch-down instead of dropping on contact.
                var near = Math.Clamp((_feet[s].Progress - 0.2f) / 0.8f, 0f, 1f);
                hard = MathF.Min(hard, hardY - 0.002f + (1f - near * near * (3f - 2f * near)) * 0.15f * _legLength);
            }
        }

        var wantY = Math.Clamp(MathF.Min(soft - p.PelvisDrop + _sample.PelvisBob * w, soft - 0.002f), _restHips.Y - 0.5f * _legLength, _restHips.Y);
        // Legs from the clip: its pelvis height over its ground, put over the ground under this walker's lower foot (a
        // crouch, a dip), where that is lower than the gait's: never above what the planted feet reach flat, or nearly, and
        // at most MaxClipDrop of the leg below it (lower, a planted foot under the body bends past the ankle's range).
        if (LegsFromClip)
        {
            var ground = MathF.Min(groundAnkle[0].Y - _ankleHeight[0] * normal[0].Y, groundAnkle[1].Y - _ankleHeight[1] * normal[1].Y);
            var clipY = Math.Clamp(wantY + (ground + _restHips.Y + _matchedHipsY - wantY) * LegsStrength, wantY - MaxClipDrop * _legLength, wantY);
            clipY = MathF.Max(clipY, _restHips.Y - 0.5f * _legLength);
            wantY += (clipY - wantY) * _matchWeight;
        }

        // The body climbing a step (or snapping down one) moves the rig at once: the hips stay where they were in the
        // world and ease to their new height below. (A body rising or sinking smoothly carries them.)
        var bodyY = _bodyY;
        if (_hipsSet && MathF.Abs(bodyY - _lastBodyY) > MaxHipsSpeed * delta)
            _hipsY -= bodyY - _lastBodyY;
        _lastBodyY = bodyY;
        // Rising, at most MaxHipsSpeed: a trailing leg let go (the top of stairs) would otherwise straighten in a jerk.
        // Sinking is not limited, so the hips never hold a foot off the ground.
        _hipsY = delta > 0f && _hipsSet ? _hipsY + MathF.Min((wantY - _hipsY) * Blend(delta, HipsFollow), MaxHipsSpeed * delta) : wantY;
        // In a run's flight (both feet up) the body is a projectile: from take-off the hips rise and fall under gravity
        // over the clock's flight time, so a run's apex is where physics puts it.
        if (p.DutyFactor < 0.5f && p.Cadence > 1e-5f && _cycling && !_feet[0].Planted && !_feet[1].Planted && _hipsSet)
        {
            if (_flightTime < 0f)
            {
                // The flight lasts until the leading foot lands: what is left of its swing.
                var swingTime = (1f - p.DutyFactor) / p.Cadence;
                _flightLength = (1f - MathF.Max(_feet[0].Progress, _feet[1].Progress)) * swingTime;
                (_flightTime, _flightStartY) = (0f, _hipsY);
            }

            _flightTime += delta;
            var t = MathF.Min(_flightTime, _flightLength);
            _hipsY = _flightStartY + w * (0.5f * Gravity * t * (_flightLength - t));
        }
        else
        {
            _flightTime = -1f;
        }

        _hipsSet = true;
        _hipsY = MathF.Max(MathF.Min(_hipsY, hard), _restHips.Y - 0.5f * _legLength);
        var hipsPosition = new Vector3(_restHips.X + sway, _hipsY, _restHips.Z);
        pose.Hips = hips with { Offset = hipsPosition - _restHips };

        // Legs: an analytic two-bone solve in the hips' frame, the knee towards the foot's facing.
        for (var s = 0; s < 2; s++)
        {
            var (upper, lower, footBone) = Leg((Foot)s);
            var l1 = _upperLength[s];
            var l2 = _lowerLength[s];
            var hipJoint = hipsPosition + Vector3.Transform(_hipOffset[s], hipsRotation);
            var toAnkle = ankle[s] - hipJoint;
            if (!_feet[s].Planted)
            {
                // A swinging leg stays bent (most in mid-swing), so the knee never passes through straight in a swing; the
                // bend comes in as sin², so a straight trailing leg does not fold at once when it lifts.
                var bend = MathF.Sin(MathF.PI * _feet[s].Progress);
                var cap = (l1 + l2) * (0.995f - 0.13f * bend * bend);
                var distance = toAnkle.Length();
                if (distance > cap)
                    toAnkle *= cap / distance;
            }

            // A foot rolls on the ground: toes down about the ball (heel-off, toe-off) or toes up about the heel (heel
            // strike), as the gait pitches it. A planted foot rolls further where its leg asks: on the ball once the ankle
            // reaches its working dorsiflexion (the heel rises as the body passes over it, rather than the knee folding),
            // on the heel or ball when the leg is out of reach.
            var flatFoot = TwoBoneIk.FromTo(Vector3.UnitY, normal[s]) * Quaternion.CreateFromAxisAngle(Vector3.UnitY, footYaw[s]);
            var pitch = _virtualFoot[s] ? 0f : _sample.Of((Foot)s).Pitch * w;
            // A step up or down lands flat (no heel strike: on a tread the heel has nothing to roll over).
            if (MathF.Abs(_feet[s].Target.Y - _feet[s].From.Y) > 0.03f)
                pitch = MathF.Min(pitch, 0f);
            if (_feet[s].Planted && !_virtualFoot[s] && _detail < LocomotionDetail.Far)
            {
                pitch = PlantedPitch(s, pitch, toAnkle, flatFoot, footYaw[s], hipsRotation);
            }
            else if (!_virtualFoot[s] && !_feet[s].Planted)
            {
                // A lifting foot leaves the ground at the pitch it rolled to, then takes the swing's over its first third.
                if (_wasPlanted[s])
                    _liftPitch[s] = _pitch[s];
                var t = Math.Clamp(_feet[s].Progress / 0.35f, 0f, 1f);
                pitch = _liftPitch[s] + (pitch - _liftPitch[s]) * t * t * (3f - 2f * t);
            }

            // The roll never snaps (a lift-off, a heel rising as the body passes over it): at most MaxPitchRate.
            if (delta > 0f && _pitchSet)
                pitch = _pitch[s] + Math.Clamp(pitch - _pitch[s], -MaxPitchRate * delta, MaxPitchRate * delta);
            _pitch[s] = pitch;
            _wasPlanted[s] = _feet[s].Planted;
            var roll = Rolled(s, pitch, flatFoot);
            ankle[s] += roll;
            toAnkle += roll;
            _roll[s] = Vector3.Transform(roll, Quaternion.Conjugate(toCanonical));

            var (hipRotation, knee) = SolveLeg(s, toAnkle, hipsRotation, footYaw[s]);
            // A swinging knee never folds faster than MaxSwingKneeRate (a leg that leaves the ground outstretched, at the
            // end of a turn, would fold at once to the swing's reach): the leg is aimed at its target at that bend.
            if (!_feet[s].Planted && delta > 0f && _pitchSet && MathF.Abs(knee - _knee[s]) > MaxSwingKneeRate * delta)
            {
                var bent = _knee[s] + Math.Clamp(knee - _knee[s], -MaxSwingKneeRate * delta, MaxSwingKneeRate * delta);
                var length = MathF.Sqrt(l1 * l1 + l2 * l2 + 2f * l1 * l2 * MathF.Cos(bent * Rad));
                var from = toAnkle;
                toAnkle *= length / MathF.Max(toAnkle.Length(), 1e-5f);
                ankle[s] += toAnkle - from;
                (hipRotation, knee) = SolveLeg(s, toAnkle, hipsRotation, footYaw[s]);
            }

            _knee[s] = knee;
            pose[upper] = HumanoidRig.JointAnglesOf(upper, hipRotation);
            pose[lower] = new JointAngles(knee);

            // The foot: level with the ground, turned to its yaw, pitched as above (not for a leg end). A swinging foot
            // stays within the ankle's range; a planted one lies on the ground, whatever that asks.
            var footAngles = FootAngles(s, hipsRotation, hipRotation, knee, flatFoot, pitch);
            // Up on its ball a foot follows the shin sideways (its contact is near its long axis).
            var swingFlex = Clamp(footAngles.Flex, HumanoidLimits.Get(footBone, JointComponent.Flex));
            // A swinging foot past the ankle's range is drawn pitched by the excess (toes down, < 0): its pitch is what is
            // drawn, so its toes clear the ground and its landing rolls on from it.
            if (!_feet[s].Planted)
                _pitch[s] += swingFlex - footAngles.Flex;
            pose[footBone] = _feet[s].Planted
                ? pitch < -10f ? footAngles with { Twist = Clamp(footAngles.Twist, HumanoidLimits.Get(footBone, JointComponent.Twist)) } : footAngles
                : new JointAngles(swingFlex,
                    Clamp(footAngles.Abduct, HumanoidLimits.Get(footBone, JointComponent.Abduct)),
                    Clamp(footAngles.Twist, HumanoidLimits.Get(footBone, JointComponent.Twist)));
            pose[s == 0 ? HumanoidBone.LeftToes : HumanoidBone.RightToes] = default;
        }

        _pitchSet = true;

        // Spine: counter the pelvis' twist and level the chest against its roll, over spine and chest; a hit's sway bends both.
        if (delta > 0f && (_sway != Vector2.Zero || _swayRate != Vector2.Zero))
        {
            _swayRate += (-SwayFrequency * SwayFrequency * _sway - 2f * SwayDamping * SwayFrequency * _swayRate) * delta;
            _sway = Vector2.Clamp(_sway + _swayRate * delta, new Vector2(-MaxSway), new Vector2(MaxSway));
            if (_sway.LengthSquared() < 1e-4f && _swayRate.LengthSquared() < 1e-2f)
                _sway = _swayRate = Vector2.Zero;
        }

        var chestTwist = _sample.ChestYaw * w;
        var level = -_sample.PelvisRoll * w;
        pose[HumanoidBone.Spine] = new JointAngles(_sway.X * SwayFlexSign * 0.5f, level * 0.5f + _sway.Y * SwayAbductSign * 0.5f, chestTwist * 0.5f);
        pose[HumanoidBone.Chest] = new JointAngles(_sway.X * SwayFlexSign * 0.5f, level * 0.5f + _sway.Y * SwayAbductSign * 0.5f, chestTwist * 0.5f);
        pose[HumanoidBone.UpperChest] = default;
        pose[HumanoidBone.Neck] = default;
        // The head keeps its facing and looks level against the lean.
        var stabilise = _detail == LocomotionDetail.Full ? _sample.HeadStabilisation : 0f;
        pose[HumanoidBone.Head] = new JointAngles(-_leanPitch * stabilise * 0.5f, 0f, -(hipsYaw + chestTwist) * stabilise);

        if (_matchWeight > 0f)
            MatchBones(pose, MatchedSpine);
        Look(pose, delta, hipsYaw, toSpace);

        // Arms: down by the sides (the stand pose), swinging against the legs.
        var spread = -80f + _sample.ArmSpread;
        var elbow = MathF.Max(10f, _sample.ElbowBend);
        pose[HumanoidBone.LeftShoulder] = default;
        pose[HumanoidBone.RightShoulder] = default;
        pose[HumanoidBone.LeftUpperArm] = new JointAngles(_sample.LeftArmFlex * w, spread);
        pose[HumanoidBone.RightUpperArm] = new JointAngles(_sample.RightArmFlex * w, spread);
        pose[HumanoidBone.LeftLowerArm] = new JointAngles(elbow);
        pose[HumanoidBone.RightLowerArm] = new JointAngles(elbow);
        if (_matchWeight > 0f)
            MatchBones(pose, MatchedArms);
    }

    /// <summary>How far below the gait's pelvis the clip's may take it, as a share of the leg.</summary>
    private const float MaxClipDrop = 0.04f;

    /// <summary>The look's fastest turn, degrees per second (a person's head turns at 300–400°/s).</summary>
    private const float LookRate = 300f;

    private static readonly HumanoidBone[] LookChain = [HumanoidBone.Head, HumanoidBone.Neck, HumanoidBone.Chest];
    private static readonly float[] LookShare = [0.5f, 0.3f, 0.2f];

    // The head, neck and chest turned towards the look's point on top of the gait's upper body: the turn left between the
    // head's facing and the point, shared out and clamped to each joint's range, what one cannot take going to the others.
    private void Look(HumanoidPose pose, float delta, float hipsYaw, Transform3D toSpace)
    {
        var rig = _rig!;
        // In and out over twice BlendTime, eased at both ends (a head turn starts and ends at rest).
        var on = _lookTarget is null ? 0f : 1f;
        _lookOn = delta <= 0f ? on : MoveTowards(_lookOn, on, delta / (2f * BlendTime));
        var wasLooking = _lookAmount >= 1e-3f;
        _lookAmount = LookAtWeight * _lookOn * _lookOn * (3f - 2f * _lookOn);
        if (_lookTarget is { } target)
        {
            var head = rig.RestCanonicalPosition(HumanoidBone.Head) + pose.Hips.Offset;
            var to = rig.ToCharacterSpace(toSpace.TransformPoint(target)) - head;
            var want = new Vector2(MathF.Atan2(to.X, to.Z) * Deg, MathF.Atan2(to.Y, MathF.Sqrt(to.X * to.X + to.Z * to.Z)) * Deg);
            if (!wasLooking || delta <= 0f)
                _look = want;
            else
            {
                var step = (want - _look) * Blend(delta, 0.08f);
                var length = step.Length();
                _look += length > LookRate * delta ? step * (LookRate * delta / length) : step;
            }
        }

        if (_lookAmount < 1e-3f)
            return;

        // What the chain shows now (from the facing): the hips' and spine's turn and lean, and its own.
        var yaw = hipsYaw + pose[HumanoidBone.Spine].Twist;
        var flex = _leanPitch + pose[HumanoidBone.Spine].Flex;
        foreach (var bone in LookChain)
        {
            yaw += pose[bone].Twist;
            flex += pose[bone].Flex;
        }

        Spread(pose, rig, _lookAmount * (_look.X - yaw), JointComponent.Twist);
        Spread(pose, rig, _lookAmount * (-_look.Y - flex), JointComponent.Flex);
    }

    private static void Spread(HumanoidPose pose, HumanoidRig rig, float turn, JointComponent component)
    {
        // A rig without a chest turns its spine instead.
        var chest = rig.GetRigBone(HumanoidBone.Chest) >= 0 ? HumanoidBone.Chest : HumanoidBone.Spine;
        var total = 0f;
        for (var i = 0; i < LookChain.Length; i++)
            total += rig.GetRigBone(i == 2 ? chest : LookChain[i]) >= 0 ? LookShare[i] : 0f;
        if (total <= 0f)
            return;
        var left = turn;
        for (var pass = 0; pass < 2 && MathF.Abs(left) > 1e-4f; pass++)
        {
            var share = left;
            for (var i = 0; i < LookChain.Length; i++)
            {
                var bone = i == 2 ? chest : LookChain[i];
                if (rig.GetRigBone(bone) < 0)
                    continue;
                var angles = pose[bone];
                var now = component == JointComponent.Twist ? angles.Twist : angles.Flex;
                var range = HumanoidLimits.Get(bone, component);
                var next = Math.Clamp(now + (pass == 0 ? share * LookShare[i] / total : left), range.Min, range.Max);
                left -= next - now;
                pose[bone] = component == JointComponent.Twist ? angles with { Twist = next } : angles with { Flex = next };
            }
        }
    }

    // Writes the pose through the inertializer: a switch this frame starts an offset from what was shown (carried on by
    // its velocity) or, for parts the node takes over, from what the other writer shows (with its velocity when the node
    // watched it last frame); the offset decays over BlendTime. Parts handed back are written as the other writer's pose
    // plus the hand-off's decaying offset until it ends.
    internal void Show(HumanoidRig rig, float delta)
    {
        _inertializer.Advance(delta);
        _handOff.Advance(delta);
        ReadOther(rig);
        if (_switchPending && delta > 0f)
        {
            _switchPending = false;
            var fresh = _hasLast ? _takeOver : ulong.MaxValue;
            if (_hasLast)
            {
                // Bones the node already wrote start from their own motion; bones taken over from the other writer's
                // pose, moving as it moved (or at rest when the node did not watch it), or from the hand-off's.
                for (var b = 0; b < HumanoidBones.Count; b++)
                {
                    var bone = (HumanoidBone)b;
                    var bit = 1UL << b;
                    if ((fresh & bit) == 0)
                    {
                        _source[bone] = _last[bone];
                        _sourceBefore[bone] = _beforeLast[bone];
                    }
                    else if ((_resumed & bit) != 0)
                    {
                        _source[bone] = _handShown[bone];
                        _sourceBefore[bone] = _handShownBefore[bone];
                    }
                    else
                    {
                        _source[bone] = _other[bone];
                        _sourceBefore[bone] = (_watched & bit) != 0 ? _otherBefore[bone] : _other[bone];
                    }
                }

                var hipsFresh = (fresh & 1UL) != 0;
                (_source.Hips, _sourceBefore.Hips) = !hipsFresh ? (_last.Hips, _beforeLast.Hips)
                    : (_resumed & 1UL) != 0 ? (_handShown.Hips, _handShownBefore.Hips)
                    : (_other.Hips, (_watched & 1UL) != 0 ? _otherBefore.Hips : _other.Hips);
            }
            else
            {
                rig.ReadPose(_source);
                _source.CopyTo(_sourceBefore);
            }

            // The legs and pelvis are solved to feet that never jump: an offset there would slide a planted foot, so only
            // parts taken over from another writer blend them.
            // A switch during a blend keeps blending what that one covered (a walk starting as a get-up hands over); a change of
            // detail blends every written part.
            var blend = _blendAll ? _mask : (_mask & ~SolvedBones) | (fresh & _mask);
            if (_inertializer.IsActive)
                blend |= _blending & _mask;
            _inertializer.Begin(_source, _sourceBefore, _pose, delta, blend);
            _blending = blend;
            _takeOver = 0;
            _blendAll = false;
        }

        _resumed = 0;
        _pose.CopyTo(_shown);
        _inertializer.Apply(_shown);
        _weight = _weight < 0f || delta <= 0f ? Weight : _weight + (Weight - _weight) * Blend(delta, BlendTime * 0.25f);
        rig.ApplyPose(_shown, _mask, _weight);
        HandBack(rig, delta);
        (_last, _beforeLast) = (_beforeLast, _last);
        _shown.CopyTo(_last);
        if (!_hasLast)
            _shown.CopyTo(_beforeLast);
        _hasLast = true;
    }

    // What the other writers show this frame, before the node writes, for the bones out of the mask, those being taken over
    // and those handed back. A handed-back bone nobody wrote since (it still shows the hand-off's write) keeps its target.
    private void ReadOther(HumanoidRig rig)
    {
        var watch = (~_mask | _takeOver | _releasing) & rig.MappedBones; // the others read as zero
        if (watch == 0)
        {
            _watched = 0;
            return;
        }

        _other.CopyTo(_otherBefore);
        rig.ReadPose(_other, watch);
        for (var b = 0; b < HumanoidBones.Count; b++)
        {
            var bit = 1UL << b;
            var bone = (HumanoidBone)b;
            if ((_watched & bit) == 0)
                _otherBefore[bone] = _other[bone];
            else if ((_released & bit) != 0 && rig.GetRigBone(bone) is var joint and >= 0 && rig.PoseRotation(joint) == _handWritten[b])
                _other[bone] = _otherBefore[bone];
        }

        var hips = rig.GetRigBone(HumanoidBone.Hips);
        if ((_watched & 1UL) == 0)
            _otherBefore.Hips = _other.Hips;
        else if ((_released & 1UL) != 0 && rig.PoseRotation(hips) == _handWritten[0] && rig.PosePosition(hips) == _handHips)
            _other.Hips = _otherBefore.Hips;
        _watched = watch;
    }

    // Parts dropped from the mask: from what the node showed, carried on by its velocity, into the other writer's pose
    // (bones still decaying from an earlier hand-off restart from what it showed).
    private void HandBack(HumanoidRig rig, float delta)
    {
        if (_releasing != 0 && delta > 0f && _hasLast)
        {
            var earlier = _handOff.IsActive ? _released : 0UL;
            for (var b = 0; b < HumanoidBones.Count; b++)
            {
                var bone = (HumanoidBone)b;
                var (from, before) = (earlier & (1UL << b)) != 0 ? (_handShown, _handShownBefore) : (_last, _beforeLast);
                _handSource[bone] = from[bone];
                _handSourceBefore[bone] = before[bone];
            }

            var hipsEarlier = (earlier & 1UL) != 0;
            _handSource.Hips = hipsEarlier ? _handShown.Hips : _last.Hips;
            _handSourceBefore.Hips = hipsEarlier ? _handShownBefore.Hips : _beforeLast.Hips;
            _released = earlier | _releasing;
            _handOff.Begin(_handSource, _handSourceBefore, _other, delta, _released);
        }

        _releasing = 0;
        if (_released == 0)
            return;
        if (!_handOff.IsActive)
        {
            _released = 0;
            return;
        }

        // The handed-back bones on top of what is now on the rig: the node's pose for its own bones, the other writer's
        // for the rest (ApplyPose aims each bone in the frame of its canonical parents).
        // shortcut: the offset starts from the pose before Weight's blend; exact at Weight 1, the common case.
        (_handShown, _handShownBefore) = (_handShownBefore, _handShown);
        var pose = _handShown;
        _other.CopyTo(pose);
        _handOff.Apply(pose);
        for (var b = 0; b < HumanoidBones.Count; b++)
            if ((_mask & (1UL << b)) != 0)
                pose[(HumanoidBone)b] = _shown[(HumanoidBone)b];
        if ((_mask & 1UL) != 0)
            pose.Hips = _shown.Hips;
        rig.ApplyPose(pose, _released, 1f);
        for (var b = 0; b < HumanoidBones.Count; b++)
            if ((_released & (1UL << b)) != 0 && rig.GetRigBone((HumanoidBone)b) is var joint and >= 0)
                _handWritten[b] = rig.PoseRotation(joint);
        _handHips = rig.PosePosition(rig.GetRigBone(HumanoidBone.Hips));
    }

    // The rotation taking `from` to `to`, with `fromUp`'s side of `from` turned towards `toUp`'s side of `to`.
    private static Quaternion Aim(Vector3 from, Vector3 fromUp, Vector3 to, Vector3 toUp)
    {
        var source = Frame(from, fromUp);
        var target = Frame(to, toUp);
        return Quaternion.Normalize((target * source.Inverse()).GetRotation());
    }

    private static Basis Frame(Vector3 forward, Vector3 up)
    {
        var u = Vector3.Normalize(forward);
        var v = up - Vector3.Dot(up, u) * u;
        if (v.LengthSquared() < 1e-8f)
        {
            v = Vector3.UnitZ - Vector3.Dot(Vector3.UnitZ, u) * u;
            if (v.LengthSquared() < 1e-8f)
                v = Vector3.UnitX - Vector3.Dot(Vector3.UnitX, u) * u;
        }

        v = Vector3.Normalize(v);
        return new Basis(u, v, Vector3.Cross(u, v));
    }

    // ── Helpers ──────────────────────────────────────────────────────────

    // While the feet step they ask for the facing a dozen times, and it does not change: read once.
    private void ReadFacing()
    {
        _facingRead = false;
        _facingNow = Facing();
        _yawNow = YawOf(_facingNow);
        _facingRead = true;
    }

    private float FacingYaw() => _facingRead ? _yawNow : YawOf(Facing());

    // The character's facing (world, flattened): the rig's canonical forward.
    private Vector3 Facing()
    {
        if (_facingRead)
            return _facingNow;
        var space = _rig!.SpaceTransform;
        var forward = space.Basis * Vector3.Transform(Vector3.UnitZ, _rig.CharacterRotation);
        var flat = Flat(forward);
        return flat == Vector3.Zero ? Vector3.UnitZ : flat;
    }

    // The hip joint's height that puts the ankle at reach (or level with it when it is farther away).
    private static float HipHeight(Vector3 ankle, Vector3 hipXz, float reach)
    {
        var dx = ankle.X - hipXz.X;
        var dz = ankle.Z - hipXz.Z;
        var horizontal = dx * dx + dz * dz;
        return ankle.Y + (horizontal < reach * reach ? MathF.Sqrt(reach * reach - horizontal) : 0f);
    }

    // The ankle's move when the foot rolls by pitch (degrees; < 0 toes down about the ball, > 0 toes up about the heel), in
    // the space of flatFoot (the foot lying on the ground).
    private Vector3 Rolled(int s, float pitch, Quaternion flatFoot)
    {
        if (pitch == 0f)
            return Vector3.Zero;
        var pivot = pitch < 0f ? new Vector3(0f, -_toeDrop[s], _toeReach[s]) : new Vector3(0f, -_ankleHeight[s], 0f);
        return Vector3.Transform(pivot - Vector3.Transform(pivot, Quaternion.CreateFromAxisAngle(Vector3.UnitX, -pitch * Rad)), flatFoot);
    }

    /// <summary>The ankle dorsiflexion (degrees) past which a planted foot behind the hips lifts its heel (on flat ground).</summary>
    private const float HeelRiseDorsiflexion = 12f;

    // The two-bone solve in the hips' frame, the knee towards the foot's facing: the upper leg's rotation and the knee.
    private (Quaternion Hip, float Knee) SolveLeg(int s, Vector3 toAnkle, Quaternion hipsRotation, float footYaw)
    {
        var (upper, lower, _) = Leg((Foot)s);
        var l1 = _upperLength[s];
        var l2 = _lowerLength[s];
        var hipsInverse = Quaternion.Conjugate(hipsRotation);
        var reachTo = Vector3.Transform(toAnkle, hipsInverse);
        var length = Math.Clamp(reachTo.Length(), MathF.Abs(l1 - l2) + 1e-4f, (l1 + l2) * 0.9999f);
        var cos = Math.Clamp((length * length - l1 * l1 - l2 * l2) / (2f * l1 * l2), -1f, 1f);
        var knee = MathF.Acos(cos) * Deg;
        var kneeRotation = HumanoidRig.JointRotation(lower, new JointAngles(knee));
        var chain = HumanoidBones.GetDirection(upper) * l1 + Vector3.Transform(HumanoidBones.GetDirection(lower) * l2, kneeRotation);
        var pole = Vector3.Transform(new Vector3(MathF.Sin(footYaw), 0f, MathF.Cos(footYaw)), hipsInverse);
        return (Aim(chain, Vector3.UnitZ, reachTo, pole), knee);
    }

    private static JointAngles FootAngles(int s, Quaternion hipsRotation, Quaternion hipRotation, float knee, Quaternion flatFoot, float pitch) =>
        HumanoidRig.JointAnglesOf(Leg((Foot)s).Foot, FootRotation(s, hipsRotation, hipRotation, knee, flatFoot, pitch));

    // The foot's rotation in the lower leg.
    private static Quaternion FootRotation(int s, Quaternion hipsRotation, Quaternion hipRotation, float knee, Quaternion flatFoot, float pitch)
    {
        var (_, lower, _) = Leg((Foot)s);
        var lowerGlobal = hipsRotation * hipRotation * HumanoidRig.JointRotation(lower, new JointAngles(knee));
        var footGlobal = flatFoot * Quaternion.CreateFromAxisAngle(Vector3.UnitX, -pitch * Rad);
        return Quaternion.Conjugate(lowerGlobal) * footGlobal;
    }

    // A planted foot's pitch: the gait's, or more in the same direction until the leg reaches its ankle (the heel for a
    // foot ahead of the hips, the ball for one behind) and, on the ball, the ankle is within HeelRiseDorsiflexion; at most
    // 25° on the heel and 45° on the ball. Rolling further only helps both, so there is a least roll.
    private float PlantedPitch(int s, float gaitPitch, Vector3 toAnkle, Quaternion flatFoot, float footYaw, Quaternion hipsRotation)
    {
        var reach = (_upperLength[s] + _lowerLength[s]) * 0.985f;
        var forward = Vector3.Transform(Vector3.UnitZ, flatFoot);
        var ahead = toAnkle.X * forward.X + toAnkle.Z * forward.Z > 0f; // horizontally: a slope tilts forward
        // Uphill a flat foot already takes the slope in dorsiflexion.
        var heelRise = HeelRiseDorsiflexion + MathF.Max(0f, MathF.Asin(Math.Clamp(forward.Y, -1f, 1f)) * Deg);
        // Ahead, the ankle's own range: the body rising over a foot on the tread above lifts its heel.
        var (_, _, footBone) = Leg((Foot)s);
        var dorsiflexion = HumanoidLimits.Get(footBone, JointComponent.Flex).Max - 1f;
        var sign = gaitPitch != 0f ? MathF.Sign(gaitPitch) : ahead ? 1f : -1f;
        if (Fits(gaitPitch))
            return gaitPitch;
        if (sign > 0f && ahead && OutOfReach(0f) <= 0f && !Fits(0f))
            sign = -1f;
        var low = MathF.Abs(gaitPitch);
        var high = sign < 0f ? 45f : 25f;
        if (!Fits(sign * high))
            return sign * high;
        low = Least(low, high, ankle: false);
        return sign * (sign > 0f ? low : Least(low, high, ankle: true));

        // Metres the leg is short of the ankle.
        float OutOfReach(float pitch) => (toAnkle + Rolled(s, pitch, flatFoot)).Length() - reach;

        // Degrees the ankle is past what it may bend.
        float Overbent(float pitch)
        {
            var (hip, knee) = SolveLeg(s, toAnkle + Rolled(s, pitch, flatFoot), hipsRotation, footYaw);
            return HumanoidRig.FlexOf(footBone, FootRotation(s, hipsRotation, hip, knee, flatFoot, pitch)) - (ahead ? dorsiflexion : heelRise);
        }

        bool Fits(float pitch) => OutOfReach(pitch) <= 0f && (pitch > 0f || Overbent(pitch) <= 0f);

        // The least roll in [from, to] that is enough, given that `to` is: regula falsi, halving the weight of an end that stays (Illinois), which takes
        // three or four tries where a bisection takes ten.
        float Least(float from, float to, bool ankle)
        {
            var over = ankle ? Overbent(sign * from) : OutOfReach(sign * from);
            if (over <= 0f)
                return from;
            var under = ankle ? Overbent(sign * to) : OutOfReach(sign * to);
            var enough = ankle ? -0.05f : -1e-4f;
            var side = 0;
            for (var i = 0; i < 10 && to - from > 0.05f; i++)
            {
                // Aimed just past the root, so that the end that is enough comes in.
                var at = Math.Clamp(from + (to - from) * (over - 0.5f * enough) / (over - under), from + 0.01f, to - 0.01f);
                var value = ankle ? Overbent(sign * at) : OutOfReach(sign * at);
                if (value <= 0f)
                {
                    (to, under) = (at, value);
                    if (value >= enough)
                        break;
                    if (side < 0)
                        over *= 0.5f;
                    side = -1;
                }
                else
                {
                    (from, over) = (at, value);
                    if (side > 0)
                        under *= 0.5f;
                    side = 1;
                }
            }

            return to;
        }
    }

    private static float Clamp(float value, AngleRange range) => Math.Clamp(value, range.Min, range.Max);

    private static float ToeOut(int s, float degrees) => (s == 0 ? 1f : -1f) * degrees * Rad;

    private static Vector3 Left(Vector3 facing) => Vector3.Cross(Vector3.UnitY, facing);

    private static float YawOf(Vector3 v) => MathF.Atan2(v.X, v.Z);

    private static Vector3 Flat3(Vector3 v) => new(v.X, 0f, v.Z);

    private static Vector3 Flat(Vector3 v)
    {
        v.Y = 0f;
        return v.LengthSquared() > 1e-8f ? Vector3.Normalize(v) : Vector3.Zero;
    }

    private static float WrapAngle(float radians)
    {
        radians %= 2f * MathF.PI;
        if (radians > MathF.PI)
            radians -= 2f * MathF.PI;
        else if (radians < -MathF.PI)
            radians += 2f * MathF.PI;
        return radians;
    }

    // From a to b about +Y (radians, positive turns left).
    private static float SignedAngle(Vector3 a, Vector3 b) => WrapAngle(YawOf(b) - YawOf(a));

    private static Vector3 TurnTowards(Vector3 from, Vector3 to, float maxRadians)
    {
        var angle = SignedAngle(from, to);
        var turn = Math.Clamp(angle, -maxRadians, maxRadians);
        return Vector3.Normalize(Vector3.Transform(from, Quaternion.CreateFromAxisAngle(Vector3.UnitY, turn)));
    }

    private static float MoveTowards(float from, float to, float step) =>
        from < to ? MathF.Min(from + step, to) : MathF.Max(from - step, to);

    private static float Blend(float delta, float timeConstant) => 1f - MathF.Exp(-delta / timeConstant);
}
