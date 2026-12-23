using System.Numerics;

namespace MainframeEngine.Tests.Physics;

/// <summary>Bodies, gravity, layers, signals and lifecycle on the Jitter2-backed 3D server.</summary>
public class Physics3DTests : IDisposable
{
    private readonly PhysicsHarness3D _h;

    public Physics3DTests()
        : this(jolt: false)
    {
    }

    protected Physics3DTests(bool jolt) => _h = new PhysicsHarness3D(jolt: jolt);

    public void Dispose() => _h.Dispose();

    [Fact]
    public void FreeFallFollowsGravity()
    {
        var box = _h.AddBox(new Vector3(0, 100, 0));
        box.LinearDamp = 0;
        _h.RunSeconds(1f);

        var v = box.LinearVelocity;
        Assert.InRange(v.Y, -9.81f * 1.03f, -9.81f * 0.97f);
        // s ≈ g t² / 2; the node shows the interpolated pose (one step behind at a whole-step frame) and a new body
        // starts simulating on its second step.
        Assert.InRange(box.Position.Y, 100 - 4.95f, 100 - 4.5f);
        Assert.Equal(0, box.Position.X, 3);
    }

    [Fact]
    public void DisabledBodiesLeaveTheSpaceAndRejoinWhereTheyAreWhenEnabled()
    {
        // Godot's DisableMode.Remove: a disabled body neither falls, collides nor shows up in queries.
        _h.AddFloor();
        var holder = _h.Add(new Node3D { Name = "Holder", Position = new Vector3(0, 5, 0) });
        var box = new RigidBody3D { Name = "Held" };
        box.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = Vector3.One } });
        holder.ProcessMode = ProcessMode.Disabled;
        holder.AddChild(box);
        _h.Run(30);

        Assert.Null(box.Space);
        Assert.Equal(5, box.GlobalPosition.Y, 4);
        Assert.False(_h.Query.RayCast(new Vector3(0, 10, 0), new Vector3(0, 3, 0), out _));

        // Enabled again (here by its own mode, as the game does after reparenting): back in the space, at its node's
        // transform, simulated from rest; an impulse right away is not lost.
        holder.RemoveChild(box);
        _h.Scene.AddChild(box);
        Assert.NotNull(box.Space); // the scene is not disabled: it joins on entry
        box.ProcessMode = ProcessMode.Disabled;
        Assert.Null(box.Space);
        box.ProcessMode = ProcessMode.Inherit;
        Assert.NotNull(box.Space);
        box.GlobalPosition = new Vector3(0, 5, 0);
        box.ApplyImpulse(new Vector3(2, 0, 0));
        Assert.Equal(2, box.LinearVelocity.X, 3);
        Assert.True(_h.Query.RayCast(new Vector3(0, 10, 0), new Vector3(0, 3, 0), out var hit));
        Assert.Same(box, hit.Collider);
        _h.RunSeconds(0.5f);
        Assert.True(box.GlobalPosition.Y < 5);
        Assert.True(box.GlobalPosition.X > 0.5f);

        // Disabling keeps the velocity for the next enable, like leaving the tree.
        var velocity = box.LinearVelocity;
        box.ProcessMode = ProcessMode.Disabled;
        Assert.Null(box.Space);
        Assert.Equal(velocity, box.LinearVelocity);
    }

    [Fact]
    public void ASmallBallDroppedOnALargeBoxComesToRestWithoutSpinningAway()
    {
        // A golf ball (4.46 cm) dropped 0.94 m onto a 125 m ground box, as in Driving Range. Jitter2's auxiliary contact
        // points sit ~1 % of the radius off the sphere's centre line; the ball used to spin up and roll away (ADR 0134).
        var ground = _h.Add(new StaticBody3D { Name = "Ground", Position = new Vector3(45f, -5f, -5.5f) });
        ground.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = new Vector3(125f, 10f, 130f) } });
        var ball = _h.Add(new RigidBody3D { Name = "Ball", Position = new Vector3(3.464f, 0.986f, -7.938f) });
        ball.AddChild(new CollisionShape3D { Shape = new SphereShape3D { Radius = 0.0446f } });

        _h.RunSeconds(4f);

        Assert.True(ball.AngularVelocity.Length() < 1e-3f, $"spinning at {ball.AngularVelocity}");
        Assert.Equal(3.464f, ball.GlobalPosition.X, 3);
        Assert.Equal(-7.938f, ball.GlobalPosition.Z, 3);
        Assert.InRange(ball.GlobalPosition.Y, 0.0446f - 0.0105f, 0.0446f); // Jitter2 lets bodies settle up to 1 cm in
    }

    [Fact]
    public void ABallRollingOnABoxKeepsItsLineAndSlowsDown()
    {
        var ground = _h.Add(new StaticBody3D { Name = "Ground", Position = new Vector3(0, -5f, 0) });
        ground.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = new Vector3(100f, 10f, 100f) } });
        var ball = _h.Add(new RigidBody3D { Name = "Ball", Position = new Vector3(0, 0.04f, 0), LinearDamp = 0.1f, AngularDamp = 0.1f });
        ball.AddChild(new CollisionShape3D { Shape = new SphereShape3D { Radius = 0.0446f } });
        _h.Run(1);
        ball.LinearVelocity = new Vector3(0, 0, -2f);

        _h.RunSeconds(3f);

        Assert.Equal(0f, ball.GlobalPosition.X, 3);
        Assert.InRange(ball.LinearVelocity.Z, -2f, -0.5f);
        Assert.True(ball.LinearVelocity.Length() < 2f);
    }

    [Fact]
    public void BoxFallsAndComesToRestOnTheFloorThenSleeps()
    {
        _h.AddFloor();
        var box = _h.AddBox(new Vector3(0, 4, 0));
        var sleepChanges = 0;
        box.SleepingStateChanged += () => sleepChanges++;

        _h.RunSeconds(0.3f);
        Assert.True(box.Position.Y < 4);
        Assert.True(box.LinearVelocity.Y < 0);

        _h.RunSeconds(4f);
        Assert.InRange(box.Position.Y, 0.45f, 0.55f);
        Assert.True(box.LinearVelocity.Length() < 0.05f);
        Assert.True(box.Sleeping);
        Assert.Equal(1, sleepChanges);

        // An impulse wakes it.
        box.ApplyImpulse(new Vector3(0, 5, 0));
        _h.Run(2);
        Assert.False(box.Sleeping);
        Assert.Equal(2, sleepChanges);
    }

    [Fact]
    public void StaticBodiesDoNotMoveAndMovingThemByCodeTeleports()
    {
        var floor = _h.AddFloor();
        _h.RunSeconds(0.5f);
        Assert.Equal(-0.5f, floor.Position.Y);

        floor.Position = new Vector3(0, -10.5f, 0);
        var box = _h.AddBox(new Vector3(0, -9, 0));
        _h.RunSeconds(2f);
        Assert.InRange(box.Position.Y, -9.55f, -9.45f);
    }

    [Fact]
    public void LayersAndMasksUseOrSemantics()
    {
        _h.AddFloor(layer: CollisionLayers.Layer(1), mask: CollisionLayers.Layer(1));
        // Different layer, scans nothing: the floor scans layer 1 only → no collision.
        var ghost = _h.AddBox(new Vector3(-3, 2, 0), name: "Ghost");
        ghost.CollisionLayer = CollisionLayers.Layer(2);
        ghost.CollisionMask = 0;
        // Layer 1 but scans nothing: the floor scans layer 1 → collides (either side scanning is enough).
        var oneWay = _h.AddBox(new Vector3(3, 2, 0), name: "OneWay");
        oneWay.CollisionMask = 0;

        _h.RunSeconds(2f);
        Assert.True(ghost.Position.Y < -5, $"ghost at {ghost.Position}");
        Assert.InRange(oneWay.Position.Y, 0.45f, 0.55f);
    }

    [Fact]
    public void ChangingTheMaskOfARestingBodyAppliesImmediately()
    {
        var floor = _h.AddFloor();
        var box = _h.AddBox(new Vector3(0, 0.5f, 0));
        _h.RunSeconds(3f); // asleep on the floor
        Assert.True(box.Sleeping);

        floor.CollisionMask = 0;
        box.CollisionMask = 0;
        box.CollisionLayer = CollisionLayers.Layer(3);
        _h.RunSeconds(1f);
        Assert.True(box.Position.Y < -1, $"box at {box.Position}");
    }

    [Fact]
    public void GravityScaleAndAxisLocks()
    {
        var floating = _h.AddBox(new Vector3(-5, 10, 0), name: "Floating");
        floating.GravityScale = 0;
        var heavy = _h.AddBox(new Vector3(0, 100, 0), name: "Heavy");
        heavy.GravityScale = 2;
        heavy.LinearDamp = 0;
        var locked = _h.AddBox(new Vector3(5, 10, 0), name: "Locked");
        locked.GravityScale = 0;
        locked.AxisLocks = AxisLock.LinearX | AxisLock.AngularX | AxisLock.AngularY | AxisLock.AngularZ;

        _h.Run(1);
        locked.ApplyImpulse(new Vector3(3, 3, 0), locked.GlobalPosition + new Vector3(0, 0.5f, 0.5f));
        _h.RunSeconds(1f);

        Assert.Equal(10, floating.Position.Y, 3);
        Assert.InRange(heavy.LinearVelocity.Y, -19.62f * 1.03f, -19.62f * 0.97f);
        Assert.Equal(5, locked.Position.X, 3);
        Assert.True(locked.Position.Y > 11);
        Assert.Equal(Quaternion.Identity, locked.Rotation);
    }

    [Fact]
    public void ContactMonitorReportsBodyEnteredAndExitedOnce()
    {
        var floor = _h.AddFloor();
        var box = _h.AddBox(new Vector3(0, 1.5f, 0));
        box.ContactMonitor = true;
        var log = new List<string>();
        box.BodyEntered += n => log.Add("enter " + n.Name);
        box.BodyExited += n => log.Add("exit " + n.Name);

        _h.RunSeconds(1.5f);
        Assert.Equal(["enter Floor"], log);

        box.Teleport(Transform3D.FromTrs(new Vector3(0, 10, 0), Quaternion.Identity, Vector3.One));
        _h.Run(2);
        Assert.Equal(["enter Floor", "exit Floor"], log);
        Assert.Same(floor, floor); // keep the floor alive for the exit
    }

    [Fact]
    public void FreeingATouchedBodyReportsExitImmediately()
    {
        var floor = _h.AddFloor();
        var box = _h.AddBox(new Vector3(0, 0.5f, 0));
        box.ContactMonitor = true;
        var log = new List<string>();
        box.BodyExited += n => log.Add("exit " + n.Name + (Node.IsInstanceValid(n) ? "" : " (freed)"));
        _h.RunSeconds(0.5f);

        floor.Free();
        Assert.Equal(["exit Floor"], log);
        _h.RunSeconds(0.5f);
        Assert.Single(log);
        Assert.True(box.Position.Y < 0); // falling now
    }

    [Fact]
    public void AreaReportsBodiesEnteringAndLeaving()
    {
        var area = _h.AddArea(new Vector3(0, 5, 0), new Vector3(4, 2, 4));
        var box = _h.AddBox(new Vector3(0, 9, 0));
        var log = new List<string>();
        area.BodyEntered += n => log.Add($"enter {n.Name}");
        area.BodyExited += n => log.Add($"exit {n.Name}");

        var overlapping = new List<Node3D>();
        var sawInside = false;
        for (var i = 0; i < 180; i++)
        {
            _h.Run(1);
            overlapping.Clear();
            if (area.GetOverlappingBodies(overlapping) == 1)
            {
                sawInside = true;
                Assert.Same(box, overlapping[0]);
                Assert.True(area.OverlapsBody(box));
            }
        }

        Assert.True(sawInside);
        Assert.Equal(["enter Box", "exit Box"], log);
        Assert.False(area.HasOverlappingBodies());
    }

    [Fact]
    public void AreasDetectStaticAndCharacterBodiesFilteredByTheirMask()
    {
        var area = _h.AddArea(new Vector3(0, 0, 0), new Vector3(10, 10, 10));
        var wall = _h.AddStaticBox(new Vector3(2, 0, 0), Vector3.One);
        var hidden = _h.AddStaticBox(new Vector3(-2, 0, 0), Vector3.One, name: "Hidden");
        hidden.CollisionLayer = CollisionLayers.Layer(4);
        var character = _h.Add(new CharacterBody3D { Name = "Character", Position = new Vector3(0, 2, 0) });
        character.AddChild(new CollisionShape3D { Shape = new CapsuleShape3D() });

        var entered = new List<Node3D>();
        area.BodyEntered += entered.Add;
        _h.Run(2);

        Assert.Equal(2, entered.Count);
        Assert.Contains(wall, entered);
        Assert.Contains(character, entered);

        // Monitoring off drops the overlaps with exits.
        var exited = new List<Node3D>();
        area.BodyExited += exited.Add;
        area.Monitoring = false;
        _h.Run(1);
        Assert.Equal(2, exited.Count);
        Assert.False(area.HasOverlappingBodies());
    }

    [Fact]
    public void LeavingTheTreeInsideAnAreaReportsExitAndQueueFreeDuringSignalsIsSafe()
    {
        var area = _h.AddArea(Vector3.Zero, new Vector3(6, 6, 6));
        var a = _h.AddBox(new Vector3(-1, 0, 0), name: "A");
        var b = _h.AddBox(new Vector3(1, 0, 0), name: "B");
        a.GravityScale = b.GravityScale = 0;
        var log = new List<string>();
        area.BodyEntered += n =>
        {
            log.Add("enter " + n.Name);
            if (n == a)
            {
                b.Free();      // immediate: B leaves the tree while its own "enter" is still queued
                a.QueueFree(); // deferred to the end of the frame
            }
        };
        area.BodyExited += n => log.Add("exit " + n.Name);

        _h.Run(1);
        // B left while its "enter" was still queued: neither is reported. A leaves at the end of the frame.
        Assert.Equal(["enter A", "exit A"], log);
        Assert.False(Node.IsInstanceValid(a));
        Assert.Equal(1, _h.Space.ObjectCount);
        _h.Run(3);
        Assert.Equal(2, log.Count);
    }

    [Fact]
    public void AreasDetectEachOtherEnteringAndLeaving()
    {
        var sensor = _h.AddArea(Vector3.Zero, new Vector3(2, 2, 2), "Sensor");
        var other = _h.AddArea(new Vector3(10, 0, 0), new Vector3(2, 2, 2), "Other");
        var log = new List<string>();
        sensor.AreaEntered += a => log.Add("sensor+" + a.Name);
        sensor.AreaExited += a => log.Add("sensor-" + a.Name);
        other.AreaEntered += a => log.Add("other+" + a.Name);
        other.AreaExited += a => log.Add("other-" + a.Name);
        sensor.BodyEntered += n => log.Add("body " + n.Name);
        _h.Run(2);
        Assert.Empty(log);

        other.Position = new Vector3(1.5f, 0, 0); // shapes overlap by half a metre
        _h.Run(1);
        Assert.Equal(["sensor+Other", "other+Sensor"], log);
        var overlapping = new List<Area3D>();
        Assert.Equal(1, sensor.GetOverlappingAreas(overlapping));
        Assert.Same(other, overlapping[0]);
        Assert.True(sensor.OverlapsArea(other));
        Assert.True(sensor.HasOverlappingAreas());
        Assert.False(sensor.HasOverlappingBodies()); // areas are not bodies

        other.Position = new Vector3(2.1f, 0, 0); // bounds apart by 0.1 m
        _h.Run(1);
        Assert.Equal(["sensor+Other", "other+Sensor", "sensor-Other", "other-Sensor"], log);
        Assert.False(sensor.HasOverlappingAreas());
    }

    [Fact]
    public void AreaDetectionHonoursMaskMonitoringAndMonitorable()
    {
        // The player's interaction sensor: monitoring, not monitorable, scanning the interactable layer.
        var sensor = _h.AddArea(Vector3.Zero, new Vector3(4, 4, 4), "Sensor");
        sensor.Monitorable = false;
        sensor.CollisionMask = CollisionLayers.Layer(2);
        var interactable = _h.AddArea(Vector3.Zero, Vector3.One, "Interactable");
        interactable.Monitoring = false;
        interactable.CollisionLayer = CollisionLayers.Layer(2);
        var decor = _h.AddArea(new Vector3(1, 0, 0), Vector3.One, "Decor"); // layer 1: not in the sensor's mask
        var log = new List<string>();
        foreach (var area in new[] { sensor, interactable, decor })
        {
            var name = area.Name;
            area.AreaEntered += a => log.Add($"{name}+{a.Name}");
            area.AreaExited += a => log.Add($"{name}-{a.Name}");
        }

        _h.Run(1);
        // Decor scans layer 1: the sensor isn't monitorable and the interactable is on layer 2.
        Assert.Equal(["Sensor+Interactable"], log);

        interactable.Monitorable = false;
        _h.Run(1);
        Assert.Equal(["Sensor+Interactable", "Sensor-Interactable"], log);

        interactable.Monitorable = true;
        _h.Run(1);
        sensor.Monitoring = false;
        _h.Run(1);
        Assert.Equal(["Sensor+Interactable", "Sensor-Interactable", "Sensor+Interactable", "Sensor-Interactable"], log);
        Assert.False(sensor.HasOverlappingAreas());
    }

    [Fact]
    public void FreeingAnAreaOrDisablingItsShapeReportsAreaExited()
    {
        var sensor = _h.AddArea(Vector3.Zero, new Vector3(4, 4, 4), "Sensor");
        var picked = _h.AddArea(new Vector3(-1, 0, 0), Vector3.One, "Picked");
        var gathered = _h.AddArea(new Vector3(1, 0, 0), Vector3.One, "Gathered");
        picked.Monitoring = gathered.Monitoring = false;
        var log = new List<string>();
        sensor.AreaEntered += a => log.Add("+" + a.Name);
        sensor.AreaExited += a => log.Add("-" + a.Name);
        _h.Run(1);
        Assert.Equal(["+Picked", "+Gathered"], log);

        picked.Free(); // immediate, like a body leaving the tree
        Assert.Equal(["+Picked", "+Gathered", "-Picked"], log);

        ((CollisionShape3D)gathered.GetChild(0)).Disabled = true; // GatherNode turns its shape off once picked
        _h.Run(1);
        Assert.Equal(["+Picked", "+Gathered", "-Picked", "-Gathered"], log);
        _h.Run(3);
        Assert.Equal(4, log.Count);
    }

    [Fact]
    public void SignalsAreDispatchedExitsFirstThenEntersInCreationOrder()
    {
        var left = _h.AddArea(new Vector3(-5, 0, 0), new Vector3(2, 2, 2), "Left");
        var right = _h.AddArea(new Vector3(5, 0, 0), new Vector3(2, 2, 2), "Right");
        var first = _h.AddBox(new Vector3(-5, 0, 0), 0.5f, "First");
        var second = _h.AddBox(new Vector3(-5, 0.2f, 0), 0.5f, "Second");
        first.GravityScale = second.GravityScale = 0;
        first.CollisionLayer = CollisionLayers.Layer(2); // the boxes don't collide with each other
        first.CollisionMask = 0;
        second.CollisionLayer = CollisionLayers.Layer(3);
        second.CollisionMask = 0;
        left.CollisionMask = right.CollisionMask = CollisionLayers.Layer(2) | CollisionLayers.Layer(3);

        var log = new List<string>();
        foreach (var area in new[] { left, right })
        {
            var name = area.Name;
            area.BodyEntered += n => log.Add($"{name}+{n.Name}");
            area.BodyExited += n => log.Add($"{name}-{n.Name}");
        }

        _h.Run(1);
        Assert.Equal(["Left+First", "Left+Second"], log);
        log.Clear();

        // Both move from Left to Right in one step: every exit is dispatched before any enter.
        second.Teleport(Transform3D.FromTrs(new Vector3(5, 0.2f, 0), Quaternion.Identity, Vector3.One));
        first.Teleport(Transform3D.FromTrs(new Vector3(5, 0, 0), Quaternion.Identity, Vector3.One));
        _h.Run(1);
        Assert.Equal(["Left-First", "Left-Second", "Right+First", "Right+Second"], log);
    }

    [Fact]
    public void SignalsFireAfterTheStepOnTheMainThread()
    {
        _h.AddFloor();
        var box = _h.AddBox(new Vector3(0, 0.6f, 0));
        box.ContactMonitor = true;
        var thread = Environment.CurrentManagedThreadId;
        var steps = -1L;
        box.BodyEntered += _ =>
        {
            Assert.Equal(thread, Environment.CurrentManagedThreadId);
            steps = _h.Space.StepCount;
        };
        _h.Run(30);
        Assert.True(steps >= 1);
    }

    [Fact]
    public void BodiesJoinAndLeaveTheSpaceWithTheTree()
    {
        var box = new RigidBody3D { Name = "Box" };
        box.AddChild(new CollisionShape3D { Shape = new SphereShape3D() });
        Assert.Null(box.Space);

        _h.Add(box);
        Assert.NotNull(box.Space);
        Assert.Equal(1, _h.Space.ObjectCount);

        _h.Scene.RemoveChild(box);
        Assert.Null(box.Space);
        Assert.Equal(0, _h.Space.ObjectCount);

        _h.Add(box); // re-entry recreates the body at the node's pose
        Assert.Equal(1, _h.Space.ObjectCount);
        box.QueueFree();
        _h.Run(1);
        Assert.Equal(0, _h.Space.ObjectCount);
    }

    [Fact]
    public void QueueFreeFromPhysicsProcessIsSafe()
    {
        _h.AddFloor();
        var victim = _h.AddBox(new Vector3(0, 3, 0), name: "Victim");
        var killer = _h.Add(new FreeOnPhysicsStep(victim, atStep: 5));
        _h.Run(20);
        Assert.True(killer.Done);
        Assert.False(Node.IsInstanceValid(victim));
        Assert.Equal(1, _h.Space.ObjectCount);
    }

    [Fact]
    public void ShapeChangesRebuildTheBody()
    {
        _h.AddFloor();
        var box = _h.AddBox(new Vector3(0, 0.5f, 0));
        _h.RunSeconds(1f);
        Assert.InRange(box.Position.Y, 0.45f, 0.55f);

        var shape = (BoxShape3D)((CollisionShape3D)box.GetChild(0)).Shape!;
        shape.Size = new Vector3(3);
        _h.RunSeconds(1.5f);
        Assert.InRange(box.Position.Y, 1.45f, 1.55f);

        ((CollisionShape3D)box.GetChild(0)).Position = new Vector3(0, 1, 0); // shape raised inside the body
        _h.RunSeconds(1.5f);
        Assert.InRange(box.Position.Y, 0.45f, 0.55f);
    }

    [Fact]
    public void KinematicBodiesMoveByVelocityOrByCodeAndPushDynamicBodies()
    {
        _h.AddFloor();
        var pusher = new RigidBody3D { Name = "Pusher", Mode = RigidBodyMode.Kinematic, Position = new Vector3(-3, 0.5f, 0) };
        pusher.AddChild(new CollisionShape3D { Shape = new BoxShape3D() });
        _h.Add(pusher);
        var crate = _h.AddBox(new Vector3(0, 0.5f, 0), name: "Crate");
        _h.RunSeconds(0.5f);

        pusher.LinearVelocity = new Vector3(2, 0, 0);
        _h.RunSeconds(2f);
        Assert.InRange(pusher.Position.X, 0.9f, 1.1f); // -3 + 2 × 2 s (velocity starts the next step)
        Assert.True(crate.Position.X > 1.4f, $"crate at {crate.Position}");
        Assert.InRange(pusher.Position.Y, 0.49f, 0.51f); // not pushed back, no gravity

        pusher.LinearVelocity = Vector3.Zero;
        pusher.Position = new Vector3(-10, 0.5f, 0); // moved by code: reached in one step
        _h.Run(2);
        Assert.Equal(-10, pusher.Position.X, 2);
    }

    [Fact]
    public void ServerDisposalDetachesNodes()
    {
        var box = _h.AddBox(Vector3.Zero);
        Assert.NotNull(box.Space);
        _h.Server.Dispose();
        Assert.Null(box.Space);
        Assert.Null(_h.Tree.Root.World3D.PhysicsSpace);
        Assert.False(_h.Query.RayCast(new Vector3(0, 5, 0), new Vector3(0, -5, 0), out _));
    }

    [Fact]
    public void PhysicsServerForRegistersADefaultServer()
    {
        var tree = new SceneTree();
        try
        {
            var box = new RigidBody3D();
            tree.Root.AddChild(box);
            var server = tree.Servers.Get<PhysicsServer3D>();
            Assert.NotNull(server);
            Assert.Same(server, PhysicsServer3D.For(tree));
            Assert.Same(server.Spaces[0], box.Space);
        }
        finally
        {
            tree.Shutdown();
            tree.Servers.Dispose();
        }
    }

    private sealed class FreeOnPhysicsStep(Node victim, int atStep) : Node
    {
        private int _steps;

        public bool Done { get; private set; }

        protected override void OnPhysicsProcess(float delta)
        {
            if (++_steps != atStep)
                return;
            victim.QueueFree();
            Done = true;
        }
    }
}
