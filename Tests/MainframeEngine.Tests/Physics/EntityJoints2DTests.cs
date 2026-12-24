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

    public static TheoryData<string> Kinds =>
        ["Pin", "PinLimit", "PinMotor", "PinSpring", "Spring", "Slider", "SliderMotor", "Groove", "Weld", "SoftWeld", "Wheel", "Motor"];

    private static Joint2D Node(string kind) => kind switch
    {
        "Pin" => new PinJoint2D { ConstraintHertz = 20f, ConstraintDampingRatio = 1f },
        "PinLimit" => new PinJoint2D { AngularLimitEnabled = true, AngularLimitLower = -0.3f, AngularLimitUpper = 0.4f },
        "PinMotor" => new PinJoint2D { MotorEnabled = true, MotorTargetVelocity = 3f, MotorMaxTorque = 5e6f },
        "PinSpring" => new PinJoint2D { SpringEnabled = true, SpringHertz = 2f, SpringDampingRatio = 0.3f, SpringTargetAngle = 0.5f },
        "Spring" => new DampedSpringJoint2D { Length = 100f, RestLength = 60f, SpringHertz = 2f, SpringDampingRatio = 0.2f },
        "Slider" => new SliderJoint2D { UseLimit = true, LowerTranslation = -20f, UpperTranslation = 50f },
        "SliderMotor" => new SliderJoint2D { MotorEnabled = true, MotorTargetVelocity = 40f, MotorMaxForce = 1e5f },
        "Groove" => new GrooveJoint2D { Length = 80f, InitialOffset = 30f },
        "Weld" => new WeldJoint2D(),
        "SoftWeld" => new WeldJoint2D { LinearHertz = 4f, AngularHertz = 3f, LinearDampingRatio = 0.4f, AngularDampingRatio = 0.5f },
        "Wheel" => new WheelJoint2D
        {
            MotorEnabled = true,
            MotorTargetVelocity = 5f,
            MotorMaxTorque = 1e6f,
            SpringEnabled = true,
            SpringHertz = 3f,
            SpringDampingRatio = 0.6f,
            UseLimit = true,
            LowerTranslation = -10f,
            UpperTranslation = 15f
        },
        _ => new MotorJoint2D { LinearOffset = new Vector2(20f, -10f), AngularOffset = 0.3f },
    };

    [Theory]
    [MemberData(nameof(Kinds))]
    public void AJointHoldsAsTheNodeDoes(string kind)
    {
        using var other = new PhysicsHarness2D();
        other.AddStaticBox(Vector2.Zero, new Vector2(40), name: "Post");
        var arm = other.AddBox(new Vector2(80, 10), 40, "Arm");
        arm.CanSleep = false;
        var node = Node(kind);
        node.Position = new Vector2(30, 5);
        node.Rotation = 0.3f;
        node.NodeA = "../Post";
        node.NodeB = "../Arm";
        other.Add(node);

        var a = Spawn(Vector2.Zero, BodyMode.Static);
        var b = Spawn(new Vector2(80, 10));
        var joint = World.Spawn(new LocalTransform2D(new Vector2(30, 5)) { Rotation = 0.3f }, BodyJoint2D.From(node) with { A = a, B = b }, default(JointState));
        if (node is MotorJoint2D motor)
            World.Add(joint, JointPull2D.From(motor));
        else if (node is WeldJoint2D { LinearHertz: > 0f } weld)
            World.Add(joint, JointPull2D.From(weld));

        for (var i = 0; i < 90; i++)
        {
            if (i == 30)
            {
                arm.LinearVelocity += new Vector2(100, -200);
                World.Get<BodyVelocity2D>(b).Linear += new Vector2(100, -200);
            }

            other.Run(1);
            _h.Run(1);
            var its = World.Read<GlobalTransform2D>(b).Value;
            Assert.True(Vector2.Distance(arm.Position, its.Origin) < 0.1f, $"step {i}: {arm.Position}, {its.Origin}");
            Assert.Equal(0f, MathF.Sin(arm.Rotation - its.Rotation), 5e-3f);
        }

        Assert.True(StateOf(joint).Holds);
        Assert.Equal((1, 1), (_h.Space.JointCount, _h.Space.ActiveJointCount));
        var value = node switch
        {
            PinJoint2D pin => pin.GetAngle(),
            SliderJoint2D slider => slider.GetTranslation(),
            _ => float.NaN,
        };
        if (!float.IsNaN(value))
            Assert.Equal(value, StateOf(joint).Value, 0.05f);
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
