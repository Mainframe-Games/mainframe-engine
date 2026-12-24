using System.Numerics;

namespace MainframeEngine.Tests.Physics;

/// <summary>What holds an active ragdoll's bodies to the clips (ADR 0235, ADR 0344): the pulls between two bodies, and towards a place.</summary>
public sealed class BoneDriveTests : IDisposable
{
    private readonly JoltWorld _world = new(new JoltWorldDesc { MaxBodies = 16 });
    private readonly List<JoltShape> _shapes = [];

    public void Dispose()
    {
        _world.Dispose();
        foreach (var shape in _shapes)
            shape.Dispose();
    }

    private uint AddBox(Vector3 position, float mass = 1f, float gravity = 0f, Vector3? size = null, Quaternion? rotation = null)
    {
        var shape = JoltShape.Box(size ?? new Vector3(0.3f));
        _shapes.Add(shape);
        var ids = new uint[1];
        _world.Add([new JoltBodyDesc { Shape = shape.Pointer, Position = position, Rotation = rotation ?? Quaternion.Identity, Motion = JoltMotion.Dynamic, Mass = mass, GravityFactor = gravity, Layer = 1, Mask = 0 }], ids);
        return ids[0];
    }

    private void Pin(uint first, Vector3 at1, uint second, Vector3 at2)
    {
        var joint = new JoltJointDesc { Body1 = first, Body2 = second, Frame1 = new JoltPlace(at1, Quaternion.Identity), Frame2 = new JoltPlace(at2, Quaternion.Identity) };
        joint.Linear.Lock();
        _world.AddJoint(joint);
    }

    private void RunSeconds(float seconds)
    {
        for (var i = 0; i < seconds * 60f; i++)
            Assert.Equal(JoltStepProblems.None, _world.Step(1f / 60f));
    }

    private JoltPose PoseOf(uint body)
    {
        var poses = new JoltPose[1];
        _world.ReadPoses([body], poses);
        return poses[0];
    }

    private static JointPull3D Turn(Quaternion target, float frequency, float damping, float maxTorque) =>
        new() { TargetRotation = target, AngularFrequency = frequency, AngularDampingRatio = damping, MaxTorque = maxTorque };

    private static JointPull3D Hold(Vector3 target) => Turn(Quaternion.Identity, 4f, 1f, 100f) with
    {
        TargetPosition = target,
        LinearFrequency = 4f,
        LinearDampingRatio = 1f,
        MaxForce = 1000f,
    };

    private static float AngleBetween(Quaternion a, Quaternion b) => float.RadiansToDegrees(JointMath.AngleBetween(b, a));

    [Fact]
    public void ADriveTurnsItsBodyOntoTheTargetRotation()
    {
        var box = AddBox(Vector3.Zero);
        var target = Quaternion.CreateFromAxisAngle(Vector3.Normalize(new Vector3(0, 1, 1)), 1.5f);
        JoltBackend3D.SetPull(_world.AddPull(MfJolt.NoBody, box), Turn(target, 4f, 1f, 100f));
        RunSeconds(2f);
        Assert.InRange(AngleBetween(PoseOf(box).Rotation, target), 0f, 2f);
        Assert.InRange(PoseOf(box).Position.Length(), 0f, 1e-3f); // the angular part pushes nothing
    }

    [Fact]
    public void AHoldKeepsItsBodyUpAgainstGravity()
    {
        var box = AddBox(new Vector3(0, 2, 0), gravity: 1f);
        JoltBackend3D.SetPull(_world.AddPull(MfJolt.NoBody, box), Hold(new Vector3(0, 2, 0)));
        RunSeconds(2f);
        // A soft hold sags by about g / ω² = 9.81 / (2π·4)² ≈ 1.6 cm.
        Assert.InRange(PoseOf(box).Position.Y, 1.97f, 1.995f);
    }

    [Theory]
    [InlineData(1f, 30f, 180f)]
    [InlineData(100f, 0f, 5f)]
    public void ADrivesMaxTorqueLimitsWhatItCanLift(float maxTorque, float minSag, float maxSag)
    {
        // A 1 kg, 0.5 m arm pinned at its end: holding it level takes 1 × 9.81 × 0.25 ≈ 2.5 N·m. A drive's stiffness is
        // the body's inertia (about its centre, 0.021 kg·m²) × ω²: at 10 Hz about 82 N·m/rad, a 1.7° sag.
        var arm = AddBox(new Vector3(0.25f, 1, 0), gravity: 1f, size: new Vector3(0.5f, 0.05f, 0.05f));
        Pin(MfJolt.NoBody, new Vector3(0, 1, 0), arm, new Vector3(-0.25f, 0, 0));
        JoltBackend3D.SetPull(_world.AddPull(MfJolt.NoBody, arm), Turn(Quaternion.Identity, 10f, 1f, maxTorque));
        RunSeconds(2f);
        Assert.InRange(AngleBetween(PoseOf(arm).Rotation, Quaternion.Identity), minSag, maxSag);
    }

    [Fact]
    public void ADrivesMotionDependsOnItsFrequencyNotTheMass()
    {
        var light = AddBox(Vector3.Zero, mass: 1f);
        var heavy = AddBox(new Vector3(3, 0, 0), mass: 10f);
        var target = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 1f);
        foreach (var body in new[] { light, heavy })
            JoltBackend3D.SetPull(_world.AddPull(MfJolt.NoBody, body), Turn(target, 2f, 0.5f, 1e6f));
        for (var i = 0; i < 30; i++)
        {
            _world.Step(1f / 60f);
            Assert.InRange(MathF.Abs(AngleBetween(PoseOf(light).Rotation, target) - AngleBetween(PoseOf(heavy).Rotation, target)), 0f, 0.5f);
        }

        Assert.InRange(AngleBetween(PoseOf(light).Rotation, Quaternion.Identity), 20f, 80f); // it moved, not done yet
    }

    [Fact]
    public void APullOfNothingLetsItsBodyGo()
    {
        var box = AddBox(new Vector3(0, 2, 0), gravity: 1f);
        var pull = _world.AddPull(MfJolt.NoBody, box);
        JoltBackend3D.SetPull(pull, Hold(new Vector3(0, 2, 0)));
        RunSeconds(1f);
        JoltBackend3D.SetPull(pull, default);
        _world.Wake(box);
        RunSeconds(1f);
        Assert.True(PoseOf(box).Position.Y < 0f, $"it fell: {PoseOf(box).Position}");
    }

    [Fact]
    public void ADriveBetweenBodiesTurnsTheSecondRelativeToATurnedFirst()
    {
        // The first turned arbitrarily and held there; the second pinned to it and driven 40° about the first's local X.
        var turned = Quaternion.Normalize(Quaternion.CreateFromAxisAngle(Vector3.Normalize(new Vector3(1, 2, 3)), 1.1f));
        var at = new Vector3(0, 2, 0);
        var a = AddBox(at, rotation: turned);
        var b = AddBox(at + Vector3.Transform(new Vector3(0.4f, 0, 0), turned), rotation: turned);
        JoltBackend3D.SetPull(_world.AddPull(MfJolt.NoBody, a), Hold(at) with { TargetRotation = turned });
        Pin(a, new Vector3(0.2f, 0, 0), b, new Vector3(-0.2f, 0, 0));
        var relative = Quaternion.CreateFromAxisAngle(Vector3.UnitX, float.DegreesToRadians(40f));
        JoltBackend3D.SetPull(_world.AddPull(a, b), Turn(relative, 10f, 1f, 1000f));
        RunSeconds(2f);
        Assert.InRange(AngleBetween(Quaternion.Normalize(Quaternion.Conjugate(PoseOf(a).Rotation) * PoseOf(b).Rotation), relative), 0f, 2f);
    }
}
