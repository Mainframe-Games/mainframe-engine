using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine.Tests.Physics;

/// <summary><see cref="BodyJoint3D"/>s (ADR 0369): each holds as the node it replaces, and what a game does to them while they hold.</summary>
public sealed class EntityJoints3DTests : IDisposable
{
    private readonly PhysicsHarness3D _h = new();

    public void Dispose() => _h.Dispose();

    private World World => _h.Tree.World;

    private Entity Spawn(Vector3 position, BodyMode mode = BodyMode.Dynamic) => Spawn(_h, position, mode);

    private static Entity Spawn(PhysicsHarness3D h, Vector3 position, BodyMode mode = BodyMode.Dynamic) =>
        h.Tree.World.Spawn(new LocalTransform(position), default(GlobalTransform), new Body3D(mode) { CanSleep = false }, new Collider3D(new BoxShape3D { Size = new Vector3(0.4f) }),
            default(BodyVelocity3D));

    private Entity Join(Vector3 position, BodyJoint3D joint) => World.Spawn(new LocalTransform(position), joint, default(JointState));

    private Vector3 PositionOf(Entity entity) => World.Read<LocalTransform>(entity).Translation;

    private JointState StateOf(Entity joint) => World.Read<JointState>(joint);

    public static TheoryData<string> Kinds =>
        ["Pin", "Hinge", "HingeMotor", "HingeSpring", "Slider", "SliderMotor", "Cone", "Rope", "Spring", "Weld", "Axes"];

    private static Joint3D Node(string kind) => kind switch
    {
        "Pin" => new PinJoint3D(),
        "Hinge" => new HingeJoint3D { UseLimit = true, LowerAngleDegrees = -20f, UpperAngleDegrees = 35f },
        "HingeMotor" => new HingeJoint3D { MotorEnabled = true, MotorTargetVelocity = 3f, MotorMaxTorque = 400f },
        "HingeSpring" => new HingeJoint3D { SpringEnabled = true, SpringFrequency = 3f, SpringDampingRatio = 0.4f, SpringTargetAngleDegrees = 30f },
        "Slider" => new SliderJoint3D { UseLimit = true, LowerDistance = -0.2f, UpperDistance = 0.3f },
        "SliderMotor" => new SliderJoint3D { MotorEnabled = true, MotorTargetVelocity = 0.5f, MotorMaxForce = 500f, AllowTwist = true },
        "Cone" => new ConeTwistJoint3D { SwingSpanDegrees = 25f, TwistSpanDegrees = 10f },
        "Rope" => new DistanceJoint3D { AnchorB = new Vector3(0.5f, 0, 0), MaxLength = 0.8f },
        "Spring" => new DistanceJoint3D { AnchorB = new Vector3(0.5f, 0, 0), SpringFrequency = 2f, SpringDampingRatio = 0.2f, RestLength = 0.3f },
        "Weld" => new WeldJoint3D(),
        _ => new Generic6DofJoint3D
        {
            LinearXMode = JointAxisMode.Limited,
            LinearXLower = -0.1f,
            LinearXUpper = 0.2f,
            AngularZMode = JointAxisMode.Free,
            AngularZMotorEnabled = true,
            AngularZMotorTargetVelocity = 2f,
            AngularZMotorMaxTorque = 5f,
        },
    };

    // An arm held by a fixed post, turned so that no axis is one of the world, with a hit.
    [Theory]
    [MemberData(nameof(Kinds))]
    public void AJointHoldsAsTheNodeDoes(string kind)
    {
        using var other = new PhysicsHarness3D();
        var turn = Quaternion.CreateFromYawPitchRoll(0.4f, 0.3f, 0.2f);
        other.AddStaticBox(Vector3.Zero, new Vector3(0.4f), name: "Post");
        var arm = other.AddBox(new Vector3(0.8f, 0.1f, 0f), 0.4f, "Arm");
        arm.CanSleep = false;
        var node = Node(kind);
        node.Position = new Vector3(0.3f, 0f, 0f);
        node.Rotation = turn;
        node.NodeA = "../Post";
        node.NodeB = "../Arm";
        other.Add(node);

        var a = Spawn(Vector3.Zero, BodyMode.Static);
        var b = Spawn(new Vector3(0.8f, 0.1f, 0f));
        var joint = World.Spawn(new LocalTransform(new Vector3(0.3f, 0f, 0f), turn), BodyJoint3D.From(node) with { A = a, B = b }, default(JointState));
        if (node is Generic6DofJoint3D axes)
            World.Add(joint, JointAxes3D.From(axes));

        for (var i = 0; i < 90; i++)
        {
            if (i == 30)
            {
                arm.LinearVelocity += new Vector3(0.5f, 1f, 2f);
                World.Get<BodyVelocity3D>(b).Linear += new Vector3(0.5f, 1f, 2f);
            }

            other.Run(1);
            _h.Run(1);
            var expected = arm.GlobalTransform.Origin;
            var actual = World.Read<GlobalTransform>(b).Translation;
            Assert.True(Vector3.Distance(expected, actual) < 0.002f, $"step {i}: {expected}, {actual}");
        }

        Assert.True(Vector3.Distance(PositionOf(b), new Vector3(0.8f, 0.1f, 0f)) > 0.02f || kind == "Weld", "it did not move");
        Assert.True(StateOf(joint).Holds);
        Assert.Equal(node.GetSeparation(), StateOf(joint).Separation, 2e-3f);
        Assert.Equal(1, _h.Space.JointCount);
        Assert.Equal(1, _h.Space.ActiveJointCount);
        var value = node switch
        {
            HingeJoint3D hinge => hinge.GetAngle(),
            SliderJoint3D slider => slider.GetPosition(),
            DistanceJoint3D distance => distance.GetSeparation(),
            _ => float.NaN,
        };
        if (!float.IsNaN(value))
            Assert.Equal(value, StateOf(joint).Value, 5e-3f);
    }

    [Fact]
    public void TheDebugDrawShowsLimitsAndGreysAJointThatBroke()
    {
        var ball = Spawn(new Vector3(1, 0, 0));
        World.Get<Body3D>(ball).GravityScale = 0f;
        var joint = Join(Vector3.Zero, new BodyJoint3D(default, ball, JointKind3D.Hinge) { Axis = JointAxis.Between(-0.5f, 0.5f) });
        _h.Server.DebugDrawJoints = true;
        var lines = _h.Tree.Root.DebugLines;
        _h.Run(1);
        var limited = lines.LineCount;
        Assert.All(lines.Vertices.ToArray(), v => Assert.Equal(JointShapes3D.Holding, v.Color));

        World.Get<BodyJoint3D>(joint).Broken = true;
        lines.Clear();
        _h.Run(1);
        Assert.Equal(limited, lines.LineCount);
        Assert.All(lines.Vertices.ToArray(), v => Assert.Equal(JointShapes3D.Inactive, v.Color));

        World.Get<BodyJoint3D>(joint).Broken = false;
        lines.Clear();
        World.Get<BodyJoint3D>(joint).Axis = new JointAxis();
        _h.Run(1);
        Assert.NotEqual(limited, lines.LineCount); // no arc
    }

    [Fact]
    public void AJointToTheWorldHoldsWhereItIs()
    {
        var ball = Spawn(new Vector3(1, 5, 0));
        var joint = Join(new Vector3(0, 5, 0), new BodyJoint3D(default, ball));

        _h.RunSeconds(2);

        Assert.Equal(1f, Vector3.Distance(PositionOf(ball), new Vector3(0, 5, 0)), 0.01f);
        Assert.True(StateOf(joint).Holds);
        Assert.True(StateOf(joint).Force > 1f);
    }

    [Fact]
    public void AJointUnderABodyIsWhereTheBodyIs()
    {
        var post = Spawn(new Vector3(0, 5, 0), BodyMode.Static);
        var ball = Spawn(new Vector3(2, 5, 0));
        World.Spawn(new LocalTransform(new Vector3(1, 0, 0)), new Parent(post), new BodyJoint3D(post, ball));

        _h.RunSeconds(1.5f);

        Assert.Equal(1f, Vector3.Distance(PositionOf(ball), new Vector3(1, 5, 0)), 0.01f);
    }

    [Fact]
    public void AJointWaitsForItsBodies()
    {
        Spawn(new Vector3(0, -5, 0), BodyMode.Static);
        var ball = World.Spawn(new LocalTransform(new Vector3(1, 5, 0)), default(GlobalTransform));
        var joint = Join(new Vector3(0, 5, 0), new BodyJoint3D(default, ball));
        _h.Run(5);
        Assert.False(StateOf(joint).Holds);
        Assert.Equal((1, 0), (_h.Space.JointCount, _h.Space.ActiveJointCount));

        World.Add(ball, new Body3D(BodyMode.Dynamic));
        World.Add(ball, new Collider3D(new SphereShape3D { Radius = 0.2f }));
        _h.Run(5);
        Assert.True(StateOf(joint).Holds);
    }

    [Fact]
    public void OneThatTakesTooMuchBreaksOnceAndJoinsAgainWhereItsBodiesAre()
    {
        var events = World.ReadEvents<JointBroke>();
        var ball = Spawn(new Vector3(0, 4, 0));
        var joint = Join(new Vector3(0, 5, 0), new BodyJoint3D(default, ball, JointKind3D.Weld) { BreakForce = 30f });
        _h.Run(30);
        Assert.True(StateOf(joint).Holds);
        Assert.InRange(StateOf(joint).Force, 8f, 12f); // its weight

        World.Get<BodyVelocity3D>(ball).Linear = new Vector3(0, -20f, 0);
        _h.Run(1);
        var broke = Assert.Single(events.Read().ToArray());
        Assert.Equal(joint, broke.Joint);
        Assert.True(broke.Force > 30f);
        Assert.True(World.Read<BodyJoint3D>(joint).Broken);
        Assert.False(StateOf(joint).Holds);
        Assert.Equal(broke.Force, StateOf(joint).Force);
        _h.Run(30);
        Assert.True(PositionOf(ball).Y < 3f);
        Assert.Empty(events.Read().ToArray());

        World.Get<BodyVelocity3D>(ball).Linear = Vector3.Zero;
        World.Get<BodyJoint3D>(joint).Broken = false;
        var there = PositionOf(ball);
        _h.Run(30);
        Assert.True(StateOf(joint).Holds);
        Assert.Equal(0f, Vector3.Distance(there, PositionOf(ball)), 0.02f);
    }

    [Fact]
    public void ADisabledJointLetsGoAndPullsBackToItsPlace()
    {
        var ball = Spawn(new Vector3(0, 5, 0));
        World.Get<Body3D>(ball).GravityScale = 0f;
        var joint = Join(new Vector3(0, 5, 0), new BodyJoint3D(default, ball));
        _h.Run(5);

        World.Get<BodyJoint3D>(joint).Enabled = false;
        World.Get<BodyVelocity3D>(ball).Linear = new Vector3(1, 0, 0);
        _h.Run(30);
        Assert.InRange(PositionOf(ball).X, 0.4f, 0.51f);

        World.Get<BodyJoint3D>(joint).Enabled = true;
        _h.RunSeconds(1);
        Assert.Equal(0f, Vector3.Distance(PositionOf(ball), new Vector3(0, 5, 0)), 0.02f);
    }

    [Fact]
    public void ItsBodiesPassThroughEachOtherUnlessTheyMayNot()
    {
        var a = Spawn(new Vector3(0, 5, 0), BodyMode.Static);
        var b = Spawn(new Vector3(0.1f, 5, 0));
        World.Get<Body3D>(b).GravityScale = 0f;
        var joint = Join(new Vector3(0, 5, 0), new BodyJoint3D(a, b, JointKind3D.Slider));
        _h.RunSeconds(1);
        Assert.Equal(0.1f, PositionOf(b).X, 0.01f);

        World.Get<BodyJoint3D>(joint).BodiesCollide = true;
        _h.RunSeconds(1);
        Assert.True(PositionOf(b).X > 0.35f, $"{PositionOf(b)}");
    }

    [Fact]
    public void BodiesCollideAgainWhenTheirJointIsGone()
    {
        var a = Spawn(new Vector3(0, 5, 0), BodyMode.Static);
        var b = Spawn(new Vector3(0.1f, 5, 0));
        World.Get<Body3D>(b).GravityScale = 0f;
        var joint = Join(new Vector3(0, 5, 0), new BodyJoint3D(a, b, JointKind3D.Weld));
        _h.Run(30);

        World.Despawn(joint);
        _h.RunSeconds(1);

        Assert.True(Vector3.Distance(PositionOf(a), PositionOf(b)) > 0.3f);
        Assert.Equal(0, _h.Space.JointCount);
    }

    [Fact]
    public void AChangeCountsAtTheNextStep()
    {
        var post = Spawn(new Vector3(0, 5, 0), BodyMode.Static);
        var wheel = Spawn(new Vector3(0, 5, 1));
        var joint = Join(new Vector3(0, 5, 0.5f), new BodyJoint3D(post, wheel, JointKind3D.Hinge));
        _h.Run(10);
        Assert.Equal(0f, World.Read<BodyVelocity3D>(wheel).Angular.Z, 0.01f);

        ref var hinge = ref World.Get<BodyJoint3D>(joint);
        hinge.Axis = hinge.Axis.WithMotor(4f, 100f);
        _h.Run(30);
        Assert.Equal(4f, World.Read<BodyVelocity3D>(wheel).Angular.Z, 0.1f);

        World.Get<BodyJoint3D>(joint).Kind = JointKind3D.Weld;
        _h.Run(30);
        Assert.Equal(0f, World.Read<BodyVelocity3D>(wheel).Angular.Length(), 0.1f);
    }

    [Fact]
    public void AJointOutlivesItsBodiesAndWaitsForOthers()
    {
        var first = Spawn(new Vector3(1, 5, 0));
        var joint = Join(new Vector3(0, 5, 0), new BodyJoint3D(default, first));
        _h.Run(5);

        World.Despawn(first);
        _h.Run(5);
        Assert.False(StateOf(joint).Holds);

        var second = Spawn(new Vector3(-2, 5, 0));
        World.Get<BodyJoint3D>(joint).B = second;
        _h.RunSeconds(1);
        Assert.True(StateOf(joint).Holds);
        Assert.Equal(2f, Vector3.Distance(PositionOf(second), new Vector3(0, 5, 0)), 0.02f);
    }

    [Fact]
    public void ABodyKeepsItsJointsWhenItChangesItsMode()
    {
        var ball = Spawn(new Vector3(1, 5, 0));
        var joint = Join(new Vector3(0, 5, 0), new BodyJoint3D(default, ball));
        _h.Run(5);
        World.Get<Body3D>(ball).Mode = BodyMode.Kinematic;
        _h.Run(5);
        Assert.False(StateOf(joint).Holds); // nothing to move

        World.Get<Body3D>(ball).Mode = BodyMode.Dynamic;
        _h.RunSeconds(1);
        Assert.True(StateOf(joint).Holds);
        Assert.Equal(1f, Vector3.Distance(PositionOf(ball), new Vector3(0, 5, 0)), 0.02f);
    }

    [Fact]
    public void ACopyOfAPrefabJoinsItsOwnBodies()
    {
        var root = World.Spawn(LocalTransform.Identity);
        var post = World.Spawn(new LocalTransform(new Vector3(0, 5, 0)), new Parent(root), new Body3D(BodyMode.Static), new Collider3D(new SphereShape3D { Radius = 0.1f }));
        var ball = World.Spawn(new LocalTransform(new Vector3(1, 5, 0)), new Parent(root), new Body3D(BodyMode.Dynamic), new Collider3D(new SphereShape3D { Radius = 0.1f }));
        World.Spawn(new LocalTransform(new Vector3(0, 5, 0)), new Parent(root), new BodyJoint3D(post, ball));
        _h.Run(2); // the copies are of joints that hold already

        var prefab = Prefab.Capture(World, root);
        for (var i = 1; i <= 3; i++)
            World.Spawn(prefab, new LocalTransform(new Vector3(0, 0, i * 5f)));
        _h.Run(2);

        Assert.Equal((4, 4), (_h.Space.JointCount, _h.Space.ActiveJointCount));
    }

    [Fact]
    public void AStepWithJointsAllocatesNothing()
    {
        for (var chain = 0; chain < 20; chain++)
        {
            var above = default(Entity);
            for (var i = 0; i < 5; i++)
            {
                var link = Spawn(new Vector3(chain * 2f, 20f - i * 0.5f, i * 0.1f));
                var joint = Join(new Vector3(chain * 2f, 20.25f - i * 0.5f, i * 0.1f), new BodyJoint3D(above, link, (JointKind3D)(i % 6)));
                World.Get<BodyJoint3D>(joint).BreakForce = 1e6f;
                above = link;
            }
        }

        _h.Run(60);
        Assert.Equal(0, AllocationGate.SmallestWindow(() => _h.Run(10)));
        Assert.Equal((100, 100), (_h.Space.JointCount, _h.Space.ActiveJointCount));
    }
}
