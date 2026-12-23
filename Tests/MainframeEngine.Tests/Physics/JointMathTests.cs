using System.Numerics;

namespace MainframeEngine.Tests.Physics;

/// <summary>The rotations joints report, and the hull a convex shape draws.</summary>
public sealed class JointMathTests
{
    [Theory]
    [InlineData(0.3f, -0.6f, 1.2f)]
    [InlineData(-2.5f, 1.2f, -0.1f)]
    [InlineData(0f, 0f, 3f)]
    [InlineData(1f, -1.5f, 0f)]
    public void TheEulerAnglesRecoverTheRotationTheyCameFrom(float x, float y, float z)
    {
        // Rx·Ry·Rz acting on column vectors: z applied first, then y, then x.
        var rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitX, x) * Quaternion.CreateFromAxisAngle(Vector3.UnitY, y) *
                       Quaternion.CreateFromAxisAngle(Vector3.UnitZ, z);
        var angles = JointMath.EulerXYZ(rotation);
        Assert.Equal(x, angles.X, 3);
        Assert.Equal(y, angles.Y, 3);
        Assert.Equal(z, angles.Z, 3);
    }

    [Theory]
    [InlineData(0f, 0f)]
    [InlineData(1.2f, 1.2f)]
    [InlineData(4f, MathF.Tau - 4f)] // the shorter way round
    public void TheAngleBetweenRotationsIsTheShortestTurn(float turn, float expected)
    {
        var from = Quaternion.Normalize(new Quaternion(0.1f, 0.2f, -0.3f, 0.9f));
        var to = Quaternion.CreateFromAxisAngle(Vector3.Normalize(new Vector3(1f, 2f, -1f)), turn) * from;
        Assert.Equal(expected, JointMath.AngleBetween(from, to), 3);
    }

    [Fact]
    public void TheHullOfPointsIsClosedAndHoldsThemAll()
    {
        // A box with points inside it, on its faces and edges, and twice at a corner: 12 triangles, the volume of the box.
        var points = new List<Vector3> { Vector3.Zero, new(0.5f, 0.2f, -0.3f), new(1f, 0f, 0f), new(1f, 2f, 0f), new(1f, 2f, 3f) };
        for (var i = 0; i < 8; i++)
            points.Add(new Vector3((i & 1) * 2 - 1, ((i >> 1 & 1) * 2 - 1) * 2, ((i >> 2) * 2 - 1) * 3));
        AssertHull([.. points], volume: 48f);

        var random = new Random(7);
        var ball = new Vector3[200];
        for (var i = 0; i < ball.Length; i++)
            ball[i] = Vector3.Normalize(new Vector3(random.NextSingle() - 0.5f, random.NextSingle() - 0.5f, random.NextSingle() - 0.5f));
        AssertHull(ball, volume: null);

        Assert.Empty(ConvexHull3D.Triangles([]));
        Assert.Empty(ConvexHull3D.Triangles([Vector3.Zero, Vector3.UnitX, Vector3.UnitZ, new(1f, 0f, 1f), new(3f, 0f, 2f)])); // flat
    }

    private static void AssertHull(Vector3[] points, float? volume)
    {
        var hull = ConvexHull3D.Triangles(points);
        var edges = new Dictionary<(Vector3, Vector3), int>();
        var six = 0f;
        for (var i = 0; i < hull.Length; i += 3)
        {
            var (a, b, c) = (hull[i], hull[i + 1], hull[i + 2]);
            var normal = Vector3.Normalize(Vector3.Cross(b - a, c - a));
            foreach (var point in points)
                Assert.True(Vector3.Dot(point - a, normal) < 1e-3f, $"{point} is outside");
            foreach (var edge in new[] { (a, b), (b, c), (c, a) })
                edges[edge] = edges.GetValueOrDefault(edge) + 1;
            six += Vector3.Dot(a, Vector3.Cross(b, c));
        }

        Assert.All(edges, edge => Assert.True(edge.Value == 1 && edges.ContainsKey((edge.Key.Item2, edge.Key.Item1)), $"{edge.Key} has no neighbour"));
        if (volume is { } expected)
            Assert.Equal(expected, six / 6f, 2);
    }
}
