using System.Numerics;

namespace MainframeEngine;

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
public sealed class ProceduralLocomotion3D : Node3D
{
    private readonly WalkerCore _core;
    private readonly NodeHost _host;
    private Node3D? _body;
    private CharacterBody3D? _character;
    internal int CrowdSlot = -1;

    public ProceduralLocomotion3D()
    {
        _host = new NodeHost(this);
        _core = new WalkerCore(_host);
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
    public string Style
    {
        get => _core.Style;
        set => _core.Style = value;
    }

    /// <summary>Styles to pick by name besides the built-in four (a style named like a built-in replaces it).</summary>
    [Export]
    public GaitStyle[] Styles
    {
        get => _core.Styles!;
        set => _core.Styles = value;
    }

    /// <summary>When the body's speed leaves the style's range, use the faster (or slower) style of <see cref="Styles"/> whose range holds it.</summary>
    [Export]
    public bool AutoGait
    {
        get => _core.AutoGait;
        set => _core.AutoGait = value;
    }

    /// <summary>The node sets the body's horizontal velocity and turns it (false: game code moves the body).</summary>
    [Export]
    public bool DriveBody
    {
        get => _core.DriveBody;
        set => _core.DriveBody = value;
    }

    /// <summary>
    /// Off: the node writes nothing and leaves the body alone. Turned back on, it takes the pose over from what the rig
    /// shows through the inertializer.
    /// </summary>
    [Export]
    public bool Enabled
    {
        get => _core.Enabled;
        set => _core.Enabled = value;
    }

    /// <summary>How much of the procedural pose is written over what is already there (0–1; a change eases in over <see cref="BlendTime"/>).</summary>
    [Export(Range = "0,1,0.01")]
    public float Weight
    {
        get => _core.Weight;
        set => _core.Weight = Math.Clamp(value, 0f, 1f);
    }

    /// <summary>
    /// The parts the node writes; the rest stay the game's or an <see cref="AnimationPlayer"/>'s (an upper-body clip over
    /// the gait: the player runs first and the node leaves those bones alone). The legs are solved for the node's own
    /// pelvis. A change hands parts over both ways through the inertializer: parts taken start from the other writer's pose
    /// and velocity, parts given back blend from the node's pose into the other writer's over <see cref="BlendTime"/>.
    /// </summary>
    [Export]
    public LocomotionParts WriteMask
    {
        get => _core.WriteMask;
        set => _core.WriteMask = value;
    }

    /// <summary>Seconds a discrete switch (a start, a stop, a style, parts taken over) takes to blend out (inertialization).</summary>
    [Export(Range = "0.05,1,0.01")]
    public float BlendTime
    {
        get => _core.BlendTime;
        set => _core.BlendTime = value;
    }

    /// <summary>The leg a style's <see cref="GaitStyle.Asymmetry"/> favours.</summary>
    [Export]
    public Foot HurtLeg
    {
        get => _core.HurtLeg;
        set => _core.HurtLeg = value;
    }

    /// <summary>The character's mass (kg): a shove's impulse over it is the speed it gives the body (<see cref="ApplyImpulse"/>).</summary>
    [Export(Range = "1,500,1")]
    public float Mass
    {
        get => _core.Mass;
        set => _core.Mass = MathF.Max(value, 1f);
    }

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
            if (_core.Rig is not null)
                BindSimulator();
        }
    } = new();

    /// <summary>Seconds a hit keeps the upper body simulated (<see cref="Simulator"/>).</summary>
    [Export(Range = "0.1,5,0.05")]
    public float ReactionTime
    {
        get => _core.ReactionTime;
        set => _core.ReactionTime = value;
    }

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
    public HumanoidRig? Rig => _core.Rig;

    /// <summary>
    /// The skeleton's humanoid map, when the names alone do not find it (tools pass the model's <c>.mfmeta</c> map); null:
    /// detected from the bone names. Read when the node enters the tree.
    /// </summary>
    public HumanoidMap? Map { get; set; }

    /// <summary>The style in use (after <see cref="AutoGait"/>).</summary>
    public GaitStyle? CurrentStyle => _core.CurrentStyle;

    /// <summary>Where in the cycle (0–1; the left foot touches down at 0).</summary>
    public float Phase => _core.Phase;

    /// <summary>The body's horizontal speed (m/s, from its render pose).</summary>
    public float CurrentSpeed => _core.CurrentSpeed;

    /// <summary>The gait is cycling (moving), not standing or stepping in place.</summary>
    public bool IsMoving => _core.IsMoving;

    /// <summary>The parameters in use (blended).</summary>
    public GaitParameters Parameters => _core.Parameters;

    /// <summary>The body's lean applied this frame (degrees: forward, and into a turn to the left).</summary>
    public (float Pitch, float Roll) Lean => _core.Lean;

    /// <summary>A shove's capture point is outside the feet: they step towards it.</summary>
    public bool IsStaggering => _core.IsStaggering;

    /// <summary>The velocity a shove still adds to the body (m/s, world, horizontal).</summary>
    public Vector3 PushVelocity => _core.PushVelocity;

    /// <summary>Down after a fall: a ragdoll, or getting up.</summary>
    public bool IsDown => _core.IsDown;

    /// <summary>Getting up after a fall, and from lying face down (else face up).</summary>
    public bool IsGettingUp => _core.IsGettingUp;

    /// <summary>The last get-up started from lying face down.</summary>
    public bool GotUpFromFaceDown => _core.GotUpFromFaceDown;

    /// <summary>The upper body is simulated after a hit (<see cref="Simulator"/>).</summary>
    public bool IsReacting => _core.IsReacting;

    /// <summary>The upper body's sway from hits (degrees): bend towards the facing, and towards the character's left.</summary>
    public Vector2 Sway => _core.Sway;

    /// <summary>The foot is down.</summary>
    public bool IsFootPlanted(Foot foot) => _core.IsFootPlanted(foot);

    /// <summary>Where the foot is down (world contact point), or where it is in its swing.</summary>
    public Vector3 PlantedPosition(Foot foot) => _core.PlantedPosition(foot);

    /// <summary>The ankle (or leg end) position the leg is solved to this frame (world).</summary>
    public Vector3 FootTarget(Foot foot) => _core.FootTarget(foot);

    // ── Requests ──────────────────────────────────────────────────────────

    /// <summary>Uses the style named <paramref name="style"/> (a built-in or one of <see cref="Styles"/>); unknown names are logged and ignored.</summary>
    public void Request(string style) => _core.Request(style);

    /// <summary>
    /// How hurt <paramref name="foot"/>'s leg is (0–1): what <see cref="Injure"/> and hits on it added, and at least the
    /// active style's <see cref="GaitStyle.Asymmetry"/> on <see cref="HurtLeg"/> (a limp's leg is hurt). An injured
    /// standing leg braces less: a push towards it fades slower and a smaller one knocks the character down.
    /// </summary>
    public float GetInjury(Foot foot) => _core.GetInjury(foot);

    /// <summary>
    /// Hurts <paramref name="foot"/>'s leg by <paramref name="amount"/> (0–1, added; negative heals). Past
    /// <see cref="LimpInjury"/> the character limps on its worst leg (<see cref="HurtLeg"/>, the <c>limp</c> style, blended).
    /// </summary>
    public void Injure(Foot foot, float amount) => _core.Injure(foot, amount);

    /// <summary>The injury from which a leg makes the character limp (<see cref="Injure"/>).</summary>
    public const float LimpInjury = WalkerCore.LimpInjury;

    /// <summary>Uses a built-in style.</summary>
    public void Request(Gait gait) => _core.Request(gait);

    /// <summary>Moves in <paramref name="direction"/> (world, flattened; zero stops). Cancels a <see cref="MoveTo"/>.</summary>
    public void SetDirection(Vector3 direction) => _core.SetDirection(direction);

    /// <summary>The speed to move at (m/s; 0 or less: the style's <see cref="GaitStyle.DefaultSpeed"/>).</summary>
    public void SetSpeed(float speed) => _core.SetSpeed(speed);

    /// <summary>Turns on the spot to face <paramref name="direction"/> (world, flattened), stepping (needs <see cref="DriveBody"/>).</summary>
    public void TurnTo(Vector3 direction) => _core.TurnTo(direction);

    /// <summary>Walks to <paramref name="point"/> and stops within <paramref name="stopDistance"/> of it (needs <see cref="DriveBody"/>); <see cref="Arrived"/> fires there.</summary>
    public void MoveTo(Vector3 point, float stopDistance = 0.3f) => _core.MoveTo(point, stopDistance);

    /// <summary>Stops on both feet.</summary>
    public void Stop() => _core.Stop();

    /// <summary>
    /// Turns the head towards a world point (null: back to the facing): head, neck and chest share the turn, the head most,
    /// each within its <see cref="HumanoidLimits"/> (a point behind is as far round as they go). Eased in and out and
    /// followed at a person's speed; a rig of nodes with only a head (and a spine) turns those. Not
    /// <see cref="Node3D.LookAt(Vector3, Vector3?)"/>, which turns the node itself.
    /// </summary>
    public void LookAt(Vector3? point) => _core.LookAt(point);

    /// <summary>The point <see cref="LookAt(Vector3?)"/> was given, or null.</summary>
    public Vector3? LookTarget => _core.LookTarget;

    /// <summary>How much of the turn towards <see cref="LookAt(Vector3?)"/>'s point is shown (0–1).</summary>
    [Export(Range = "0,1,0.01")]
    public float LookAtWeight
    {
        get => _core.LookAtWeight;
        set => _core.LookAtWeight = Math.Clamp(value, 0f, 1f);
    }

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
    public float FullDetailDistance
    {
        get => _core.FullDetailDistance;
        set => _core.FullDetailDistance = value;
    }

    /// <summary>Metres from the camera within which the walker is at least <see cref="LocomotionDetail.Reduced"/> detail.</summary>
    [Export(Range = "0,1000,0.5")]
    public float ReducedDetailDistance
    {
        get => _core.ReducedDetailDistance;
        set => _core.ReducedDetailDistance = value;
    }

    /// <summary>Metres from the camera within which the walker is at least <see cref="LocomotionDetail.Far"/> detail; beyond, <see cref="LocomotionDetail.Off"/>.</summary>
    [Export(Range = "0,10000,1")]
    public float FarDetailDistance
    {
        get => _core.FarDetailDistance;
        set => _core.FarDetailDistance = value;
    }

    /// <summary>
    /// The level of detail this frame, by the body's distance to its viewport's camera (<see cref="FullDetailDistance"/>,
    /// <see cref="ReducedDetailDistance"/>, <see cref="FarDetailDistance"/>); outside the camera's view and beyond
    /// <see cref="FullDetailDistance"/>, <see cref="LocomotionDetail.Off"/>. Full when there is no camera.
    /// </summary>
    public LocomotionDetail Detail => _core.Detail;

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
        get => _core.Database;
        set => _core.Database = value;
    }

    /// <summary>The database tag to play instead of the style's name (empty: the style's name). A limp always plays its own.</summary>
    [Export]
    public string MatchingStyle
    {
        get => _core.MatchingStyle;
        set => _core.MatchingStyle = value;
    }

    /// <summary>Seconds between searches at full detail (longer at lower detail).</summary>
    [Export(Range = "0.03,1,0.01")]
    public float SearchInterval
    {
        get => _core.SearchInterval;
        set => _core.SearchInterval = value;
    }

    /// <summary>How much better (normalised feature cost) a frame must be than carrying on, to switch to it.</summary>
    [Export(Range = "0,5,0.01")]
    public float SwitchMargin
    {
        get => _core.SwitchMargin;
        set => _core.SwitchMargin = value;
    }

    /// <summary>
    /// The database drives the legs too (G1g.4f): the steps are as uneven as the clip's (its
    /// <see cref="MotionDatabase.StepAsymmetry"/> shifts the gait's clock; even on stairs), a swinging foot follows the clip's ankle (its height and sideways path), and the pelvis takes the clip's
    /// height where it is lower than the gait's (a crouch, a dip). The node still locks planted feet, lands them on the real
    /// ground (ramps, kerbs, stairs) and sizes strides to the body's speed and turn; reactions, injury and the Far level of
    /// detail go back to the gait. Off: the clip drives the pelvis's turn and the upper body only, over the gait's legs.
    /// Play a database built on this character's model.
    /// </summary>
    [Export]
    public bool MatchLegs
    {
        get => _core.MatchLegs;
        set => _core.MatchLegs = value;
    }

    /// <summary>
    /// How much of the clip's leg style <see cref="MatchLegs"/> applies (G1g.4h; 0–3): 1 as the clip has it, 2 and 3
    /// exaggerate it, 0 leaves the gait's legs. It scales the clip's uneven step timing and step lengths, its swing against
    /// the gait's, and its pelvis dip. The limits stay: a foot's strike moves at most a quarter of a cycle, a landing at
    /// most 18 % of the leg, the pelvis drops at most 4 % of the leg, and stairs keep even steps.
    /// </summary>
    [Export(Range = "0,3,0.05")]
    public float MatchLegsStrength
    {
        get => _core.MatchLegsStrength;
        set => _core.MatchLegsStrength = value;
    }

    /// <summary>The walker is playing its <see cref="Database"/>.</summary>
    public bool IsMatching => _core.IsMatching;

    /// <summary>The database frame playing, or −1.</summary>
    public int MatchedFrame => _core.MatchedFrame;

    /// <summary>The name of the database clip playing, or null.</summary>
    public string? MatchedClip => _core.MatchedClip;

    /// <summary>The last search's cost (normalised features, squared distance).</summary>
    public float MatchCost => _core.MatchCost;

    /// <summary>How many times a search switched frames.</summary>
    public int MatchSwitches => _core.MatchSwitches;

    /// <summary>
    /// A hit or shove of <paramref name="impulse"/> (N·s, world) at <paramref name="position"/> (world). Its horizontal
    /// part over <see cref="Mass"/> pushes the body (with <see cref="DriveBody"/>), and the feet step towards where that
    /// push would come to rest (its capture point) until they catch it: a stagger. Above the hips it bends the upper body
    /// away from the hit, and with a <see cref="Simulator"/> the upper body takes it as an active ragdoll.
    /// </summary>
    public void ApplyImpulse(Vector3 impulse, Vector3 position) => _core.ApplyImpulse(impulse, position);

    // ── Setup ─────────────────────────────────────────────────────────────

    protected override void OnReady()
    {
        base.OnReady();
        ConfigurationWarning = Bind(out var rig);
        if (ConfigurationWarning is { } warning)
        {
            Log.Warning($"[Animation] ProceduralLocomotion3D '{Name}': {warning}");
            return;
        }

        _core.Start(rig);
        BindSimulator();
    }

    private string? Bind(out HumanoidRig? rig)
    {
        rig = null;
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
                if (WalkerCore.Missing(map, feet: true) is { } missing)
                    return $"the skeleton has no {missing}.";
                rig = new HumanoidRig(skeleton, map);
                return null;
            }

            if (JointsRoot.IsEmpty || GetNodeOrNull<Node3D>(JointsRoot) is not { } root)
                return JointsRoot.IsEmpty ? "set Skeleton or JointsRoot." : $"no Node3D at '{JointsRoot}'.";
            if (JointMap(root, out var problem) is not { } jointMap)
                return problem;
            if (WalkerCore.Missing(jointMap, feet: false) is { } absent)
                return $"the joints have no {absent}.";
            rig = new HumanoidRig(root, jointMap, LegEndOffset == Vector3.Zero ? null : LegEndOffset);
            return null;
        }
        catch (ArgumentException e)
        {
            return e.Message;
        }
    }

    /// <summary>Which node under <paramref name="root"/> is which joint: those the properties name, and the rest by names and places. Null when a path is wrong.</summary>
    internal HumanoidMap? JointMap(Node3D root, out string? problem)
    {
        var overrides = new Dictionary<string, string>();
        foreach (var (bone, path) in JointPaths())
        {
            if (path.IsEmpty)
                continue;
            if (GetNodeOrNull<Node3D>(path) is not { } joint)
            {
                problem = $"no joint node at '{path}' ({bone}).";
                return null;
            }

            overrides[bone.ToString()] = root.GetPathTo(joint).ToString();
        }

        problem = null;
        return HumanoidMap.Detect(root, overrides, out _);
    }

    // The simulator and the bones a hit simulates, by their skeleton names.
    private void BindSimulator()
    {
        var simulator = Simulator.IsEmpty ? null : GetNodeOrNull<PhysicalBoneSimulator3D>(Simulator);
        if (simulator is null || _core.Rig is not { JointsRoot: null } rig)
        {
            if (!Simulator.IsEmpty)
                Log.Warning($"[Animation] ProceduralLocomotion3D '{Name}': no PhysicalBoneSimulator3D on its skeleton at '{Simulator}'.");
            _core.SetRagdoll(null);
            return;
        }

        if (simulator.DriveStrength <= 0f)
            Log.Warning($"[Animation] ProceduralLocomotion3D '{Name}': the simulator's DriveStrength is 0, so a hit leaves the upper body limp.");
        _core.SetRagdoll(new NodeRagdoll(simulator, WalkerCore.UpperBodyOf(rig, rig.Skeleton.Pose)));
    }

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

    // ── Each step and frame ──────────────────────────────────────────────

    protected override void OnPhysicsProcess(float delta)
    {
        if (Tree is not { EditMode: true } || IsSimulated)
            _core.Drive(delta);
    }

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
            LocomotionCrowd.Of(tree).Process(gameTime.DeltaTime);
        else if (Tree is not { EditMode: true } || IsSimulated)
            _core.Process(gameTime.DeltaTime);
    }

    /// <summary>The walker updates with the tree's crowd (<see cref="UseJobs"/>).</summary>
    internal bool InCrowd => UseJobs && !_core.HasRagdoll && Tree is { EditMode: false };

    internal WalkerCore Core => _core;

    /// <summary>The bodies of the <see cref="Simulator"/>.</summary>
    private sealed class NodeRagdoll(PhysicalBoneSimulator3D simulator, bool[] upper) : WalkerRagdoll
    {
        private readonly string[] _upperBody = [.. Enumerable.Range(0, upper.Length).Where(bone => upper[bone]).Select(simulator.Skeleton!.GetBoneName)];

        public override int Count => simulator.PhysicalBones.Length;

        public override bool HasUpperBody => _upperBody.Length > 0;

        public override float DriveStrength
        {
            get => simulator.DriveStrength;
            set => simulator.DriveStrength = value;
        }

        public override float HoldStrength
        {
            get => simulator.HoldStrength;
            set => simulator.HoldStrength = value;
        }

        public override void Simulate(bool upperBodyOnly) => simulator.PhysicalBonesStartSimulation(upperBodyOnly ? _upperBody : default);

        public override void Stop() => simulator.PhysicalBonesStopSimulation();

        public override bool IsSimulated(int body) => simulator.PhysicalBones[body].IsSimulatingPhysics;

        public override float MassOf(int body) => simulator.PhysicalBones[body].Mass;

        public override Transform3D PlaceOf(int body) => simulator.PhysicalBones[body].GlobalTransform;

        public override Vector3 VelocityOf(int body) => simulator.PhysicalBones[body].LinearVelocity;

        public override void AddVelocity(int body, Vector3 change) => simulator.PhysicalBones[body].LinearVelocity += change;

        public override void ApplyImpulse(int body, Vector3 impulse, Vector3 position) => simulator.PhysicalBones[body].ApplyImpulse(impulse, position);

        public override void Teleport(int body, in Transform3D place) => simulator.PhysicalBones[body].Teleport(place);
    }

    /// <summary>What the walker finds in the tree.</summary>
    private sealed class NodeHost(ProceduralLocomotion3D node) : WalkerHost
    {
        public override string Label => $"ProceduralLocomotion3D '{node.Name}'";

        public override bool IsAlive => node.Tree is not null;

        public override ulong Frame => node.Tree?.ProcessFrames ?? 0;

        public override Vector3 Position => node._body!.GlobalPosition;

        public override bool HasCharacter => node._character is not null;

        public override Vector3 Velocity
        {
            get => node._character!.Velocity;
            set => node._character!.Velocity = value;
        }

        public override float MaxStepHeight
        {
            set => node._character!.MaxStepHeight = value;
        }

        public override void Turn(float yaw) =>
            node._body!.Rotation = Quaternion.Normalize(Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw) * node._body.Rotation);

        public override void Place(Vector3 position, float yaw)
        {
            node._body!.GlobalPosition = position;
            Turn(yaw);
        }

        public override bool RayCast(Vector3 from, Vector3 to, out RayHit3D hit)
        {
            hit = default;
            return node.GetWorld3D() is { DirectSpaceState: { } space } &&
                   space.RayCast(from, to, out hit, node._character?.CollisionMask ?? CollisionLayers.All, node._character);
        }

        public override void ReadForFeet()
        {
            _ = node._body!.GlobalPosition;
            node.GetWorld3D()?.PhysicsSpace?.FlushForQuery();
        }

        public override bool Camera(out Vector3 eye, out Frustum frustum)
        {
            if (node.Tree is { } tree && node.GetViewport() is { } viewport)
                return LocomotionCrowd.Of(tree).CameraOf(viewport, out eye, out frustum);
            (eye, frustum) = (default, default);
            return false;
        }

        public override void FootPlanted(Foot foot, Vector3 position, Vector3 normal) => node.FootPlanted?.Invoke(foot, position, normal);

        public override void GaitChanged(string style) => node.GaitChanged?.Invoke(style);

        public override void Stopped() => node.Stopped?.Invoke();

        public override void Arrived() => node.Arrived?.Invoke();

        public override void Blocked() => node.Blocked?.Invoke();

        public override void Fallen() => node.Fallen?.Invoke();

        public override void GotUp() => node.GotUp?.Invoke();
    }
}
