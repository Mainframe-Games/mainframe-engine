using System.Numerics;

namespace MainframeEngine.Tests.Physics;

/// <summary>
/// Ragdoll3D drives and partial simulation (ADR 0311): a horizontal arm (shoulder, upper arm, forearm) whose simulating
/// parts are pulled towards the pose code or an animation last wrote to their nodes.
/// </summary>
public class RagdollDriveTests : IDisposable
{
    private readonly PhysicsHarness3D _h;
    private readonly Ragdoll3D _ragdoll;
    private readonly RigidBody3D _shoulder, _upper, _fore;

    public RagdollDriveTests()
        : this(jolt: false)
    {
    }

    protected RagdollDriveTests(bool jolt)
    {
        _h = new PhysicsHarness3D(jolt: jolt);
        _ragdoll = Arm(_h);
        _shoulder = _ragdoll.GetNode<RigidBody3D>("Shoulder");
        _upper = _ragdoll.GetNode<RigidBody3D>("Upper");
        _fore = _ragdoll.GetNode<RigidBody3D>("Fore");
        _h.Run(2);
    }

    public void Dispose() => _h.Dispose();

    /// <summary>An arm along +X at 2 m: Shoulder → Upper (cone-twist) → Fore (hinge about Z, the elbow at x = 0.6).</summary>
    internal static Ragdoll3D Arm(PhysicsHarness3D h)
    {
        var ragdoll = new Ragdoll3D { Name = "Ragdoll" };
        void Part(string name, Vector3 at, Vector3 size)
        {
            var part = new RigidBody3D { Name = name, Position = at };
            part.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = size } });
            ragdoll.AddChild(part);
        }

        void Join(Joint3D joint, Vector3 at, string a, string b)
        {
            joint.Position = at;
            joint.NodeA = "../" + a;
            joint.NodeB = "../" + b;
            ragdoll.AddChild(joint);
        }

        Part("Shoulder", new Vector3(0, 2, 0), new Vector3(0.2f));
        Part("Upper", new Vector3(0.35f, 2, 0), new Vector3(0.5f, 0.12f, 0.12f));
        Part("Fore", new Vector3(0.85f, 2, 0), new Vector3(0.5f, 0.1f, 0.1f));
        Join(new ConeTwistJoint3D { Name = "ShoulderJoint", SwingSpanDegrees = 80, TwistSpanDegrees = 30 }, new Vector3(0.1f, 2, 0), "Shoulder", "Upper");
        Join(new HingeJoint3D { Name = "Elbow" }, new Vector3(0.6f, 2, 0), "Upper", "Fore");
        return h.Add(ragdoll);
    }

    // The forearm's rotation relative to the upper arm, in degrees from the authored (straight) pose or `target`.
    private float ElbowError(Quaternion? target = null)
    {
        var relative = Quaternion.Conjugate(_upper.GlobalTransform.Basis.GetRotation()) * _fore.GlobalTransform.Basis.GetRotation();
        return float.RadiansToDegrees(PoseDrive.RotationError(Quaternion.Normalize(relative), target ?? Quaternion.Identity).Length());
    }

    [Fact]
    public void OneLimbSimulatesWhileTheRestFollowsItsNodes()
    {
        var (started, stopped) = (0, 0);
        _ragdoll.SimulationStarted += () => started++;
        _ragdoll.SimulationStopped += () => stopped++;
        _ragdoll.StartSimulation([_fore]);
        Assert.True(_ragdoll.Simulating);
        Assert.True(_ragdoll.IsPartSimulating(_fore));
        Assert.False(_ragdoll.IsPartSimulating(_upper));
        Assert.Throws<ArgumentException>(() => _ragdoll.StartSimulation([new RigidBody3D()]));

        // The kinematic upper arm keeps following its node (an animation moving it), the forearm hangs from the elbow.
        for (var i = 0; i < 60; i++)
        {
            _upper.Position += new Vector3(0, 0, 0.5f * PhysicsHarness3D.Step);
            _h.Run(1);
        }

        Assert.InRange(_shoulder.Position.Y, 1.999f, 2.001f);
        Assert.InRange(_upper.Position.Z, 0.49f, 0.51f);
        Assert.True(_fore.Position.Y < 1.85f, $"the forearm hangs: {_fore.Position}");
        Assert.True(ElbowError() > 45f, $"bent {ElbowError()}°");

        _ragdoll.StartSimulation([_fore]); // already simulating: nothing
        _ragdoll.StopSimulation([_fore]);
        Assert.False(_ragdoll.Simulating);
        Assert.Equal((1, 1), (started, stopped));
        _h.Run(1); // the physics pose replaces the last interpolated one
        var held = _fore.Position;
        _h.RunSeconds(0.5f);
        Assert.InRange(Vector3.Distance(_fore.Position, held), 0f, 0.001f); // held where it was
    }

    [Fact]
    public void FadingTheDriveBucklesTheElbowAndRaisingItRecovers()
    {
        _ragdoll.StartSimulation([_fore]);
        _ragdoll.DriveStrength = 1f;
        _h.RunSeconds(1f);
        Assert.InRange(ElbowError(), 0f, 3f);

        _ragdoll.DriveStrength = 0f; // hit: the limb goes limp
        _h.RunSeconds(0.7f);
        Assert.True(ElbowError() > 45f, $"buckled {ElbowError()}°");

        _ragdoll.DriveStrength = 1f; // and recovers
        _h.RunSeconds(1.5f);
        Assert.InRange(ElbowError(), 0f, 3f);
    }

    [Fact]
    public void WritesToASimulatingPartAreItsAnimatedPoseNotAMove()
    {
        _ragdoll.DriveStrength = 1f;
        _ragdoll.StartSimulation([_fore]);
        var raised = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 3);
        var start = _fore.Position;
        for (var i = 0; i < 90; i++)
        {
            // An animation track writing the rotation (and a position the joint would never allow) every frame.
            _fore.Position = new Vector3(5, 5, 5);
            _fore.Rotation = raised;
            _h.Run(1);
            Assert.True(Vector3.Distance(_fore.Position, start) < 0.5f, $"frame {i}: not teleported, at {_fore.Position}");
        }

        Assert.InRange(ElbowError(raised), 0f, 3f); // the drive followed the written rotation
        Assert.True(_fore.Position.Y > 2.1f, $"raised: {_fore.Position}");
    }

    [Fact]
    public void AHeldPartKeepsTheRagdollUpAndWithoutTheHoldItFalls()
    {
        _ragdoll.HoldPart = "Shoulder";
        _shoulder.Mass = 10f; // a torso: the hold's stiffness scales with the held body's mass and inertia
        _ragdoll.HoldStrength = 1f;
        _ragdoll.DriveStrength = 1f;
        _ragdoll.StartSimulation();
        _h.RunSeconds(2f);
        Assert.InRange(_shoulder.Position.Y, 1.97f, 2.03f);
        Assert.InRange(ElbowError(), 0f, 5f);
        Assert.True(_fore.Position.Y > 1.9f, $"the arm stays out: {_fore.Position}");

        _ragdoll.HoldStrength = 0f;
        _h.RunSeconds(1f);
        Assert.True(_shoulder.Position.Y < 0f, $"fell: {_shoulder.Position}");
    }

    [Fact]
    public void MovingTheRagdollStillTeleportsItsSimulatingParts()
    {
        _ragdoll.StartSimulation();
        foreach (var part in new[] { _shoulder, _upper, _fore })
            part.GravityScale = 0f;
        _h.Run(5);
        var before = _fore.GlobalTransform.Origin;
        _fore.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.3f); // kept as the animated pose this frame
        _ragdoll.Position += new Vector3(10, 0, 0);
        _h.Run(2);
        Assert.InRange(_fore.GlobalTransform.Origin.X - before.X, 9.99f, 10.01f);
        Assert.InRange(_shoulder.GlobalTransform.Origin.X, 9.99f, 10.01f);
    }
}

/// <summary>The ragdoll drive allocation gate (ADR 0311): driven, held, partly simulated and animated steps allocate nothing.</summary>
[Collection(nameof(SerialAllocationGates))]
public class RagdollDriveAllocationTests
{
    private readonly bool _jolt;

    public RagdollDriveAllocationTests()
        : this(jolt: false)
    {
    }

    protected RagdollDriveAllocationTests(bool jolt) => _jolt = jolt;

    [Fact]
    public void DrivenRagdollStepsDoNotAllocate()
    {
        using var h = new PhysicsHarness3D(jolt: _jolt);
        var ragdolls = new List<Ragdoll3D>();
        for (var i = 0; i < 4; i++)
        {
            var ragdoll = RagdollDriveTests.Arm(h);
            ragdoll.Position = new Vector3(i * 3, 0, 0);
            ragdoll.DriveStrength = 1f;
            ragdoll.HoldStrength = 1f;
            ragdolls.Add(ragdoll);
        }

        h.Run(2);
        ragdolls[0].StartSimulation();
        ragdolls[1].StartSimulation([ragdolls[1].GetNode<RigidBody3D>("Fore")]);
        ragdolls[2].StartSimulation();
        var forearms = ragdolls.Select(r => r.GetNode<RigidBody3D>("Fore")).ToArray();
        var angle = 0f;
        void Frame()
        {
            angle += 0.05f;
            foreach (var fore in forearms)
                fore.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.Sin(angle));
            h.Run(1);
        }

        for (var i = 0; i < 240; i++)
            Frame();
        Assert.Equal(0, AllocationGate.SmallestWindow(() =>
        {
            for (var i = 0; i < 240; i++)
                Frame();
        }));
    }
}
