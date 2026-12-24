using System.Numerics;

namespace MainframeEngine.Tests.Scene;

public sealed class TransformTests
{
    private const float Eps = 1e-4f;

    private static void AssertNear(Vector3 expected, Vector3 actual, float eps = Eps)
    {
        Assert.True(Vector3.Distance(expected, actual) < eps, $"expected {expected}, got {actual}");
    }

    private static void AssertNear(in Matrix4x4 expected, in Matrix4x4 actual, float eps = Eps)
    {
        for (var r = 0; r < 4; r++)
            for (var c = 0; c < 4; c++)
                Assert.True(MathF.Abs(expected[r, c] - actual[r, c]) < eps, $"[{r},{c}] expected {expected[r, c]}, got {actual[r, c]}");
    }

    [Theory]
    [InlineData(90, 0, 0)]
    [InlineData(10, 20, 30)]
    [InlineData(-45, 170, 5)]
    [InlineData(0, 90, 0)]
    [InlineData(30, -90, 60)]
    [InlineData(123, 45, -67)]
    public void EulerDegreesMatchTheLegacyXThenYThenZMatrices(float x, float y, float z)
    {
        // The first engine built Rx × Ry × Rz from Euler degrees; scenes must keep their look.
        var legacy = Matrix4x4.CreateRotationX(float.DegreesToRadians(x))
                     * Matrix4x4.CreateRotationY(float.DegreesToRadians(y))
                     * Matrix4x4.CreateRotationZ(float.DegreesToRadians(z));
        var q = EulerAngles.ToQuaternion(new Vector3(x, y, z));
        AssertNear(legacy, Matrix4x4.CreateFromQuaternion(q));

        // Decomposing gives an equivalent triple (not necessarily the same numbers).
        var roundTrip = EulerAngles.ToQuaternion(EulerAngles.FromQuaternion(q));
        AssertNear(legacy, Matrix4x4.CreateFromQuaternion(roundTrip));
    }

    [Fact]
    public void Transform3DMathIsConsistent()
    {
        var a = Transform3D.FromTrs(new Vector3(1, 2, 3), Quaternion.CreateFromYawPitchRoll(0.3f, 0.2f, 0.1f), new Vector3(1, 2, 3));
        var b = Transform3D.FromTrs(new Vector3(-4, 0, 1), Quaternion.CreateFromAxisAngle(Vector3.UnitX, 1f), Vector3.One);

        // Composition matches matrix multiplication in System.Numerics' row-vector order.
        AssertNear(b.ToMatrix4x4() * a.ToMatrix4x4(), (a * b).ToMatrix4x4());
        AssertNear(Matrix4x4.Identity, (a * a.AffineInverse()).ToMatrix4x4());
        AssertNear(Vector3.Transform(new Vector3(1, 1, 1), a.ToMatrix4x4()), a * new Vector3(1, 1, 1));
        Assert.Equal(a, Transform3D.FromMatrix4x4(a.ToMatrix4x4()));

        a.Decompose(out var t, out var r, out var s);
        AssertNear(new Vector3(1, 2, 3), t);
        AssertNear(new Vector3(1, 2, 3), s);
        AssertNear(a.ToMatrix4x4(), Transform3D.FromTrs(t, r, s).ToMatrix4x4());

        var looking = Transform3D.LookingAt(new Vector3(0, 0, 5), Vector3.Zero, Vector3.UnitY);
        AssertNear(-Vector3.UnitZ, -looking.Basis.Z);
        Assert.Throws<ArgumentException>(() => Transform3D.LookingAt(Vector3.One, Vector3.One, Vector3.UnitY));
        Assert.Throws<InvalidOperationException>(() => new Basis(Vector3.Zero, Vector3.UnitY, Vector3.UnitZ).Inverse());
    }

    [Fact]
    public void Transforms2DComposeAndInvert()
    {
        var turned = Transform2D.FromTrs(new Vector2(10, 0), MathF.PI / 2, Vector2.One) * Transform2D.FromTrs(new Vector2(1, 0), 0f, new Vector2(2, 2));
        AssertNear(new Vector2(10, 1), turned.Origin);
        Assert.Equal(MathF.PI / 2, turned.Rotation, 4);

        var t = Transform2D.FromTrs(new Vector2(3, 4), 0.5f, new Vector2(2, 3));
        var inv = t.AffineInverse() * t;
        Assert.Equal(1f, inv.X.X, 4);
        Assert.Equal(0f, inv.Origin.Y, 4);
        AssertNear(new Vector2(2, 3), t.Scale);

        static void AssertNear(Vector2 expected, Vector2 actual) => Assert.True(Vector2.Distance(expected, actual) < Eps, $"{expected}, {actual}");
    }

    [Fact]
    public void ASkewedTransform2DIsReadLikeGodotDoes()
    {
        // A cast-shadow shear: X stays the unit axis, Y leans to the left and shortens.
        var shear = new Transform2D(new Vector2(1, 0), new Vector2(-1.2f, 0.4f), new Vector2(5, 7));
        Assert.Equal(0f, shear.Rotation, 5);
        Assert.Equal(MathF.Atan2(1.2f, 0.4f), shear.Skew, 4); // Godot: acos(x̂·ŷ) − π/2
        Assert.Equal(new Vector2(1, new Vector2(-1.2f, 0.4f).Length()), shear.Scale);
        Assert.Equal(0f, Transform2D.Identity.Skew, 6);
    }
}
