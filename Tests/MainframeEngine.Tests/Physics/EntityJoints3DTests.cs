using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine.Tests.Physics;

/// <summary><see cref="BodyJoint3D"/>s (ADR 0369): what a game does to them while they hold. How well each holds is in <see cref="Joints3DTests"/>.</summary>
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

    [Fact]
    public void JointsThatBreakInOneStepAreToldInTheOrderTheyWereMade()
    {
        var events = World.ReadEvents<JointBroke>();
        var joints = new Entity[4];
        for (var i = 0; i < joints.Length; i++)
        {
            var box = Spawn(new Vector3(i * 2, 4, 0));
            World.Get<Body3D>(box).Mass = 10f;
            joints[i] = Join(new Vector3(i * 2, 5, 0), new BodyJoint3D(default, box) { BreakForce = 1f });
        }

        _h.Run(3);
        Assert.Equal(joints, events.Read().ToArray().Select(static broke => broke.Joint));
        Assert.Equal((4, 0), (_h.Space.JointCount, _h.Space.ActiveJointCount));
        Assert.Equal(4, _h.Space.BrokenJointTotal);
    }
}
