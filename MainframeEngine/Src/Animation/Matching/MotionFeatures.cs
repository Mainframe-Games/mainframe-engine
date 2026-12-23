using System.Numerics;

namespace MainframeEngine;

/// <summary>
/// How much each group of a <see cref="MotionDatabase"/>'s features counts in a search (G1g.4): each group is divided by
/// its spread over the database, then multiplied by its weight. The defaults are Holden's (Learned Motion Matching, 2020).
/// </summary>
public readonly record struct MotionFeatureWeights(
    float Trajectory = 1f,
    float Facing = 1.5f,
    float FootPosition = 0.75f,
    float FootVelocity = 1f,
    float HipVelocity = 1f)
{
    public static MotionFeatureWeights Default => new(1f, 1.5f, 0.75f, 1f, 1f);
}

/// <summary>
/// A motion database frame's features (G1g.4), in the character's root space (X left, Y up, Z forward, metres): where the
/// root will be and which way it will face at <see cref="TrajectoryFrames"/> frames ahead (XZ), both feet's positions and
/// velocities, and the hips' velocity. Pure maths on arrays, so it is the same in the build tool, the search and tests.
/// </summary>
public static class MotionFeatures
{
    /// <summary>Floats per frame.</summary>
    public const int Count = 27;

    /// <summary>The future trajectory samples, in frames at 60 Hz (1/3, 2/3 and 1 s).</summary>
    public static ReadOnlySpan<int> TrajectoryFrames => s_trajectoryFrames;

    // An array, not a span literal: a span of ints over static data allocates a field stub in unoptimised builds.
    private static readonly int[] s_trajectoryFrames = [20, 40, 60];

    /// <summary>The groups: first float and length.</summary>
    public static IReadOnlyList<(int Start, int Length)> Groups { get; } = [(0, 6), (6, 6), (12, 6), (18, 6), (24, 3)];

    /// <summary>The root's ground position (XZ) and yaw (degrees, 0 = +Z, positive turns left), from a canonical pose's hips.</summary>
    public static (Vector2 Position, float Yaw) RootOf(in HipsPose hips) => (new Vector2(hips.Offset.X, hips.Offset.Z), hips.Yaw);

    /// <summary>A vector from character space into the root space of a root facing <paramref name="yaw"/>.</summary>
    public static Vector3 ToRoot(Vector3 value, float yaw)
    {
        var (sin, cos) = MathF.SinCos(-yaw * (MathF.PI / 180f));
        // Yaw turns left: +Z towards +X.
        return new Vector3(value.X * cos + value.Z * sin, value.Y, -value.X * sin + value.Z * cos);
    }

    /// <summary>The unit direction (XZ) of a yaw.</summary>
    public static Vector2 Direction(float yaw)
    {
        var (sin, cos) = MathF.SinCos(yaw * (MathF.PI / 180f));
        return new Vector2(sin, cos);
    }

    /// <summary>
    /// The raw (not normalised) features of frame <paramref name="frame"/> of a clip whose frames' roots, feet and hips are
    /// given (character space, metres), at <paramref name="frameRate"/>. Trajectory samples past the clip's end use its last
    /// frame; velocities are central differences (one-sided at the ends).
    /// </summary>
    public static void Compute(int frame, ReadOnlySpan<Vector2> rootPositions, ReadOnlySpan<float> rootYaws, ReadOnlySpan<Vector3> leftFoot,
        ReadOnlySpan<Vector3> rightFoot, ReadOnlySpan<Vector3> hips, float frameRate, Span<float> into)
    {
        var count = rootPositions.Length;
        if (rootYaws.Length != count || leftFoot.Length != count || rightFoot.Length != count || hips.Length != count)
            throw new ArgumentException("Every per-frame span needs the same length.");
        if (into.Length < Count)
            throw new ArgumentException($"Needs {Count} floats.", nameof(into));
        var yaw = rootYaws[frame];
        var root = rootPositions[frame];
        var at = new Vector3(root.X, 0f, root.Y);
        var frames = TrajectoryFrames;
        for (var k = 0; k < frames.Length; k++)
        {
            var j = Math.Min(frame + frames[k], count - 1);
            var future = rootPositions[j] - root;
            var position = ToRoot(new Vector3(future.X, 0f, future.Y), yaw);
            into[k * 2] = position.X;
            into[k * 2 + 1] = position.Z;
            var facing = Direction(rootYaws[j]);
            var direction = ToRoot(new Vector3(facing.X, 0f, facing.Y), yaw);
            into[6 + k * 2] = direction.X;
            into[6 + k * 2 + 1] = direction.Z;
        }

        Write(into[12..], ToRoot(leftFoot[frame] - at, yaw));
        Write(into[15..], ToRoot(rightFoot[frame] - at, yaw));
        Write(into[18..], ToRoot(Velocity(leftFoot, frame, frameRate), yaw));
        Write(into[21..], ToRoot(Velocity(rightFoot, frame, frameRate), yaw));
        Write(into[24..], ToRoot(Velocity(hips, frame, frameRate), yaw));
    }

    /// <summary>The velocity at <paramref name="frame"/> by central difference (one-sided at the ends).</summary>
    public static Vector3 Velocity(ReadOnlySpan<Vector3> positions, int frame, float frameRate)
    {
        if (positions.Length < 2)
            return Vector3.Zero;
        var a = Math.Max(frame - 1, 0);
        var b = Math.Min(frame + 1, positions.Length - 1);
        return (positions[b] - positions[a]) * (frameRate / (b - a));
    }

    /// <summary>
    /// Each feature's mean and scale over <paramref name="raw"/> (<see cref="Count"/> floats per frame): a group's scale is its
    /// spread (the mean of its values' standard deviations) divided by its weight, so a normalised feature is
    /// <c>(raw − mean) / scale</c>.
    /// </summary>
    public static void Statistics(ReadOnlySpan<float> raw, MotionFeatureWeights weights, Span<float> mean, Span<float> scale)
    {
        if (raw.Length % Count != 0)
            throw new ArgumentException($"Needs {Count} floats per frame.", nameof(raw));
        var frames = raw.Length / Count;
        mean.Clear();
        Span<double> sum = stackalloc double[Count];
        Span<double> squares = stackalloc double[Count];
        for (var f = 0; f < frames; f++)
            for (var i = 0; i < Count; i++)
            {
                var v = raw[f * Count + i];
                sum[i] += v;
                squares[i] += (double)v * v;
            }

        Span<float> deviation = stackalloc float[Count];
        for (var i = 0; i < Count; i++)
        {
            var m = frames > 0 ? sum[i] / frames : 0.0;
            mean[i] = (float)m;
            deviation[i] = frames > 0 ? (float)Math.Sqrt(Math.Max(squares[i] / frames - m * m, 0.0)) : 0f;
        }

        Span<float> groupWeights = [weights.Trajectory, weights.Facing, weights.FootPosition, weights.FootVelocity, weights.HipVelocity];
        var groups = Groups;
        for (var g = 0; g < groups.Count; g++)
        {
            var (start, length) = groups[g];
            var spread = 0f;
            for (var i = start; i < start + length; i++)
                spread += deviation[i];
            spread /= length;
            // A group that never varies (a database of one straight walk's facings) keeps its units.
            var s = spread > 1e-6f ? spread : 1f;
            var w = groupWeights[g] > 0f ? groupWeights[g] : 1e-6f;
            for (var i = start; i < start + length; i++)
                scale[i] = s / w;
        }
    }

    private static void Write(Span<float> into, Vector3 value)
    {
        into[0] = value.X;
        into[1] = value.Y;
        into[2] = value.Z;
    }
}
