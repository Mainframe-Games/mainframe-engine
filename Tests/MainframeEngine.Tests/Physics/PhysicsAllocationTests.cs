using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine.Tests.Physics;

/// <summary>
/// The physics allocation gate: steady-state physics frames over ~500 bodies (stepping, interpolation, contacts,
/// triggers, characters, debug draw, queries) allocate no managed memory on the main thread, with
/// and without job workers. Runs alone: it allocates heavily while setting up, which would disturb other tests' allocation gates.
/// </summary>
[Collection(nameof(SerialAllocationGates))]
public sealed class PhysicsAllocationTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    public void SteadyState3DPhysicsDoesNotAllocate(int workers)
    {
        using var h = new PhysicsHarness3D(new PhysicsSettings3D { MaxWorkers = workers });
        h.Server.DebugDrawEnabled = true;
        WalkSystems.AddSystems(h.Tree.Schedules);
        h.AddFloor(size: 200);
        // 480 boxes in a loose grid falling onto the floor and stacking a little; some report contacts.
        for (var i = 0; i < 480; i++)
        {
            var box = h.AddBox(new Vector3(i % 24 * 1.6f - 19, 0.5f + i / 240 * 1.2f, i / 24 % 10 * 1.6f - 8));
            h.BodyOf(box).ReportsContacts = i % 8 == 0;
            h.BodyOf(box).CanSleep = i % 2 == 0; // half keep simulating forever
        }

        h.World.Spawn(new LocalTransform(new Vector3(0, 1, 0)), new Trigger3D(), new Collider3D(new BoxShape3D { Size = new Vector3(10, 2, 10) }));
        var capsule = new CapsuleShape3D { Radius = 0.4f, Height = 1.8f };
        for (var i = 0; i < 4; i++)
        {
            var character = h.AddBody(new Vector3(-30 + i * 3, 1, 30), capsule, BodyMode.Kinematic);
            h.World.Add(character, new Character3D());
            h.World.Add(character, new Walk { Velocity = new Vector3(0.5f, 0, -0.2f) });
        }

        var query = h.Query;
        var results = new List<Entity>(64);
        var probe = new SphereShape3D { Radius = 0.5f };
        var probeAt = Transform3D.FromTrs(new Vector3(0, 5, 0), Quaternion.Identity, Vector3.One);

        void Frame(float delta)
        {
            h.Run(1, delta);
            query.RayCast(new Vector3(0.3f, 10, 0.3f), new Vector3(0.3f, -10, 0.3f), out _);
            query.ShapeCast(probe, probeAt, new Vector3(0, -10, 0), out _);
            results.Clear();
            query.IntersectShape(probe, probeAt, results);
            query.IntersectPoint(new Vector3(0.1f, 0.1f, 0.1f), results);
            h.Tree.Root.DebugLines.Clear(); // what the render server does each frame
        }

        // Warm-up: bodies settle, lists and pools reach their size, everything is JIT-compiled. Mixed frame lengths
        // exercise interpolation with zero, one and two steps per frame.
        for (var i = 0; i < 240; i++)
            Frame(i % 3 == 0 ? 1f / 90 : 1f / 40);

        var allocated = AllocationGate.SmallestWindow(() =>
        {
            for (var i = 0; i < 120; i++)
                Frame(i % 3 == 0 ? 1f / 90 : 1f / 40);
        });

        Assert.True(allocated == 0, $"steady-state 3D physics frames allocated {allocated} bytes");
        Assert.True(h.Space.ObjectCount > 480);
    }
}

/// <summary>
/// The 3D joint allocation gate (ADR 0211): 370 joints (hinged chains with motors and springs, pinned chains, sprung
/// sliders, distance springs, cone-twists, breakable welds, and 6-DOF joints with limits, motors, springs and breaking:
/// G9.10b, ADR 0234) step, read their state and draw their debug lines without allocating.
/// </summary>
[Collection(nameof(SerialAllocationGates))]
public sealed class JointAllocationTests
{
    [Fact]
    public void SteadyState3DJointsDoNotAllocate()
    {
        using var h = new PhysicsHarness3D();
        h.Server.DebugDrawEnabled = true;
        h.AddFloor(size: 200);
        var joints = JointGate.AddJoints(h);
        Assert.True(joints.Count >= 300, $"{joints.Count} joints");

        var sum = 0f;
        void Frame()
        {
            h.Run(1);
            foreach (var joint in joints)
                sum += h.World.Read<JointState>(joint).Force;
            h.Tree.Root.DebugLines.Clear();
        }

        // Warm-up: bodies settle, lists and pools reach their size, everything is JIT-compiled.
        for (var i = 0; i < 240; i++)
            Frame();
        var allocated = AllocationGate.SmallestWindow(() =>
        {
            for (var i = 0; i < 300; i++)
                Frame();
        });
        Assert.Equal(0, allocated);
        Assert.True(float.IsFinite(sum));
        Assert.Equal(joints.Count, h.Space.JointCount);
    }
}

/// <summary>Builds the joint allocation gate's scene.</summary>
internal static class JointGate
{
    public static List<Entity> AddJoints(PhysicsHarness3D h)
    {
        var joints = new List<Entity>();
        var ball = new SphereShape3D { Radius = 0.15f };

        // The parts collide with the floor only, not with each other: contacts between folding chains come and go
        // chaotically, and what the library allocates for new contact pairs is not what this gate measures.
        Entity Part(Vector3 at, Shape3D shape)
        {
            var part = h.AddBody(at, shape);
            h.BodyOf(part).Layer = 2;
            return part;
        }

        Entity Box(Vector3 at, float size) => Part(at, new BoxShape3D { Size = new Vector3(size) });

        Entity Join(BodyJoint3D joint, Vector3 at)
        {
            var entity = h.World.Spawn(new LocalTransform(at), joint, default(JointState));
            joints.Add(entity);
            return entity;
        }

        // 10 hinged chains of 10 planks (the first with a motor), and 10 pinned chains of 10 balls.
        for (var c = 0; c < 10; c++)
        {
            var z = c * 3f - 15f;
            var last = default(Entity);
            for (var i = 0; i < 10; i++)
            {
                var plank = Box(new Vector3(i * 0.6f + 0.3f, 10, z), 0.5f);
                h.BodyOf(plank).CanSleep = c % 2 == 0;
                var axis = i % 2 == 0 ? JointAxis.Between(-MathF.PI / 2f, MathF.PI / 2f) : new JointAxis();
                if (i == 0)
                    axis = axis.WithMotor(1f, 100f);
                if (i % 3 == 1)
                    axis = axis.WithSpring(2f);
                Join(new BodyJoint3D(last, plank, JointKind3D.Hinge) { Axis = axis }, new Vector3(i * 0.6f, 10, z));
                last = plank;
            }

            last = default;
            for (var i = 0; i < 10; i++)
            {
                var bead = Part(new Vector3(-i * 0.5f - 0.5f, 10, z), ball);
                Join(new BodyJoint3D(last, bead), new Vector3(-i * 0.5f, 10, z));
                last = bead;
            }

            // A few of every other kind: sprung sliders with motors, distance springs, cones and breakable welds.
            for (var i = 0; i < 3; i++)
            {
                var x = -10f - i * 2f;
                Join(new BodyJoint3D(default, Box(new Vector3(x, 3, z), 0.3f), JointKind3D.Slider) { Axis = JointAxis.Between(-1f, 1f).WithMotor(1f, 100f).WithSpring(2f) },
                    new Vector3(x, 3, z));
                Join(new BodyJoint3D(default, Box(new Vector3(x, 5, z), 0.3f), JointKind3D.Distance) { AnchorB = new Vector3(0, -1, 0), Axis = JointAxis.Between(0, 0).WithSpring(2f) },
                    new Vector3(x, 6, z));
                var arm = Box(new Vector3(x, 8, z), 0.3f);
                Join(new BodyJoint3D(default, arm, JointKind3D.Cone) { Swing = MathF.PI / 6f, Twist = MathF.PI / 9f }, new Vector3(x, 8.3f, z));
                Join(new BodyJoint3D(arm, Box(new Vector3(x + 1, 8, z), 0.3f), JointKind3D.Weld) { BreakForce = 1e6f, BreakTorque = 1e6f }, new Vector3(x + 1, 8, z));
            }

            // Joints by their axes (G9.10b): a sprung gimbal, a motorised drawer, a spinning free axis, a sprung slide and a
            // breakable lock.
            var swing = JointAxis.Between(-MathF.PI / 4f, MathF.PI / 4f).WithSpring(2f);
            JointAxes3D[] axes =
            [
                new() { TurnX = swing, TurnZ = swing },
                new() { X = JointAxis.Between(0f, 0.4f).WithMotor(0.5f, 100f) },
                new() { TurnY = new JointAxis().WithMotor(2f, 100f) },
                new() { Y = new JointAxis().WithSpring(2f, target: -0.2f) },
                new(),
            ];
            for (var i = 0; i < axes.Length; i++)
            {
                var x = 10f + i * 2f;
                h.World.Add(Join(new BodyJoint3D(default, Box(new Vector3(x, 6, z), 0.3f), JointKind3D.Axes) { BreakForce = 1e6f, BreakTorque = 1e6f }, new Vector3(x, 6.3f, z)), axes[i]);
            }
        }

        return joints;
    }
}

/// <summary>Allocation gates that set up large scenes run without other tests in parallel.</summary>
[CollectionDefinition(nameof(SerialAllocationGates), DisableParallelization = true)]
public sealed class SerialAllocationGates;
