using System.Numerics;
using MainframeEngine;
using MainframeEngine.Ecs;

namespace Beach;

/// <summary>Follows the bodies of <see cref="Flotsam"/> and checks that the waves carry them in, leave them on the sand and take them up again.</summary>
internal sealed class FlotsamTrial(int count)
{
    private enum Phase
    {
        Waiting,
        Afloat,
        Stranded,
        LiftedAgain,
    }

    // Metres between it and the sand.
    private const float Clear = 0.04f;

    // Of its radius: water that lifts nothing. It may still roll in it.
    private const float Film = 0.5f;

    private const float Rest = 1f;

    private readonly Phase[] _phases = new Phase[count];
    private readonly float[] _resting = new float[count];
    private float _farthest;

    /// <summary>Once in every physics step for each body.</summary>
    public void Follow(in Floater floater, in LocalTransform place, ReadOnlySpan<Vector4> probes, float delta)
    {
        var at = place.Translation;
        var bed = Shores.Bed(Shore.Beach, float.PositiveInfinity, at.X, at.Z);
        var wet = false;
        foreach (var probe in probes)
            wet |= probe.Y > Film * floater.Radius;
        ref var phase = ref _phases[floater.Index];
        ref var resting = ref _resting[floater.Index];
        var afloat = wet && at.Y - floater.Radius > bed + Clear;
        resting = !wet && at.Y - floater.Radius < bed + Clear ? resting + delta : 0f;
        phase = phase switch
        {
            Phase.Waiting when afloat => Phase.Afloat,
            Phase.Afloat when resting > Rest => Phase.Stranded,
            Phase.Stranded when afloat => Phase.LiftedAgain,
            _ => phase,
        };
        if (phase == Phase.Stranded)
            _farthest = MathF.Max(_farthest, at.X);
        RunReport.Check("everything stays in the cove", float.IsFinite(at.X) && at.Y > bed - 0.2f && MathF.Abs(at.X) < 32f && MathF.Abs(at.Z) < 32f);
    }

    public void Report(float seconds)
    {
        const float Settled = 110f;
        var (afloat, stranded, lifted) = (0, 0, 0);
        foreach (var phase in _phases)
        {
            afloat += phase >= Phase.Afloat ? 1 : 0;
            stranded += phase >= Phase.Stranded ? 1 : 0;
            lifted += phase >= Phase.LiftedAgain ? 1 : 0;
        }

        RunReport.Value("bodies that floated", afloat);
        RunReport.Value("bodies that stranded", stranded);
        RunReport.Value("bodies lifted again", lifted);
        RunReport.Value("farthest one stranded, x in m", _farthest);
        if (seconds < Settled)
            return;
        RunReport.Check("everything floats", afloat == _phases.Length);
        RunReport.Check("waves leave things on the sand", stranded > 0);
        RunReport.Check("a larger wave takes them up again", lifted > 0);
    }
}
