using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine.Tests.Physics;

/// <summary><see cref="BodyJoint2D"/>s (ADR 0369), as <see cref="EntityJoints3DTests"/>. Pixels, Y down.</summary>
[Collection(nameof(SerialBox2D))]
public sealed class EntityJoints2DTests : IDisposable
{
    private readonly PhysicsHarness2D _h = new();
    private readonly RectangleShape2D _box = new() { Size = new Vector2(40) };

    public void Dispose() => _h.Dispose();

    private World World => _h.Tree.World;

    private Entity Spawn(Vector2 position, BodyMode mode = BodyMode.Dynamic) =>
        World.Spawn(new LocalTransform2D(position), default(GlobalTransform2D), new Body2D(mode) { CanSleep = false }, new Collider2D(_box), default(BodyVelocity2D));

    private Entity Join(Vector2 position, BodyJoint2D joint) => World.Spawn(new LocalTransform2D(position), joint, default(JointState));

    private Vector2 PositionOf(Entity entity) => World.Read<LocalTransform2D>(entity).Translation;

    private JointState StateOf(Entity joint) => World.Read<JointState>(joint);

    private Entity SpawnFloating(Vector2 position)
    {
        var box = Spawn(position);
        World.Get<Body2D>(box) = new Body2D(BodyMode.Dynamic) { CanSleep = false, GravityScale = 0f, LinearDamping = 0f, AngularDamping = 0f };
        return box;
    }

    private float TurnOf(Entity entity) => World.Read<LocalTransform2D>(entity).Rotation;

    [Fact]
    public void APinTurnsWithinItsLimitsAndWithItsMotor()
    {
        var wheel = SpawnFloating(Vector2.Zero);
        var joint = Join(Vector2.Zero, new BodyJoint2D(default, wheel) { Axis = JointAxis.Between(-0.2f, 0.2f).WithMotor(4f, 1e5f) });
        _h.RunSeconds(1);
        Assert.InRange(TurnOf(wheel), 0.15f, 0.3f); // limits are soft: a little past
        Assert.Equal(TurnOf(wheel), StateOf(joint).Value, 0.05f);

        World.Get<BodyJoint2D>(joint).Axis = new JointAxis().WithMotor(4f, 1e8f);
        _h.RunSeconds(1);
        Assert.Equal(4f, World.Read<BodyVelocity2D>(wheel).Angular, 0.05f);
    }

    [Fact]
    public void ASoftPinHoldsAHeavyBodyLower()
    {
        var heavy = Spawn(Vector2.Zero);
        World.Get<Body2D>(heavy).Mass = 50f;
        var hook = Join(Vector2.Zero, new BodyJoint2D(default, heavy));
        _h.RunSeconds(1);
        var stiff = PositionOf(heavy).Y;
        ref var joint = ref World.Get<BodyJoint2D>(hook);
        (joint.Stiffness, joint.Damping) = (1f, 1f);
        _h.RunSeconds(2);
        Assert.True(PositionOf(heavy).Y > MathF.Max(stiff * 4f, 1f), $"{stiff}, {PositionOf(heavy).Y}");
    }

    [Fact]
    public void APinsSpringTurnsItsBodyToTheTarget()
    {
        var flap = SpawnFloating(new Vector2(40, 0));
        var joint = Join(Vector2.Zero, new BodyJoint2D(default, flap) { Axis = new JointAxis().WithSpring(4f, 1f, 0.5f) });
        _h.RunSeconds(5); // off its centre, it rings longer than the numbers say
        Assert.Equal(0.5f, TurnOf(flap), 0.02f);
        Assert.Equal(0.5f, StateOf(joint).Value, 0.02f);
    }

    [Fact]
    public void ASpringPullsToItsLengthAndIsNeverLongerThanItMayBe()
    {
        var weight = Spawn(new Vector2(0, 100));
        Join(Vector2.Zero, new BodyJoint2D(default, weight, JointKind2D.Spring) { AnchorB = new Vector2(0, 100), Axis = JointAxis.Between(0f, 100f).WithSpring(2f, 0.7f, 40f) });
        var longest = 0f;
        for (var i = 0; i < 180; i++)
        {
            _h.Run(1);
            longest = MathF.Max(longest, PositionOf(weight).Length());
        }

        Assert.True(longest <= 102f, $"{longest}");
        Assert.Equal(40f + 980f / MathF.Pow(MathF.Tau * 2f, 2), PositionOf(weight).Y, 4f); // it hangs below by its weight: k = m (2π f)²
    }

    [Fact]
    public void ASliderMovesAlongItsAxisWithinItsLimits()
    {
        var carriage = SpawnFloating(Vector2.Zero);
        var joint = Join(Vector2.Zero, new BodyJoint2D(default, carriage, JointKind2D.Slider) { Axis = JointAxis.Between(-20f, 40f).WithMotor(100f, 1e4f) });
        World.Get<BodyVelocity2D>(carriage) = new BodyVelocity2D(new Vector2(0, 50)) { Angular = 3f };
        _h.RunSeconds(1);
        Assert.Equal(40f, StateOf(joint).Value, 2f);
        Assert.Equal(40f, PositionOf(carriage).X, 2f);
        Assert.Equal(0f, PositionOf(carriage).Y, 1f);
        Assert.Equal(0f, TurnOf(carriage), 0.01f);

        World.Get<BodyJoint2D>(joint).Axis = JointAxis.Between(-20f, 40f).WithSpring(4f, 1f, -10f);
        _h.RunSeconds(2);
        Assert.Equal(-10f, StateOf(joint).Value, 2f);
    }

    [Fact]
    public void AGrooveHoldsItsBodyBetweenItsEnds()
    {
        var bead = Spawn(new Vector2(0, 50));
        Join(Vector2.Zero, new BodyJoint2D(default, bead, JointKind2D.Groove) { AnchorB = new Vector2(0, 50), Axis = JointAxis.Between(0f, 100f) });
        World.Get<BodyVelocity2D>(bead).Linear = new Vector2(30, 0);
        var lowest = 0f;
        for (var i = 0; i < 90; i++)
        {
            _h.Run(1);
            lowest = MathF.Max(lowest, PositionOf(bead).Y);
            Assert.InRange(PositionOf(bead).X, -1.5f, 1.5f);
        }

        Assert.InRange(lowest, 95f, 103f);
        Assert.InRange(PositionOf(bead).Y, 97f, 103f);
    }

    [Fact]
    public void AWeldHoldsAndGivesWhenItIsSoft()
    {
        var post = Spawn(Vector2.Zero, BodyMode.Static);
        var sign = Spawn(new Vector2(60, 0));
        var joint = Join(new Vector2(10, 0), new BodyJoint2D(post, sign, JointKind2D.Weld));
        _h.RunSeconds(1);
        Assert.InRange(PositionOf(sign).Y, -1f, 1.5f);
        Assert.Equal(0f, TurnOf(sign), 0.02f);

        World.Add(joint, new JointPull2D { Frequency = 0f, TurnFrequency = 1f, TurnDamping = 1f });
        _h.RunSeconds(2);
        Assert.True(PositionOf(sign).Y > 5f, $"{PositionOf(sign)}");
        Assert.True(StateOf(joint).Holds);
    }

    [Fact]
    public void AWheelTurnsAndRidesItsSuspension()
    {
        var chassis = Spawn(new Vector2(0, -500), BodyMode.Static);
        var wheel = Spawn(new Vector2(0, 40));
        // The axis points up, so the wheel hangs on its spring.
        var axle = World.Spawn(new LocalTransform2D(new Vector2(0, 40), -MathF.PI / 2f),
            new BodyJoint2D(chassis, wheel, JointKind2D.Wheel) { Axis = new JointAxis().WithMotor(5f, 1e8f).WithSpring(3f, 0.7f) });
        _h.RunSeconds(2);
        Assert.Equal(5f, World.Read<BodyVelocity2D>(wheel).Angular, 0.1f);
        Assert.Equal(0f, PositionOf(wheel).X, 1f);
        Assert.True(PositionOf(wheel).Y > 40.5f, $"{PositionOf(wheel)}");

        World.Get<BodyJoint2D>(axle).Axis = JointAxis.Between(-5f, 5f).WithMotor(5f, 1e8f).WithSpring(0.5f, 0.7f);
        _h.RunSeconds(2);
        Assert.InRange(PositionOf(wheel).Y, 40f, 46f);
    }

    private Entity Pull(Entity box, JointPull2D pull, float turned = 0f, Entity from = default) =>
        World.Spawn(new LocalTransform2D(Vector2.Zero, turned), new BodyJoint2D(from, box, JointKind2D.Pull), pull, default(JointState));

    [Fact]
    public void APullBringsItsBodyToAPlaceAndATurn()
    {
        var box = SpawnFloating(Vector2.Zero);
        var joint = Pull(box, new JointPull2D { Offset = new Vector2(200, 0), Angle = MathF.PI / 2f });
        _h.RunSeconds(2);
        Assert.Equal(0f, Vector2.Distance(PositionOf(box), new Vector2(200, 0)), 1f);
        Assert.Equal(MathF.PI / 2f, TurnOf(box), 0.02f);

        World.Get<JointPull2D>(joint) = new JointPull2D { Offset = new Vector2(-50, 80) };
        _h.RunSeconds(2);
        Assert.Equal(0f, Vector2.Distance(PositionOf(box), new Vector2(-50, 80)), 1f);
        Assert.Equal(0f, TurnOf(box), 0.02f);
    }

    [Fact]
    public void WhereAPullGoesTurnsWithTheJoint()
    {
        var box = SpawnFloating(Vector2.Zero);
        Pull(box, new JointPull2D { Offset = new Vector2(100, 0) }, turned: MathF.PI / 2f);
        _h.RunSeconds(2);
        Assert.Equal(0f, Vector2.Distance(PositionOf(box), new Vector2(0, 100)), 1f);
    }

    [Fact]
    public void APullWithoutASpringIsFriction()
    {
        var box = SpawnFloating(Vector2.Zero);
        World.Get<BodyVelocity2D>(box).Linear = new Vector2(500, 0);
        Pull(box, new JointPull2D { Offset = new Vector2(0, 200), Frequency = 0f, TurnFrequency = 0f, VelocityMaxForce = 200f });
        _h.RunSeconds(1);
        Assert.Equal(300f, World.Read<BodyVelocity2D>(box).Linear.X, 6f); // 200 px/s² slower for a second, with 1 kg
        Assert.Equal(0f, PositionOf(box).Y, 0.5f); // and it goes nowhere else
    }

    [Fact]
    public void ThePullsVelocityIsAlongTheAxesOfTheWorld()
    {
        var turned = World.Spawn(new LocalTransform2D(new Vector2(0, -100), MathF.PI / 2f), new Body2D(BodyMode.Static), new Collider2D(_box));
        var box = SpawnFloating(Vector2.Zero);
        Pull(box, new JointPull2D { Frequency = 0f, TurnFrequency = 0f, Velocity = new Vector2(100, 0), VelocityMaxForce = 100_000f }, turned: MathF.PI / 2f, from: turned);
        _h.RunSeconds(0.5f);
        Assert.Equal(0f, Vector2.Distance(World.Read<BodyVelocity2D>(box).Linear, new Vector2(100, 0)), 1f);
    }

    [Fact]
    public void ALatticeOfManyPinsStaysWhole()
    {
        // Soft things in Buy My Snake Oil: small bodies pinned to their neighbours, at 120 steps per second.
        _h.Tree.PhysicsTicksPerSecond = 120;
        const int Side = 11;
        const float Spacing = 20f;
        var circle = new CircleShape2D { Radius = 6f };
        var bodies = new Entity[Side, Side];
        for (var y = 0; y < Side; y++)
            for (var x = 0; x < Side; x++)
                bodies[x, y] = World.Spawn(new LocalTransform2D(new Vector2(x, y) * Spacing), default(GlobalTransform2D), new Body2D(0.2f), new Collider2D(circle), default(BodyVelocity2D));
        var joints = 0;
        for (var y = 0; y < Side; y++)
            for (var x = 0; x < Side; x++)
            {
                if (y == 0)
                    Pin(default, x, y, 0, 0); // the top row hangs from the world
                Pin(bodies[x, y], x, y, 1, 0);
                Pin(bodies[x, y], x, y, 0, 1);
                Pin(bodies[x, y], x, y, 1, 1);
                Pin(bodies[x, y], x, y, -1, 1);
            }

        _h.Run(480, 1f / 120);
        Assert.Equal((joints, joints), (_h.Space.JointCount, _h.Space.ActiveJointCount));
        Assert.True(joints >= 430);

        for (var i = 0; i < 12; i++)
        {
            World.Get<BodyVelocity2D>(bodies[Side - 1, Side - 1]).Linear = new Vector2(1500, -1500);
            _h.Run(1, 1f / 120);
        }

        _h.Run(480, 1f / 120);
        var (min, max, fastest) = (new Vector2(float.MaxValue), new Vector2(float.MinValue), 0f);
        foreach (var body in bodies)
        {
            var at = PositionOf(body);
            (min, max) = (Vector2.Min(min, at), Vector2.Max(max, at));
            fastest = MathF.Max(fastest, World.Read<BodyVelocity2D>(body).Linear.Length());
        }

        Assert.True(fastest < 30f, $"{fastest} px/s 4 s after the pull");
        Assert.InRange(max.X - min.X, 180f, 220f);
        Assert.InRange(max.Y - min.Y, 180f, 250f); // it hangs, a little longer by its weight

        void Pin(Entity a, int x, int y, int right, int down)
        {
            if (x + right is < 0 or >= Side || y + down >= Side)
                return;
            Join(new Vector2(x + right / 2f, y + down / 2f) * Spacing, new BodyJoint2D(a, bodies[x + right, y + down]));
            joints++;
        }
    }

    [Fact]
    public void TheDebugDrawShowsLimitsAndGreysAJointThatBroke()
    {
        var ball = Spawn(new Vector2(100, 0));
        World.Get<Body2D>(ball).GravityScale = 0f;
        var joint = Join(Vector2.Zero, new BodyJoint2D(default, ball) { Axis = JointAxis.Between(-0.5f, 0.5f) });
        _h.Server.DebugDrawJoints = true;
        var lines = _h.Tree.Root.DebugLines;
        _h.Run(1);
        var limited = lines.LineCount;
        Assert.All(lines.Vertices.ToArray(), v => Assert.Equal(JointShapes3D.Holding, v.Color));

        World.Get<BodyJoint2D>(joint).Broken = true;
        lines.Clear();
        _h.Run(1);
        Assert.Equal(limited, lines.LineCount);
        Assert.All(lines.Vertices.ToArray(), v => Assert.Equal(JointShapes3D.Inactive, v.Color));

        World.Get<BodyJoint2D>(joint).Broken = false;
        lines.Clear();
        World.Get<BodyJoint2D>(joint).Axis = new JointAxis();
        _h.Run(1);
        Assert.NotEqual(limited, lines.LineCount); // no arc
    }

    [Fact]
    public void ALoadBreaksAJointOnce()
    {
        var events = World.ReadEvents<JointBroke>();
        var ball = Spawn(new Vector2(0, 100));
        var weight = World.Read<Body2D>(ball).Mass * 980f;
        var joint = Join(Vector2.Zero, new BodyJoint2D(default, ball, JointKind2D.Weld) { BreakForce = weight * 3f });
        _h.Run(60);
        Assert.True(StateOf(joint).Holds);
        Assert.InRange(StateOf(joint).Force, weight * 0.9f, weight * 1.1f);

        World.Get<BodyVelocity2D>(ball).Linear = new Vector2(0, 3000);
        _h.Run(30);
        var broke = Assert.Single(events.Read().ToArray());
        Assert.Equal(joint, broke.Joint);
        Assert.True(World.Read<BodyJoint2D>(joint).Broken);
        Assert.False(StateOf(joint).Holds);
        Assert.Equal(broke.Force, StateOf(joint).Force);

        World.Get<BodyVelocity2D>(ball).Linear = Vector2.Zero;
        World.Get<BodyJoint2D>(joint).Broken = false;
        var there = PositionOf(ball);
        _h.Run(60);
        Assert.True(StateOf(joint).Holds);
        Assert.Equal(0f, Vector2.Distance(there, PositionOf(ball)), 1f);
    }

    [Fact]
    public void ADisabledJointLetsGoAndPullsBackToItsPlace()
    {
        var ball = Spawn(new Vector2(0, 100));
        World.Get<Body2D>(ball).GravityScale = 0f;
        var joint = Join(new Vector2(0, 100), new BodyJoint2D(default, ball));
        _h.Run(5);

        World.Get<BodyJoint2D>(joint).Enabled = false;
        World.Get<BodyVelocity2D>(ball).Linear = new Vector2(100, 0);
        _h.Run(30);
        Assert.InRange(PositionOf(ball).X, 40f, 51f);

        World.Get<BodyJoint2D>(joint).Enabled = true;
        _h.RunSeconds(2);
        Assert.Equal(0f, Vector2.Distance(PositionOf(ball), new Vector2(0, 100)), 1f);
    }

    [Fact]
    public void AChangeCountsAtTheNextStep()
    {
        var post = Spawn(Vector2.Zero, BodyMode.Static);
        var wheel = Spawn(new Vector2(0, 0));
        var joint = Join(Vector2.Zero, new BodyJoint2D(post, wheel));
        _h.Run(10);
        Assert.Equal(0f, World.Read<BodyVelocity2D>(wheel).Angular, 0.01f);

        ref var pin = ref World.Get<BodyJoint2D>(joint);
        pin.Axis = pin.Axis.WithMotor(4f, 1e8f);
        _h.Run(30);
        Assert.Equal(4f, World.Read<BodyVelocity2D>(wheel).Angular, 0.05f);

        World.Get<BodyJoint2D>(joint).Kind = JointKind2D.Weld;
        _h.Run(30);
        Assert.Equal(0f, World.Read<BodyVelocity2D>(wheel).Angular, 0.05f);
    }

    [Fact]
    public void AJointOutlivesItsBodiesAndABodyItsMode()
    {
        var first = Spawn(new Vector2(100, 0));
        var joint = Join(Vector2.Zero, new BodyJoint2D(default, first));
        _h.Run(5);
        World.Get<Body2D>(first).Mode = BodyMode.Kinematic;
        _h.Run(5);
        World.Get<Body2D>(first).Mode = BodyMode.Dynamic;
        _h.Run(60);
        Assert.True(StateOf(joint).Holds);
        Assert.Equal(100f, PositionOf(first).Length(), 1f);

        World.Despawn(first);
        _h.Run(5);
        Assert.False(StateOf(joint).Holds);

        var second = Spawn(new Vector2(-200, 0));
        World.Get<BodyJoint2D>(joint).B = second;
        _h.RunSeconds(1);
        Assert.True(StateOf(joint).Holds);
        Assert.Equal(200f, PositionOf(second).Length(), 1f);

        World.Despawn(joint);
        _h.RunSeconds(1);
        Assert.True(PositionOf(second).Length() > 250f);
        Assert.Equal(0, _h.Space.JointCount);
    }

    [Fact]
    public void AStepWithJointsAllocatesNothing()
    {
        for (var chain = 0; chain < 10; chain++)
        {
            var above = default(Entity);
            for (var i = 0; i < 4; i++)
            {
                var link = Spawn(new Vector2(chain * 200f, i * 50f));
                Join(new Vector2(chain * 200f, i * 50f - 25f), new BodyJoint2D(above, link, i % 2 == 0 ? JointKind2D.Pin : JointKind2D.Weld));
                above = link;
            }
        }

        _h.Run(120);
        PhysicsSpace2D.MeasureLibraryAllocations = true;
        try
        {
            Assert.Equal(0, AllocationGate.SmallestWindow(() => _h.Run(10), excluded: () => _h.Space.LibraryAllocatedBytes));
        }
        finally
        {
            PhysicsSpace2D.MeasureLibraryAllocations = false;
        }

        Assert.Equal((40, 40), (_h.Space.JointCount, _h.Space.ActiveJointCount));
    }
}
