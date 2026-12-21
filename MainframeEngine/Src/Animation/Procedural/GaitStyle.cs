namespace MainframeEngine;

/// <summary>A side of the body, for feet and legs.</summary>
public enum Foot : byte
{
    Left,
    Right,
}

/// <summary>The built-in gait styles (G1g).</summary>
public enum Gait : byte
{
    Walk,
    Run,
    Sneak,
    Limp,
}

/// <summary>
/// How a procedural gait moves (G1g, <c>docs/design/future/procedural-animation.md</c>): numbers in metres, degrees and
/// seconds for a <see cref="ReferenceLegLength"/> leg, scaled to each rig by Froude similarity (speeds by √(leg / reference),
/// cadence by √(reference / leg), lengths by leg / reference), so one style fits a child and an adult. A cycle is two steps.
/// </summary>
/// <remarks>
/// Cadence follows speed as <c>Cadence · (speed / DefaultSpeed)^CadenceExponent</c> (people lengthen their stride and quicken
/// their steps together); the cycle length is speed / cadence, so the two always multiply to the speed. The duty factor
/// (the fraction of a cycle a foot is down: above 0.5 a walk with double support, below a run with a flight phase) goes
/// linearly from <see cref="DutyFactorAtMin"/> to <see cref="DutyFactorAtMax"/> across the speed range.
/// </remarks>
[EditorIcon("walk", Family = EditorIconFamily.Resource)]
public sealed class GaitStyle : Resource
{
    /// <summary>The leg length (hip to ankle, metres) the style's numbers are for.</summary>
    public const float ReferenceLegLength = 0.9f;

    // ── Speed and timing ────────────────────────────────────────────────────

    /// <summary>The slowest speed the style is for (m/s); below it <c>AutoGait</c> picks a slower style.</summary>
    [ExportGroup("Speed")]
    [Export(Range = "0,10,0.05")] public float MinSpeed { get; set; } = 0.5f;

    /// <summary>The fastest speed the style is for (m/s).</summary>
    [Export(Range = "0,12,0.05")] public float MaxSpeed { get; set; } = 2.2f;

    /// <summary>The speed asked for when game code sets none (m/s).</summary>
    [Export(Range = "0,10,0.05")] public float DefaultSpeed { get; set; } = 1.4f;

    /// <summary>Cycles (two steps) per second at <see cref="DefaultSpeed"/>.</summary>
    [Export(Range = "0.2,3,0.01")] public float Cadence { get; set; } = 0.92f;

    /// <summary>How cadence grows with speed: 0 keeps it fixed (only the stride changes), 1 keeps the stride fixed.</summary>
    [Export(Range = "0,1,0.01")] public float CadenceExponent { get; set; } = 0.45f;

    /// <summary>The duty factor at <see cref="MinSpeed"/>.</summary>
    [Export(Range = "0.2,0.9,0.01")] public float DutyFactorAtMin { get; set; } = 0.66f;

    /// <summary>The duty factor at <see cref="MaxSpeed"/>.</summary>
    [Export(Range = "0.2,0.9,0.01")] public float DutyFactorAtMax { get; set; } = 0.58f;

    // ── Feet ────────────────────────────────────────────────────────────────

    /// <summary>How high a swinging foot lifts at mid-swing (m).</summary>
    [ExportGroup("Feet")]
    [Export(Range = "0,0.5,0.005")] public float SwingHeight { get; set; } = 0.09f;

    /// <summary>The toes' lift at heel strike (degrees).</summary>
    [Export(Range = "0,45,0.5")] public float HeelStrikePitch { get; set; } = 15f;

    /// <summary>The heel's lift at toe-off (degrees).</summary>
    [Export(Range = "0,60,0.5")] public float ToeOffPitch { get; set; } = 25f;

    /// <summary>Between the two feet's centre lines (m).</summary>
    [Export(Range = "0,0.6,0.005")] public float TrackWidth { get; set; } = 0.18f;

    /// <summary>The feet turned out from the direction of travel (degrees).</summary>
    [Export(Range = "-20,30,0.5")] public float ToeOut { get; set; } = 6f;

    // ── Pelvis ──────────────────────────────────────────────────────────────

    /// <summary>The pelvis below the height that straightens the legs (m): how bent the knees stay.</summary>
    [ExportGroup("Pelvis")]
    [Export(Range = "0,0.4,0.005")] public float PelvisDrop { get; set; } = 0.02f;

    /// <summary>The pelvis's rise and fall, twice per cycle (m, peak to peak).</summary>
    [Export(Range = "0,0.2,0.002")] public float Bob { get; set; } = 0.035f;

    /// <summary>The pelvis's side to side shift over the stance foot, once per cycle (m, each way).</summary>
    [Export(Range = "0,0.15,0.002")] public float Sway { get; set; } = 0.025f;

    /// <summary>The pelvis's turn with the forward leg (degrees, each way).</summary>
    [Export(Range = "0,30,0.5")] public float PelvisYaw { get; set; } = 6f;

    /// <summary>The pelvis's drop on the swing side (degrees, each way).</summary>
    [Export(Range = "0,20,0.5")] public float PelvisRoll { get; set; } = 4f;

    /// <summary>The body's forward tilt per m/s (degrees).</summary>
    [Export(Range = "0,15,0.1")] public float ForwardTilt { get; set; } = 2f;

    // ── Upper body ──────────────────────────────────────────────────────────

    /// <summary>The chest's turn against the pelvis, as a fraction of the pelvis's yaw (1 = the shoulders stay square).</summary>
    [ExportGroup("Upper body")]
    [Export(Range = "0,2,0.01")] public float SpineCounter { get; set; } = 1.4f;

    /// <summary>The most the body leans into acceleration and turns (degrees).</summary>
    [Export(Range = "0,45,0.5")] public float LeanMax { get; set; } = 18f;

    /// <summary>The arms' swing at the shoulder at <see cref="DefaultSpeed"/> (degrees, each way).</summary>
    [Export(Range = "0,90,0.5")] public float ArmSwing { get; set; } = 22f;

    /// <summary>The arms out from the sides (degrees), so they clear the hips.</summary>
    [Export(Range = "0,90,0.5")] public float ArmSpread { get; set; } = 8f;

    /// <summary>The elbows' bend at rest (degrees).</summary>
    [Export(Range = "0,150,0.5")] public float ElbowBend { get; set; } = 12f;

    /// <summary>The elbows' extra bend per m/s (degrees).</summary>
    [Export(Range = "0,60,0.5")] public float ElbowBendPerSpeed { get; set; } = 6f;

    /// <summary>How much the head holds its facing and level against the body's motion (0–1).</summary>
    [Export(Range = "0,1,0.01")] public float HeadStabilisation { get; set; } = 0.8f;

    // ── Slopes ──────────────────────────────────────────────────────────────

    /// <summary>Extra forward lean per degree of incline (degrees per degree).</summary>
    [ExportGroup("Slopes")]
    [Export(Range = "0,2,0.01")] public float UphillLean { get; set; } = 0.5f;

    /// <summary>The stride's change per degree of incline (fraction per degree; negative shortens).</summary>
    [Export(Range = "-0.05,0.05,0.001")] public float UphillStride { get; set; } = -0.01f;

    /// <summary>Backward lean per degree of decline (degrees per degree).</summary>
    [Export(Range = "0,2,0.01")] public float DownhillLean { get; set; } = 0.3f;

    /// <summary>The stride's change per degree of decline (fraction per degree; negative shortens).</summary>
    [Export(Range = "-0.05,0.05,0.001")] public float DownhillStride { get; set; } = -0.008f;

    // ── Limits ──────────────────────────────────────────────────────────────

    /// <summary>How fast the body speeds up (m/s²), when the locomotion drives it.</summary>
    [ExportGroup("Limits")]
    [Export(Range = "0.1,20,0.1")] public float Acceleration { get; set; } = 2.5f;

    /// <summary>How fast the body slows (m/s²).</summary>
    [Export(Range = "0.1,30,0.1")] public float Deceleration { get; set; } = 4f;

    /// <summary>How fast the body turns while moving (degrees per second).</summary>
    [Export(Range = "10,1080,1")] public float TurnRate { get; set; } = 150f;

    /// <summary>The largest turn of one step when turning on the spot (degrees).</summary>
    [Export(Range = "5,180,1")] public float TurnStepAngle { get; set; } = 45f;

    /// <summary>
    /// The highest step the gait climbs (m, for a leg of <see cref="ReferenceLegLength"/>; scales with the leg): kerbs and
    /// stairs up to it are stepped onto, a higher one stops the body before it (the node's <c>Blocked</c>).
    /// </summary>
    [Export(Range = "0,1,0.01")] public float StepHeight { get; set; } = 0.35f;

    /// <summary>
    /// How much the hurt leg is favoured (0–1; the node's <c>HurtLeg</c>): at 1 its stance is under half the other's, so
    /// the healthy leg's step is short and quick, the hurt knee stays stiff in stance and the pelvis dips onto it.
    /// </summary>
    [ExportGroup("Limp")]
    [Export(Range = "0,1,0.01")] public float Asymmetry { get; set; }

    /// <summary>A new copy of a built-in style.</summary>
    public static GaitStyle Create(Gait gait) => gait switch
    {
        Gait.Run => new GaitStyle
        {
            ResourceName = "run",
            MinSpeed = 2.2f,
            MaxSpeed = 7f,
            DefaultSpeed = 3.5f,
            Cadence = 1.4f,
            CadenceExponent = 0.3f,
            DutyFactorAtMin = 0.42f,
            DutyFactorAtMax = 0.3f,
            SwingHeight = 0.2f,
            HeelStrikePitch = 8f,
            ToeOffPitch = 35f,
            TrackWidth = 0.1f,
            ToeOut = 3f,
            PelvisDrop = 0.06f,
            Bob = 0.06f,
            Sway = 0.012f,
            PelvisYaw = 9f,
            PelvisRoll = 3f,
            ForwardTilt = 2.5f,
            SpineCounter = 1.5f,
            LeanMax = 24f,
            ArmSwing = 40f,
            ArmSpread = 10f,
            ElbowBend = 80f,
            ElbowBendPerSpeed = 2f,
            Acceleration = 5f,
            Deceleration = 7f,
            TurnRate = 300f,
        },
        Gait.Sneak => new GaitStyle
        {
            ResourceName = "sneak",
            MinSpeed = 0.2f,
            MaxSpeed = 1.2f,
            DefaultSpeed = 0.8f,
            Cadence = 0.7f,
            CadenceExponent = 0.5f,
            DutyFactorAtMin = 0.75f,
            DutyFactorAtMax = 0.66f,
            SwingHeight = 0.07f,
            HeelStrikePitch = 5f,
            ToeOffPitch = 15f,
            TrackWidth = 0.24f,
            PelvisDrop = 0.14f,
            Bob = 0.015f,
            Sway = 0.03f,
            PelvisYaw = 4f,
            ForwardTilt = 12f,
            ArmSwing = 8f,
            ArmSpread = 14f,
            ElbowBend = 45f,
            ElbowBendPerSpeed = 0f,
            Acceleration = 1.5f,
            Deceleration = 3f,
            TurnRate = 180f,
        },
        Gait.Limp => new GaitStyle
        {
            ResourceName = "limp",
            MinSpeed = 0.2f,
            MaxSpeed = 1.2f,
            DefaultSpeed = 0.8f,
            Cadence = 0.75f,
            DutyFactorAtMin = 0.68f,
            DutyFactorAtMax = 0.62f,
            SwingHeight = 0.06f,
            Bob = 0.05f,
            Sway = 0.04f,
            PelvisRoll = 6f,
            ArmSwing = 10f,
            ArmSpread = 14f,
            Acceleration = 1.2f,
            TurnRate = 150f,
            StepHeight = 0.2f,
            Asymmetry = 0.6f,
        },
        _ => new GaitStyle { ResourceName = "walk" },
    };

    /// <summary>
    /// The style's numbers at <paramref name="speed"/> (m/s) for a leg of <paramref name="legLength"/> metres, with the
    /// stride changed by <paramref name="incline"/> (degrees; positive uphill). Allocates nothing.
    /// </summary>
    public GaitParameters Evaluate(float speed, float legLength, float incline = 0f)
    {
        var scale = legLength > 1e-3f ? legLength / ReferenceLegLength : 1f;
        var speedScale = MathF.Sqrt(scale);
        // Work in the reference body: a scaled rig at speed v moves like the reference at v / √scale.
        var reference = MathF.Max(speed, 0f) / speedScale;
        var defaultSpeed = MathF.Max(DefaultSpeed, 1e-3f);
        var cadence = Cadence * MathF.Pow(MathF.Max(reference, 0.05f * defaultSpeed) / defaultSpeed, CadenceExponent);
        var span = MaxSpeed - MinSpeed;
        var t = span > 1e-4f ? Math.Clamp((reference - MinSpeed) / span, 0f, 1f) : 0f;
        var duty = DutyFactorAtMin + (DutyFactorAtMax - DutyFactorAtMin) * t;

        // A slope changes the stride; the cadence takes up the difference so stride × cadence stays the speed.
        var strideFactor = 1f + (incline >= 0f ? UphillStride * incline : DownhillStride * -incline);
        strideFactor = Math.Clamp(strideFactor, 0.4f, 1.6f);
        cadence /= strideFactor;
        var speedRatio = reference / defaultSpeed;

        return new GaitParameters
        {
            Speed = speed,
            Cadence = cadence / speedScale,
            CycleLength = cadence > 1e-5f ? speed / (cadence / speedScale) : 0f,
            DutyFactor = Math.Clamp(duty, 0.05f, 0.95f),
            SwingHeight = SwingHeight * scale,
            HeelStrikePitch = HeelStrikePitch,
            ToeOffPitch = ToeOffPitch,
            TrackWidth = TrackWidth * scale,
            ToeOut = ToeOut,
            PelvisDrop = PelvisDrop * scale,
            Bob = Bob * scale * MathF.Min(speedRatio, 1.5f),
            Sway = Sway * scale,
            PelvisYaw = PelvisYaw * MathF.Min(speedRatio, 1.5f),
            PelvisRoll = PelvisRoll,
            ForwardTilt = ForwardTilt * reference + (incline >= 0f ? UphillLean * incline : -DownhillLean * -incline),
            SpineCounter = SpineCounter,
            LeanMax = LeanMax,
            ArmSwing = ArmSwing * MathF.Min(speedRatio, 1.5f),
            ArmSpread = ArmSpread,
            ElbowBend = ElbowBend + ElbowBendPerSpeed * reference,
            HeadStabilisation = HeadStabilisation,
            Asymmetry = Math.Clamp(Asymmetry, 0f, 1f),
        };
    }
}
