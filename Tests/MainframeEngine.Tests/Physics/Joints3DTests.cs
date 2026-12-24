using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine.Tests.Physics;

/// <summary>How exactly 3D joints hold (ADR 0211): periods, limits, motors, springs, and long chains. What a game does to them is in <see cref="EntityJoints3DTests"/>.</summary>
public sealed class Joints3DTests : IDisposable
{
    private readonly PhysicsHarness3D _h = new();

    public void Dispose() => _h.Dispose();

    private World World => _h.World;

    // To the world at a place, unless the joint names a first body.
    private Entity Join(Vector3 position, BodyJoint3D joint, Quaternion? rotation = null) =>
        World.Spawn(new LocalTransform(position, rotation ?? Quaternion.Identity, Vector3.One), joint, default(JointState));

    private Entity JoinAxes(BodyJoint3D joint, JointAxes3D axes, Vector3 position = default) => World.Spawn(new LocalTransform(position), joint, axes, default(JointState));

    private Entity AddBall(Vector3 position, float radius = 0.1f, float mass = 1f)
    {
        var ball = _h.AddBody(position, new SphereShape3D { Radius = radius });
        _h.BodyOf(ball) = new Body3D(mass) { LinearDamping = 0, AngularDamping = 0 };
        return ball;
    }

    private Entity AddCube(Vector3 position, float mass = 1f, float gravityScale = 1f, float size = 0.2f)
    {
        var cube = _h.AddBox(position, size);
        _h.BodyOf(cube) = new Body3D(mass) { LinearDamping = 0, AngularDamping = 0, GravityScale = gravityScale };
        return cube;
    }

    private JointState StateOf(Entity joint) => World.Read<JointState>(joint);

    private ref BodyJoint3D Of(Entity joint) => ref World.Get<BodyJoint3D>(joint);

    private ref BodyVelocity3D Velocity(Entity body) => ref World.Get<BodyVelocity3D>(body);

    private float Degrees(Entity joint) => float.RadiansToDegrees(StateOf(joint).Value);

    private static float Radians(float degrees) => float.DegreesToRadians(degrees);

    private Quaternion TurnOf(Entity body) => World.Read<LocalTransform>(body).Rotation;

    // How a body moved from where a joint at the origin found it, along and about the axes of the joint.
    private Vector3 Offset(Entity body, Vector3 start = default) => _h.PositionOf(body) - Vector3.Transform(start, TurnOf(body));

    private Vector3 Turned(Entity body) => JointMath.EulerXYZ(TurnOf(body)) * (180f / MathF.PI);

    private static float MaxAbs(Vector3 v) => MathF.Max(MathF.Abs(v.X), MathF.Max(MathF.Abs(v.Y), MathF.Abs(v.Z)));

    // Seconds from one upward crossing of 0 to the next, over what value() is after each step.
    private float PeriodOf(Func<float> value, float seconds)
    {
        var crossings = new List<float>();
        var previous = value();
        for (var i = 1; i <= seconds * 60f; i++)
        {
            _h.Run(1);
            var now = value();
            if (previous < 0 && now >= 0)
                crossings.Add((i - 1 + -previous / (now - previous)) * PhysicsHarness3D.Step);
            previous = now;
        }

        Assert.True(crossings.Count >= 3, $"{crossings.Count} crossings");
        return (crossings[^1] - crossings[0]) / (crossings.Count - 1);
    }

    [Fact]
    public void APinnedPendulumSwingsWithTheTextbookPeriod()
    {
        const float length = 2f;
        var angle = Radians(8f);
        var bob = AddBall(new Vector3(MathF.Sin(angle) * length, -MathF.Cos(angle) * length, 0), radius: 0.05f);
        Join(Vector3.Zero, new BodyJoint3D(default, bob));

        var period = PeriodOf(() =>
        {
            Assert.InRange(_h.PositionOf(bob).Length(), length - 0.01f, length + 0.01f);
            return _h.PositionOf(bob).X;
        }, seconds: 12);

        var expected = MathF.Tau * MathF.Sqrt(length / 9.81f);
        Assert.InRange(period, expected * 0.98f, expected * 1.02f);
    }

    [Fact]
    public void AHeavyChainOfPinsStaysConnected()
    {
        const int links = 8;
        var bodies = new Entity[links];
        var joints = new Entity[links];
        for (var i = 0; i < links; i++)
        {
            bodies[i] = AddBall(new Vector3(0.5f * (i + 1), 5, 0), mass: 5f);
            joints[i] = Join(new Vector3(i == 0 ? 0 : 0.5f * i + 0.25f, 5, 0), new BodyJoint3D(i == 0 ? default : bodies[i - 1], bodies[i]));
        }

        _h.RunSeconds(4f);

        foreach (var joint in joints)
        {
            Assert.True(StateOf(joint).Holds);
            Assert.InRange(StateOf(joint).Separation, 0f, 0.01f);
        }

        Assert.True(_h.PositionOf(bodies[^1]).Y < 4f, $"the chain swung down: {_h.PositionOf(bodies[^1])}");
        Assert.True(StateOf(joints[0]).Force > 0f);
    }

    [Fact]
    public void AHingeLimitHoldsWithinADegree()
    {
        var door = _h.AddBox(new Vector3(1, 0, 0), size: 0.5f);
        _h.BodyOf(door).AngularDamping = 0;
        var hinge = Join(Vector3.Zero, new BodyJoint3D(default, door, JointKind3D.Hinge) { Axis = JointAxis.Between(Radians(-30), Radians(30)) });
        var lowest = 0f;
        for (var i = 0; i < 120; i++)
        {
            _h.Run(1);
            lowest = MathF.Min(lowest, Degrees(hinge));
        }

        // The limits are soft: the swing into it overshoots briefly, then rests on it.
        Assert.True(lowest > -32f, $"swung past the limit: {lowest}°");
        Assert.InRange(Degrees(hinge), -31f, -29f);
        var at = _h.PositionOf(door);
        Assert.InRange(float.RadiansToDegrees(MathF.Atan2(at.Y, at.X)), -31f, -29f);
        Assert.InRange(at.Z, -0.01f, 0.01f); // about Z only

        Of(hinge).Axis = new JointAxis();
        _h.RunSeconds(4f);
        Assert.True(_h.PositionOf(door).Y < -0.6f, $"no limit: {_h.PositionOf(door)}");
    }

    [Fact]
    public void TheMotorReachesItsSpeedWithinItsTorque()
    {
        var wheel = _h.AddBox(Vector3.Zero);
        _h.BodyOf(wheel) = new Body3D(1f) { GravityScale = 0, AngularDamping = 0 };
        var axle = Join(Vector3.Zero, new BodyJoint3D(default, wheel, JointKind3D.Hinge) { Axis = new JointAxis().WithMotor(3f, 1000f) });
        _h.RunSeconds(0.5f);
        Assert.InRange(Velocity(wheel).Angular.Z, 2.9f, 3.1f);

        // A weak motor accelerates at τ / I: a 1 kg, 1 m cube has I = 1/6 kg·m² about Z.
        Of(axle).Axis = new JointAxis().WithMotor(100f, 0.1f);
        var before = Velocity(wheel).Angular.Z;
        _h.RunSeconds(1f);
        Assert.InRange(Velocity(wheel).Angular.Z - before, 0.6f * 0.9f, 0.6f * 1.1f);

        Of(axle).Axis = new JointAxis();
        var coasting = Velocity(wheel).Angular.Z;
        _h.RunSeconds(0.5f);
        Assert.InRange(Velocity(wheel).Angular.Z, coasting - 0.05f, coasting + 0.05f);
    }

    [Fact]
    public void ATwistedHingeBreaksByItsTorque()
    {
        var wheel = _h.AddBox(Vector3.Zero);
        _h.BodyOf(wheel).GravityScale = 0;
        var hinge = Join(Vector3.Zero, new BodyJoint3D(default, wheel, JointKind3D.Hinge) { Axis = JointAxis.Between(Radians(-10), Radians(10)), BreakTorque = 50 });
        _h.RunSeconds(0.5f);
        Assert.False(Of(hinge).Broken);
        for (var i = 0; i < 30; i++)
        {
            Velocity(wheel).Angular.Z += 400f * 6f / 60f; // 400 N·m against the limit
            _h.Run(1);
        }

        Assert.True(Of(hinge).Broken);
        Assert.True(StateOf(hinge).Torque > 50);
        Assert.True(MathF.Abs(Velocity(wheel).Angular.Z) > 1f, "spins freely once broken");
    }

    [Fact]
    public void ASliderStaysOnItsAxisWithinItsRange()
    {
        var carriage = _h.AddBox(Vector3.Zero, size: 0.4f);
        _h.BodyOf(carriage).GravityScale = 0;
        var range = JointAxis.Between(-0.25f, 0.5f);
        var slider = Join(Vector3.Zero, new BodyJoint3D(default, carriage, JointKind3D.Slider) { Axis = range.WithMotor(1f, 100f) });
        _h.Run(1);
        Velocity(carriage).Linear += new Vector3(0, 2, 1); // off the axis: held on it
        Velocity(carriage).Angular += new Vector3(3, 0, 0); // about it: it may not turn
        _h.RunSeconds(1.5f);
        Assert.InRange(StateOf(slider).Value, 0.48f, 0.52f); // driven to the upper limit
        Assert.InRange(_h.PositionOf(carriage).X, 0.48f, 0.52f);
        Assert.InRange(Aside(), 0f, 0.01f);
        Assert.True(Quaternion.Dot(TurnOf(carriage), Quaternion.Identity) > 0.9999f, $"turned: {TurnOf(carriage)}");

        Of(slider).Axis = range.WithMotor(-1f, 100f);
        _h.RunSeconds(1.5f);
        Assert.InRange(StateOf(slider).Value, -0.27f, -0.23f);

        Of(slider).SliderTurns = true;
        Of(slider).Axis = range;
        _h.Run(1);
        Velocity(carriage).Angular = new Vector3(2, 0, 0);
        _h.RunSeconds(0.5f);
        Assert.True(MathF.Abs(Velocity(carriage).Angular.X) > 1.5f, $"turns freely: {Velocity(carriage).Angular}");
        Assert.InRange(Aside(), 0f, 0.01f);

        float Aside() => new Vector2(_h.PositionOf(carriage).Y, _h.PositionOf(carriage).Z).Length();
    }

    [Fact]
    public void AConeKeepsTheSwingAndTwistWithinTheirSpans()
    {
        // The joint's X points down (rotated −90° about Z): the arm hangs along it.
        var arm = _h.AddBox(new Vector3(0, -0.6f, 0), size: 0.3f);
        var joint = Join(Vector3.Zero, new BodyJoint3D(default, arm, JointKind3D.Cone) { Swing = Radians(30), Twist = Radians(20) },
            Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -MathF.PI / 2));
        _h.Run(1);
        Velocity(arm).Linear += new Vector3(3, 0, 2); // a hard sideways kick
        Velocity(arm).Angular += new Vector3(0, 20, 0); // and a twist about the arm
        var (swing, twist) = (0f, 0f);
        for (var i = 0; i < 120; i++)
        {
            _h.Run(1);
            swing = MathF.Max(swing, Degrees(joint));
            twist = MathF.Max(twist, MathF.Abs(float.RadiansToDegrees(JointMath.AngleAbout(TurnOf(arm), Vector3.UnitY))));
        }

        Assert.True(swing > 20, $"it swung: {swing}°");
        Assert.True(swing < 33, $"past the cone: {swing}°");
        Assert.True(twist < 23, $"past the twist: {twist}°");
        Assert.InRange(StateOf(joint).Separation, 0f, 0.01f);

        Of(joint).Swing = Of(joint).Twist = MathF.PI; // no cone
        Velocity(arm).Linear += new Vector3(4, 0, 0);
        swing = 0;
        for (var i = 0; i < 60; i++)
        {
            _h.Run(1);
            swing = MathF.Max(swing, Degrees(joint));
        }

        Assert.True(swing > 45, $"free: {swing}°");
    }

    [Fact]
    public void ARopeAllowsSlackButNeverStretches()
    {
        var weight = AddBall(new Vector3(0, -1, 0));
        var rope = Join(Vector3.Zero, new BodyJoint3D(default, weight, JointKind3D.Distance) { AnchorB = new Vector3(0, -1, 0), Axis = JointAxis.Between(0, 0) });
        _h.Run(1);
        Velocity(weight).Linear = new Vector3(0, 3, 0); // thrown up: the rope goes slack
        var (shortest, longest) = Lengths(120);
        Assert.True(shortest < 0.7f, $"slack: {shortest}");
        Assert.True(longest < 1.02f, $"stretched to {longest} m");
        Assert.InRange(StateOf(rope).Value, 0.97f, 1.02f);

        Of(rope).Axis = JointAxis.Between(1f, 0f); // a rod
        Velocity(weight).Linear = new Vector3(0, 3, 0);
        (shortest, _) = Lengths(30);
        Assert.True(shortest > 0.97f, $"the rod shortened to {shortest}");

        (float Shortest, float Longest) Lengths(int steps)
        {
            var (least, most) = (float.MaxValue, 0f);
            for (var i = 0; i < steps; i++)
            {
                _h.Run(1);
                var length = _h.PositionOf(weight).Length();
                (least, most) = (MathF.Min(least, length), MathF.Max(most, length));
            }

            return (least, most);
        }
    }

    [Fact]
    public void ADistanceSpringOscillatesAtItsFrequency()
    {
        var weight = AddBall(new Vector3(0, -1.5f, 0));
        _h.BodyOf(weight).GravityScale = 0;
        Join(Vector3.Zero, new BodyJoint3D(default, weight, JointKind3D.Distance) { AnchorB = new Vector3(0, -1.5f, 0), Axis = JointAxis.Between(0, 0).WithSpring(1f, 0f, 1f) });
        Assert.InRange(PeriodOf(() => _h.PositionOf(weight).Y + 1f, seconds: 5), 0.97f, 1.03f);
    }

    [Fact]
    public void HingeAndSliderSpringsSettleAtTheirTargets()
    {
        var flap = _h.AddBox(new Vector3(0.5f, 0, 0), size: 0.4f);
        _h.BodyOf(flap).GravityScale = 0;
        var hinge = Join(Vector3.Zero, new BodyJoint3D(default, flap, JointKind3D.Hinge) { Axis = new JointAxis().WithSpring(4f, 1f, Radians(30)) });
        var piston = _h.AddBox(new Vector3(0, 0, 3), size: 0.4f);
        _h.BodyOf(piston).GravityScale = 0;
        var slider = Join(new Vector3(0, 0, 3), new BodyJoint3D(default, piston, JointKind3D.Slider) { Axis = new JointAxis().WithSpring(3f, 1f, -0.4f) });
        _h.RunSeconds(3f);
        Assert.InRange(Degrees(hinge), 29f, 31f);
        Assert.InRange(StateOf(slider).Value, -0.41f, -0.39f);

        Of(hinge).Axis.SpringTarget = Radians(-45);
        _h.RunSeconds(1.5f);
        Assert.InRange(Degrees(hinge), -46f, -44f);
    }

    [Fact]
    public void AWeldHoldsACantilever()
    {
        var beam = _h.AddBox(new Vector3(1f, 0, 0), size: 0.5f);
        _h.BodyOf(beam).Mass = 5;
        Join(Vector3.Zero, new BodyJoint3D(default, beam, JointKind3D.Weld));
        _h.RunSeconds(2f);
        Assert.InRange(Vector3.Distance(_h.PositionOf(beam), new Vector3(1f, 0, 0)), 0f, 0.02f);
        Assert.True(Quaternion.Dot(TurnOf(beam), Quaternion.Identity) > 0.9998f, $"drooped: {TurnOf(beam)}");
    }

    [Fact]
    public void AxesThatAreAllLockedHoldLikeAWeld()
    {
        var start = new Vector3(0.25f, 0, 0);
        var cube = AddCube(start, size: 0.5f); // held at its edge: gravity twists the joint as well as pulling it
        var joint = JoinAxes(new BodyJoint3D(default, cube, JointKind3D.Axes), new JointAxes3D());
        for (var i = 0; i < 120; i++)
        {
            _h.Run(1);
            Assert.InRange(Offset(cube, start).Length(), 0f, 0.01f);
            Assert.InRange(MaxAbs(Turned(cube)), 0f, 1f);
        }

        Assert.True(StateOf(joint).Holds);
    }

    [Fact]
    public void AFreeAxisSlidesWhileTheOthersHold()
    {
        var start = new Vector3(0.5f, 0, 0);
        var cube = AddCube(start);
        JoinAxes(new BodyJoint3D(default, cube, JointKind3D.Axes), new JointAxes3D { Y = new JointAxis() });
        _h.RunSeconds(1f);
        var offset = Offset(cube, start);
        Assert.True(offset.Y < -4.5f, $"it fell along −Y: {offset}");
        Assert.InRange(MathF.Abs(offset.X), 0f, 0.01f);
        Assert.InRange(MathF.Abs(offset.Z), 0f, 0.01f);
        Assert.InRange(MaxAbs(Turned(cube)), 0f, 1f);
    }

    [Fact]
    public void ALimitedAxisRestsOnItsLowerLimit()
    {
        var cube = AddCube(Vector3.Zero);
        JoinAxes(new BodyJoint3D(default, cube, JointKind3D.Axes), new JointAxes3D { Y = JointAxis.Between(-0.5f, 0.5f) });
        _h.RunSeconds(2f);
        Assert.InRange(_h.PositionOf(cube).Y, -0.52f, -0.48f);
    }

    [Fact]
    public void TwoLinearLimitsMakeASquareRange()
    {
        var cube = AddCube(Vector3.Zero);
        JoinAxes(new BodyJoint3D(default, cube, JointKind3D.Axes), new JointAxes3D { X = JointAxis.Between(-0.3f, 0.3f), Z = JointAxis.Between(-0.3f, 0.3f) });
        _h.Run(1);
        Velocity(cube).Linear += new Vector3(5, 0, 5) / MathF.Sqrt(2);
        var reached = Vector2.Zero;
        for (var i = 0; i < 120; i++)
        {
            _h.Run(1);
            var offset = Vector3.Abs(_h.PositionOf(cube));
            Assert.InRange(offset.X, 0f, 0.32f);
            Assert.InRange(offset.Z, 0f, 0.32f);
            Assert.InRange(offset.Y, 0f, 0.01f);
            reached = Vector2.Max(reached, new Vector2(offset.X, offset.Z));
        }

        Assert.True(reached.X > 0.28f && reached.Y > 0.28f, $"it reached the corner: {reached}");
    }

    [Fact]
    public void EachAngularLimitHoldsItsOwnAxis()
    {
        var cube = AddCube(Vector3.Zero, gravityScale: 0f);
        JoinAxes(new BodyJoint3D(default, cube, JointKind3D.Axes),
            new JointAxes3D { TurnX = JointAxis.Between(Radians(-30), Radians(30)), TurnZ = JointAxis.Between(Radians(-60), Radians(60)) });
        _h.Run(1);
        Velocity(cube).Angular = new Vector3(3, 0, 5);
        var reached = Vector3.Zero;
        for (var i = 0; i < 120; i++)
        {
            _h.Run(1);
            var angles = Vector3.Abs(Turned(cube));
            Assert.InRange(angles.X, 0f, 32f);
            Assert.InRange(angles.Z, 0f, 62f);
            Assert.InRange(angles.Y, 0f, 2f);
            reached = Vector3.Max(reached, angles);
        }

        Assert.True(reached.X > 28f && reached.Z > 58f, $"it reached both limits: {reached}");
    }

    [Fact]
    public void AnAngularMotorReachesItsSpeed()
    {
        var cube = AddCube(Vector3.Zero, gravityScale: 0f);
        JoinAxes(new BodyJoint3D(default, cube, JointKind3D.Axes), new JointAxes3D { TurnZ = new JointAxis().WithMotor(2f, 100f) });
        _h.RunSeconds(1f);
        var spin = Velocity(cube).Angular;
        Assert.InRange(spin.Z, 1.96f, 2.04f);
        Assert.InRange(MathF.Abs(spin.X) + MathF.Abs(spin.Y), 0f, 0.01f);
    }

    [Fact]
    public void ALinearSpringOscillatesAtItsFrequency()
    {
        var cube = AddCube(Vector3.Zero, gravityScale: 0f);
        JoinAxes(new BodyJoint3D(default, cube, JointKind3D.Axes), new JointAxes3D { Y = new JointAxis().WithSpring(1f, 0f, 0.2f) });
        Assert.InRange(PeriodOf(() => _h.PositionOf(cube).Y - 0.2f, seconds: 5), 0.95f, 1.05f);
    }

    [Fact]
    public void AnAxisIsFreedWhileTheJointHolds()
    {
        var cube = AddCube(Vector3.Zero);
        var joint = JoinAxes(new BodyJoint3D(default, cube, JointKind3D.Axes), new JointAxes3D());
        _h.RunSeconds(0.5f);
        Assert.InRange(_h.PositionOf(cube).Y, -0.01f, 0.01f);

        World.Get<JointAxes3D>(joint).Y = new JointAxis();
        _h.RunSeconds(0.5f);
        Assert.True(_h.PositionOf(cube).Y < -1f, $"it falls once Y is free: {_h.PositionOf(cube)}");
        Assert.True(StateOf(joint).Holds);
    }

    [Fact]
    public void JointsStepTheSameOnAnyNumberOfWorkers()
    {
        static Vector3[] Run(int workers)
        {
            using var h = new PhysicsHarness3D(new PhysicsSettings3D { MaxWorkers = workers });
            var bodies = new List<Entity>();
            for (var i = 0; i < 900; i++) // enough bodies for three workers
            {
                var at = new Vector3(i % 30 * 2f, 3, i / 30 * 2f);
                var box = h.AddBox(at, size: 0.3f);
                bodies.Add(box);
                h.World.Get<BodyVelocity3D>(box).Angular = new Vector3(i % 5 - 2, 1, 0);
                h.World.Spawn(new LocalTransform(at + Vector3.UnitY * 0.5f), new BodyJoint3D(default, box, JointKind3D.Axes), new JointAxes3D
                {
                    TurnX = JointAxis.Between(Radians(-45), Radians(45)),
                    TurnZ = i % 2 == 0 ? new JointAxis().WithMotor(1f, 100f) : new JointAxis(),
                    Y = JointAxis.Between(-0.3f, 0.1f),
                    X = i % 3 == 0 ? new JointAxis().WithSpring(2f) : new JointAxis(),
                });
            }

            h.RunSeconds(2f);
            return [.. bodies.Select(h.PositionOf)];
        }

        Assert.Equal(Run(workers: 0), Run(workers: 3));
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(false, 3)]
    [InlineData(true, 0)]
    [InlineData(true, 3)]
    public void ALongChainFlailingFor30SecondsStaysCalm(bool slidingX, int perturbation)
    {
        // The joint benchmark's chain: 100 light links swinging from the world flail wildly (a chain of pins
        // spins past 1 000 rad/s too). With every linear axis locked or with X limited, nothing may blow up: rows whose
        // arm on body A reached B's anchor gained energy until links passed 10 000 m/s within 6–19 s (then NaN), on
        // every platform once the start was nudged. The nudge offsets each link in Z.
        var shape = new SphereShape3D { Radius = 0.1f };
        var links = new Entity[100];
        for (var i = 0; i < links.Length; i++)
        {
            var z = perturbation * 0.001f * i;
            links[i] = _h.AddBody(new Vector3((i + 1) * 0.3f, 40, z), shape);
            _h.BodyOf(links[i]).CanSleep = false;
            JoinAxes(new BodyJoint3D(i == 0 ? default : links[i - 1], links[i], JointKind3D.Axes), new JointAxes3D
            {
                TurnX = new JointAxis(),
                TurnY = new JointAxis(),
                TurnZ = new JointAxis(),
                X = slidingX ? JointAxis.Between(-0.05f, 0.05f) : JointAxis.Locked,
            }, new Vector3(i * 0.3f + (i == 0 ? 0 : 0.15f), 40, z));
        }

        for (var frame = 0; frame < 30 * 60; frame++)
        {
            _h.Run(1);
            if (frame % 30 != 0)
                continue;
            for (var i = 0; i < links.Length; i++)
            {
                var speed = _h.VelocityOf(links[i]).Length();
                Assert.True(float.IsFinite(speed) && speed < 1000f, $"link {i} at frame {frame}: {speed} m/s");
            }
        }
    }
}
