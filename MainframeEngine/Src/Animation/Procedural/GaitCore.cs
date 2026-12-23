using System.Numerics;

namespace MainframeEngine;

/// <summary>A <see cref="GaitStyle"/>'s numbers at one speed and leg length (<see cref="GaitStyle.Evaluate"/>), blendable.</summary>
public struct GaitParameters
{
    /// <summary>The speed these are for (m/s).</summary>
    public float Speed;

    /// <summary>Cycles (two steps) per second.</summary>
    public float Cadence;

    /// <summary>Metres the body travels per cycle (two steps): <see cref="Speed"/> / <see cref="Cadence"/>.</summary>
    public float CycleLength;

    /// <summary>The fraction of a cycle a foot is down.</summary>
    public float DutyFactor;

    public float SwingHeight;
    public float HeelStrikePitch;
    public float ToeOffPitch;
    public float TrackWidth;
    public float ToeOut;
    public float PelvisDrop;
    public float Bob;
    public float Sway;
    public float PelvisYaw;
    public float PelvisRoll;

    /// <summary>The body's forward tilt from speed and slope (degrees), before acceleration.</summary>
    public float ForwardTilt;

    public float SpineCounter;
    public float LeanMax;
    public float ArmSwing;
    public float ArmSpread;
    public float ElbowBend;
    public float HeadStabilisation;
    public float Asymmetry;

    /// <summary>
    /// Uneven step timing with nothing else of a limp (a share of the cycle): the right foot touches down this much later
    /// than half a cycle after the left, so the left's stance is this much longer and the right's this much shorter
    /// (negative: the other way). A matched clip's own timing (<see cref="MotionDatabase.StepAsymmetry"/>).
    /// </summary>
    public float StrikeShift;

    /// <summary><paramref name="a"/> blended towards <paramref name="b"/> by <paramref name="t"/> (0–1), every number linearly.</summary>
    public static GaitParameters Lerp(in GaitParameters a, in GaitParameters b, float t)
    {
        static float L(float x, float y, float t) => x + (y - x) * t;
        return new GaitParameters
        {
            Speed = L(a.Speed, b.Speed, t),
            Cadence = L(a.Cadence, b.Cadence, t),
            CycleLength = L(a.CycleLength, b.CycleLength, t),
            DutyFactor = L(a.DutyFactor, b.DutyFactor, t),
            SwingHeight = L(a.SwingHeight, b.SwingHeight, t),
            HeelStrikePitch = L(a.HeelStrikePitch, b.HeelStrikePitch, t),
            ToeOffPitch = L(a.ToeOffPitch, b.ToeOffPitch, t),
            TrackWidth = L(a.TrackWidth, b.TrackWidth, t),
            ToeOut = L(a.ToeOut, b.ToeOut, t),
            PelvisDrop = L(a.PelvisDrop, b.PelvisDrop, t),
            Bob = L(a.Bob, b.Bob, t),
            Sway = L(a.Sway, b.Sway, t),
            PelvisYaw = L(a.PelvisYaw, b.PelvisYaw, t),
            PelvisRoll = L(a.PelvisRoll, b.PelvisRoll, t),
            ForwardTilt = L(a.ForwardTilt, b.ForwardTilt, t),
            SpineCounter = L(a.SpineCounter, b.SpineCounter, t),
            LeanMax = L(a.LeanMax, b.LeanMax, t),
            ArmSwing = L(a.ArmSwing, b.ArmSwing, t),
            ArmSpread = L(a.ArmSpread, b.ArmSpread, t),
            ElbowBend = L(a.ElbowBend, b.ElbowBend, t),
            HeadStabilisation = L(a.HeadStabilisation, b.HeadStabilisation, t),
            Asymmetry = L(a.Asymmetry, b.Asymmetry, t),
            StrikeShift = L(a.StrikeShift, b.StrikeShift, t),
        };
    }
}

/// <summary>The body's motion a gait step reads (character space: forward is the direction of travel).</summary>
/// <param name="Speed">Horizontal speed (m/s).</param>
/// <param name="ForwardAcceleration">Along the direction of travel (m/s²; negative when slowing).</param>
/// <param name="YawRate">Turning rate (radians per second; positive turns left).</param>
public readonly record struct GaitMotion(float Speed, float ForwardAcceleration, float YawRate);

/// <summary>One foot's place in the cycle.</summary>
public struct FootTiming
{
    /// <summary>The foot is down.</summary>
    public bool InStance;

    /// <summary>0 at touch-down to 1 at lift-off (0 in swing).</summary>
    public float StanceProgress;

    /// <summary>0 at lift-off to 1 at touch-down (0 in stance).</summary>
    public float SwingProgress;

    /// <summary>Seconds this foot is down per cycle, at the current cadence.</summary>
    public float StanceTime;

    /// <summary>Seconds this foot swings per cycle.</summary>
    public float SwingTime;

    /// <summary>Height of the swinging foot above its path from lift-off to landing (m).</summary>
    public float Lift;

    /// <summary>The foot's pitch against the ground (degrees; positive lifts the toes, negative the heel).</summary>
    public float Pitch;

    /// <summary>How stiff the knee stays in stance (0–1; the hurt leg of a limp).</summary>
    public float KneeStiffness;

    /// <summary>The foot touched down during this step.</summary>
    public bool Landed;

    /// <summary>The foot lifted off during this step.</summary>
    public bool Lifted;
}

/// <summary>What a gait step produces: feet timing and the body's angles (degrees; canonical conventions, positive yaw turns left, positive roll leans left).</summary>
public struct GaitSample
{
    public float Phase;
    public FootTiming Left;
    public FootTiming Right;

    /// <summary>The pelvis above its mean height (m).</summary>
    public float PelvisBob;

    /// <summary>The pelvis to the left (m).</summary>
    public float PelvisSway;

    public float PelvisYaw;
    public float PelvisRoll;

    /// <summary>The body's forward lean: tilt from speed and slope plus atan(a / g) of the forward acceleration, clamped.</summary>
    public float LeanPitch;

    /// <summary>The body's lean into a turn: atan(a / g) of the centripetal acceleration, clamped; positive leans left.</summary>
    public float LeanRoll;

    /// <summary>The chest's twist against the pelvis.</summary>
    public float ChestYaw;

    /// <summary>Shoulder flex (positive swings the arm forward).</summary>
    public float LeftArmFlex;

    public float RightArmFlex;
    public float ArmSpread;
    public float ElbowBend;
    public float HeadStabilisation;

    /// <summary>The timing of <paramref name="foot"/>.</summary>
    public readonly FootTiming Of(Foot foot) => foot == Foot.Left ? Left : Right;
}

/// <summary>
/// The gait's clock and shape (G1g): pure maths over structs, no nodes. A cycle is two steps: the left foot touches down at
/// phase 0, the right half a cycle later (later still for a limp favouring the right). The phase advances by the cadence;
/// changing style or speed changes the rate, never the phase, so walk and run blend without a pop. Parameters approach the
/// target ones over <see cref="BlendTime"/>. Allocates nothing.
/// </summary>
public struct GaitCore
{
    /// <summary>How fast the parameters follow a new target (seconds, the time constant).</summary>
    public const float BlendTime = 0.15f;

    private const float Gravity = 9.81f;
    private const float Degrees = 180f / MathF.PI;

    /// <summary>The most <see cref="GaitParameters.StrikeShift"/> changes, in cycles per cycle: each foot's own clock keeps running forwards.</summary>
    private const float ShiftRate = 0.3f;

    private bool _started;
    private FootTiming _left;
    private FootTiming _right;

    /// <summary>Where in the cycle (0–1).</summary>
    public float Phase;

    /// <summary>The parameters in use (blended towards each step's target).</summary>
    public GaitParameters Current;

    /// <summary>
    /// Advances the cycle by <paramref name="delta"/> seconds towards <paramref name="target"/>, for a body moving as
    /// <paramref name="motion"/>, with a limp's asymmetry favouring <paramref name="hurtLeg"/>.
    /// </summary>
    public GaitSample Step(in GaitParameters target, float delta, in GaitMotion motion, Foot hurtLeg = Foot.Right)
    {
        if (!_started)
        {
            Current = target;
            _started = true;
            _left = default;
            _right = default;
            Evaluate(Phase, hurtLeg, ref _left, ref _right, firstStep: true);
        }
        else
        {
            // The strikes move slower than the clock runs, or a foot that just landed would be asked to swing again.
            var shift = Current.StrikeShift;
            var most = ShiftRate * Current.Cadence * MathF.Max(delta, 0f);
            Current = GaitParameters.Lerp(Current, target, 1f - MathF.Exp(-MathF.Max(delta, 0f) / BlendTime));
            Current.StrikeShift = shift + Math.Clamp(Current.StrikeShift - shift, -most, most);
        }

        Phase += Current.Cadence * MathF.Max(delta, 0f);
        Phase -= MathF.Floor(Phase);
        return Sample(motion, hurtLeg);
    }

    /// <summary>Restarts the clock at <paramref name="phase"/>: the next step takes its parameters as they are, without a blend.</summary>
    public void Reset(float phase = 0f)
    {
        _started = false;
        Phase = phase - MathF.Floor(phase);
    }

    private GaitSample Sample(in GaitMotion motion, Foot hurtLeg)
    {
        ref readonly var p = ref Current;
        var sample = new GaitSample { Phase = Phase };
        Evaluate(Phase, hurtLeg, ref _left, ref _right, firstStep: false);
        sample.Left = _left;
        sample.Right = _right;

        var leftMid = StrikeOf(Foot.Left, hurtLeg) + LeftStance(hurtLeg) * 0.5f;
        var tau = 2f * MathF.PI;

        // Walk: highest at mid-stance; run: highest in flight.
        var bobSign = p.DutyFactor >= 0.5f ? 1f : -1f;
        sample.PelvisBob = bobSign * 0.5f * p.Bob * MathF.Cos(2f * tau * (Phase - leftMid));
        sample.PelvisSway = p.Sway * MathF.Cos(tau * (Phase - leftMid));
        // The left leg forward at its strike (phase 0) turns the pelvis right.
        sample.PelvisYaw = -p.PelvisYaw * MathF.Cos(tau * Phase);
        // The pelvis drops on the swing side (right swings while the left stands).
        sample.PelvisRoll = -p.PelvisRoll * MathF.Cos(tau * (Phase - leftMid));
        if (p.Asymmetry > 0f)
        {
            var hurt = hurtLeg == Foot.Left ? sample.Left : sample.Right;
            if (hurt.InStance)
                sample.PelvisRoll += (hurtLeg == Foot.Left ? 1f : -1f) * p.Asymmetry * p.PelvisRoll * MathF.Sin(MathF.PI * hurt.StanceProgress);
        }

        var forwardLean = MathF.Atan(motion.ForwardAcceleration / Gravity) * Degrees + p.ForwardTilt;
        sample.LeanPitch = Math.Clamp(forwardLean, -p.LeanMax, p.LeanMax);
        var centripetal = motion.Speed * motion.YawRate;
        sample.LeanRoll = Math.Clamp(MathF.Atan(centripetal / Gravity) * Degrees, -p.LeanMax, p.LeanMax);

        sample.ChestYaw = -sample.PelvisYaw * p.SpineCounter;
        sample.LeftArmFlex = -p.ArmSwing * MathF.Cos(tau * Phase);
        sample.RightArmFlex = p.ArmSwing * MathF.Cos(tau * Phase);
        sample.ArmSpread = p.ArmSpread;
        sample.ElbowBend = p.ElbowBend;
        sample.HeadStabilisation = p.HeadStabilisation;
        return sample;
    }

    // Where each foot touches down in the cycle. A limp moves the hurt foot's strike so its stance is shorter: the left
    // strikes at 0, the right at 0.5 + 0.25·a when the right is hurt (0.5 − 0.25·a when the left is), plus StrikeShift.
    private readonly float StrikeOf(Foot foot, Foot hurtLeg)
    {
        if (foot == Foot.Left)
            return 0f;
        var shift = 0.25f * Current.Asymmetry;
        return Math.Clamp((hurtLeg == Foot.Right ? 0.5f + shift : 0.5f - shift) + Current.StrikeShift, 0.25f, 0.75f);
    }

    // Stance fractions: each foot is down from its strike until the other's strike plus the double support (duty − 0.5,
    // negative for a run's flight).
    private readonly float LeftStance(Foot hurtLeg) => Math.Clamp(StrikeOf(Foot.Right, hurtLeg) + Current.DutyFactor - 0.5f, 0.05f, 0.95f);

    private readonly float RightStance(Foot hurtLeg) => Math.Clamp(1f - StrikeOf(Foot.Right, hurtLeg) + Current.DutyFactor - 0.5f, 0.05f, 0.95f);

    private readonly void Evaluate(float phase, Foot hurtLeg, ref FootTiming left, ref FootTiming right, bool firstStep)
    {
        TimeFoot(phase, StrikeOf(Foot.Left, hurtLeg), LeftStance(hurtLeg), hurtLeg == Foot.Left, ref left, firstStep);
        TimeFoot(phase, StrikeOf(Foot.Right, hurtLeg), RightStance(hurtLeg), hurtLeg == Foot.Right, ref right, firstStep);
    }

    private readonly void TimeFoot(float phase, float strike, float stance, bool hurt, ref FootTiming foot, bool firstStep)
    {
        ref readonly var p = ref Current;
        var local = phase - strike;
        local -= MathF.Floor(local);
        var wasInStance = foot.InStance;
        var cycle = p.Cadence > 1e-5f ? 1f / p.Cadence : 0f;
        foot.StanceTime = stance * cycle;
        foot.SwingTime = (1f - stance) * cycle;
        foot.InStance = local < stance;
        foot.Landed = !firstStep && foot.InStance && !wasInStance;
        foot.Lifted = !firstStep && !foot.InStance && wasInStance;
        if (foot.InStance)
        {
            var t = local / stance;
            foot.StanceProgress = t;
            foot.SwingProgress = 0f;
            foot.Lift = 0f;
            // Heel strike → flat by 15 % → flat → heel up from 70 % to toe-off.
            foot.Pitch = t < 0.15f ? p.HeelStrikePitch * (1f - t / 0.15f)
                : t > 0.7f ? -p.ToeOffPitch * ((t - 0.7f) / 0.3f)
                : 0f;
            foot.KneeStiffness = hurt ? p.Asymmetry : 0f;
        }
        else
        {
            var t = (local - stance) / (1f - stance);
            foot.StanceProgress = 0f;
            foot.SwingProgress = t;
            foot.Lift = p.SwingHeight * MathF.Sin(MathF.PI * t);
            // From the heel up at toe-off, level at mid-swing, toes up for the strike.
            foot.Pitch = t < 0.5f ? -p.ToeOffPitch * (1f - t / 0.5f) : p.HeelStrikePitch * ((t - 0.5f) / 0.5f);
            foot.KneeStiffness = 0f;
        }
    }

    /// <summary>
    /// Where a foot lifting off now should land (world, on the body's height): beside where the hips will be at its
    /// mid-stance, <paramref name="timeToLand"/> plus half of <paramref name="stanceTime"/> seconds on the body's current arc
    /// (speed and yaw rate held), <paramref name="lateral"/> metres to the left of the direction of travel then (negative:
    /// right). On a turn the foot so lands on the arc the hips follow over it, not on the straight line ahead of the touch-down
    /// (which crosses the legs). <paramref name="facing"/> gives the direction when the body is still.
    /// </summary>
    public static Vector3 PredictLanding(Vector3 position, Vector3 velocity, float yawRate, float timeToLand, float stanceTime,
        float lateral, Vector3 facing)
    {
        velocity.Y = 0f;
        var speed = velocity.Length();
        var direction = speed > 1e-4f ? velocity / speed : Flat(facing);
        var left = Vector3.Cross(Vector3.UnitY, direction);
        var time = timeToLand + 0.5f * stanceTime;
        var turn = yawRate * time;
        var (sin, cos) = MathF.SinCos(turn);
        Vector3 travel;
        if (MathF.Abs(yawRate) < 1e-4f)
            travel = velocity * time;
        else
            travel = (velocity * sin + Vector3.Cross(Vector3.UnitY, velocity) * (1f - cos)) / yawRate;
        var heading = direction * cos + left * sin;
        var headingLeft = Vector3.Cross(Vector3.UnitY, heading);
        return position + travel + headingLeft * lateral;
    }

    private static Vector3 Flat(Vector3 v)
    {
        v.Y = 0f;
        return v.LengthSquared() > 1e-8f ? Vector3.Normalize(v) : Vector3.UnitZ;
    }
}
