using System.Numerics;
using System.Runtime.InteropServices;
using Box2D.NET;
using MainframeEngine.Ecs;
using static Box2D.NET.B2Bodies;
using static Box2D.NET.B2Joints;
using static Box2D.NET.B2MathFunction;
using static Box2D.NET.B2RevoluteJoints;
using static Box2D.NET.B2Types;
using static Box2D.NET.B2Worlds;

namespace MainframeEngine;

/// <summary>The <see cref="BodyJoint2D"/>s of a world, as <see cref="EntityJoints3D"/> in 3D.</summary>
internal sealed class EntityJoints2D(World world, PhysicsSpace2D space, EntityBodies2D bodies)
{
    private static readonly ProfilerMarker Marker = new("Entity joints 2D", ProfilerCategory.Physics);

    private readonly Query _query = world.Query<BodyJoint2D, LocalTransform2D>();
    private readonly EntitySlots<Held> _slots = new();
    private readonly float _pixelsPerMeter = space.PixelsPerMeter;
    private readonly JointMaker2D _maker = new(space.PixelsPerMeter);
    private Action<Held>? _release;

    /// <summary>A joint, and what the simulation was last told of it.</summary>
    internal sealed class Held
    {
        public Entity Entity;
        public BodyJoint2D Set;
        public JointPull2D Pull;
        public B2JointId Joint;
        public bool Holds;
        public int A, B; // the slots of its bodies, from 1; 0 is the world
        public B2Transform FrameA, FrameB; // in the bodies (m)
        public float Length; // between the anchors when it was made (m)
        public bool Placed;
        public bool Logged;
        public float BrokeForce, BrokeTorque;
    }

    /// <summary>Joints of entities, and those of them that hold their bodies.</summary>
    public (int All, int Holding) Count
    {
        get
        {
            var holding = 0;
            foreach (var chunk in _query)
                foreach (ref readonly var joint in chunk.ReadColumn<BodyJoint2D>())
                    holding += _slots.Find(joint.Slot) is { Holds: true } ? 1 : 0;
            return (_slots.InUse, holding);
        }
    }

    /// <summary>Before the step, when the bodies are as the game has them.</summary>
    public void Join()
    {
        if (_slots.InUse == 0 && _query.IsEmpty)
            return;
        using var scope = Marker.Auto();
        _slots.Begin();
        foreach (var chunk in _query)
        {
            var entities = chunk.Entities;
            var joints = chunk.ReadColumn<BodyJoint2D>();
            var pulls = chunk.Has<JointPull2D>() ? chunk.ReadColumn<JointPull2D>() : default;
            for (var i = 0; i < joints.Length; i++)
            {
                if (!_slots.Meet(joints[i].Slot, entities[i]))
                    Add(entities[i], ref chunk.Column<BodyJoint2D>()[i]);
                var held = _slots[joints[i].Slot];
                Update(held, joints[i], pulls.IsEmpty ? JointPull2D.Without(joints[i].Kind) : pulls[i]);
                if (!held.Holds && held.Set is { Enabled: true, Broken: false })
                    TryJoin(held);
            }
        }

        _slots.TakeBack(_release ??= Unjoin);
    }

    private void Add(Entity entity, ref BodyJoint2D joint)
    {
        joint.Slot = _slots.Give(entity, static () => new Held());
        var held = _slots[joint.Slot];
        (held.Entity, held.Set, held.Placed, held.Logged) = (entity, default, false, false);
    }

    private void Update(Held held, in BodyJoint2D joint, in JointPull2D pull)
    {
        if (Same(held.Set, joint) && Same(held.Pull, pull))
            return;
        var before = held.Set;
        (held.Set, held.Pull) = (joint, pull);
        held.Logged = false;
        if (before.A != joint.A || before.B != joint.B || before.AnchorB != joint.AnchorB || before.Kind != joint.Kind || (before.Broken && !joint.Broken))
        {
            Unjoin(held);
            held.Placed = false;
        }
        else if (!joint.Enabled || joint.Broken)
        {
            Unjoin(held);
        }
        else if (held.Holds)
        {
            _maker.Set(held.Joint, joint, pull, held.FrameA, held.Length);
        }
    }

    private void TryJoin(Held held)
    {
        if (!TryFind(held.Set.A, out var a) || !TryFind(held.Set.B, out var b))
            return; // not there yet
        if (a == b)
        {
            if (a != 0 && !held.Logged)
                Log.Error($"[Physics2D] The joint of {held.Entity} joins nothing: both its bodies are the same.");
            held.Logged = true;
            return;
        }

        if (!held.Placed)
            Place(held);
        var def = b2DefaultJointDef();
        def.bodyIdA = a > 0 ? bodies.IdOf(a - 1) : space.WorldBody();
        def.bodyIdB = b > 0 ? bodies.IdOf(b - 1) : space.WorldBody();
        def.localFrameA = held.FrameA;
        def.localFrameB = held.FrameB;
        def.userData = B2UserData.Ref(held);
        held.Joint = _maker.Create(space.Box2D, def, held.Set, held.Pull, held.Length);
        (held.Holds, held.A, held.B) = (true, a, b);
        if (a > 0)
            bodies.JointsOf(a - 1).Add(held);
        if (b > 0)
            bodies.JointsOf(b - 1).Add(held);
    }

    private bool TryFind(Entity entity, out int body)
    {
        body = 0;
        if (entity.IsNull)
            return true;
        if (!bodies.TryFind(entity, out var slot))
            return false;
        body = slot + 1;
        return true;
    }

    // Where the joint is in its bodies, from the components: a kinematic body may still be on its way there in the simulation.
    private void Place(Held held)
    {
        var place = PlaceOf(held.Entity);
        var other = place * held.Set.AnchorB;
        var turn = place.Rotation + JointMaker2D.FrameAngle(held.Set.Kind);
        held.FrameA = In(held.Set.A, place.Origin);
        held.FrameB = In(held.Set.B, other);
        held.Length = Vector2.Distance(place.Origin, other) / _pixelsPerMeter;
        held.Placed = true;

        B2Transform In(Entity body, Vector2 point)
        {
            var its = body.IsNull ? Transform2D.Identity : PlaceOf(body);
            var at = new B2Transform(ToBox(its.Origin), b2MakeRot(its.Rotation));
            var (p, q) = (ToBox(point), b2MakeRot(turn));
            return new B2Transform(b2InvTransformPoint(in at, in p), b2InvMulRot(in at.q, in q));
        }
    }

    // Not the global transform, which an entity from this frame does not have yet.
    private Transform2D PlaceOf(Entity entity)
    {
        var place = Transform2D.Identity;
        while (world.TryGet<LocalTransform2D>(entity, out var local))
        {
            place = GlobalTransform2D.From(local).Value * place;
            if (!world.TryGet<Parent>(entity, out var parent))
                break;
            entity = parent.Value;
        }

        return place;
    }

    private B2Vec2 ToBox(Vector2 pixels) => PhysicsSpace2D.ToB2(pixels / _pixelsPerMeter);

    private void Unjoin(Held held)
    {
        if (!held.Holds)
            return;
        b2DestroyJoint(held.Joint, true);
        held.Holds = false;
        if (held.A > 0)
            bodies.JointsOf(held.A - 1).Remove(held);
        if (held.B > 0)
            bodies.JointsOf(held.B - 1).Remove(held);
        held.A = held.B = 0;
    }

    /// <summary>The body in <paramref name="slot"/> is about to go: its joints go first, and wait for the next one of the entity.</summary>
    public void OnBodyRemoved(int slot)
    {
        var joints = bodies.JointsOf(slot);
        while (joints.Count > 0)
            Unjoin(joints[^1]);
    }

    private static bool Same<T>(in T a, in T b)
        where T : unmanaged =>
        MemoryMarshal.AsBytes(new ReadOnlySpan<T>(in a)).SequenceEqual(MemoryMarshal.AsBytes(new ReadOnlySpan<T>(in b)));

    // ------------------------------------------------------------------------------------------------------------
    // After the step
    // ------------------------------------------------------------------------------------------------------------

    /// <summary>Breaks the joints that took too much in the last step, and says how the others are.</summary>
    public void Measure()
    {
        if (_slots.InUse == 0)
            return;
        using var scope = Marker.Auto();
        var events = b2World_GetJointEvents(space.Box2D);
        for (var i = 0; i < events.count; i++)
        {
            if (events.jointEvents[i].userData.oValue is not Held { Holds: true } held)
                continue; // of a node
            (held.BrokeForce, held.BrokeTorque) = LoadOf(held);
            Unjoin(held);
            held.Set.Broken = true;
            world.Get<BodyJoint2D>(held.Entity).Broken = true;
            space.CountBrokenJoint();
            world.EventsOf<JointBroke>().Send(new JointBroke(held.Entity, held.BrokeForce, held.BrokeTorque));
        }

        foreach (var chunk in _query)
        {
            if (!chunk.Has<JointState>())
                continue;
            var joints = chunk.ReadColumn<BodyJoint2D>();
            var states = chunk.ReadColumn<JointState>();
            for (var i = 0; i < joints.Length; i++)
            {
                var held = _slots[joints[i].Slot];
                var state = held.Set.Broken ? new JointState { Force = held.BrokeForce, Torque = held.BrokeTorque } : held.Holds ? StateOf(held) : default;
                if (!Same(state, states[i]))
                    chunk.Column<JointState>()[i] = state;
            }
        }
    }

    private (float Force, float Torque) LoadOf(Held held) => (PhysicsSpace2D.ToNumerics(b2Joint_GetConstraintForce(held.Joint)).Length() * _pixelsPerMeter,
        MathF.Abs(b2Joint_GetConstraintTorque(held.Joint)) * _pixelsPerMeter * _pixelsPerMeter);

    private JointState StateOf(Held held)
    {
        var (force, torque) = LoadOf(held);
        var state = new JointState { Holds = true, Force = force, Torque = torque, Separation = b2Joint_GetLinearSeparation(held.Joint) * _pixelsPerMeter };
        Frames(held, out var frame, out var b, out _);
        state.Value = held.Set.Kind switch
        {
            JointKind2D.Pin => b2RevoluteJoint_GetAngle(held.Joint),
            JointKind2D.Spring => Vector2.Distance(frame.Origin, b),
            JointKind2D.Slider or JointKind2D.Groove or JointKind2D.Wheel => Vector2.Dot(b - frame.Origin, frame.X),
            _ => 0f,
        };
        return state;
    }

    // Its frame on the first body and its anchor on the second, in pixels, and how far that is turned against the first.
    private void Frames(Held held, out Transform2D frame, out Vector2 anchorB, out float angle)
    {
        var a = b2Body_GetTransform(b2Joint_GetBodyA(held.Joint));
        var b = b2Body_GetTransform(b2Joint_GetBodyB(held.Joint));
        anchorB = PhysicsSpace2D.ToNumerics(b2TransformPoint(in b, in held.FrameB.p)) * _pixelsPerMeter;
        var turn = b2MulRot(in a.q, in held.FrameA.q);
        angle = b2RelativeAngle(turn, b2MulRot(in b.q, in held.FrameB.q));
        frame = Transform2D.FromTrs(PhysicsSpace2D.ToNumerics(b2TransformPoint(in a, in held.FrameA.p)) * _pixelsPerMeter, b2Rot_GetAngle(turn), Vector2.One);
    }

    /// <summary>Adds the joints to <paramref name="lines"/>: those that hold where their bodies are, the others where they are themselves.</summary>
    public void DrawDebug(DebugLines lines)
    {
        foreach (var chunk in _query)
        {
            var joints = chunk.ReadColumn<BodyJoint2D>();
            var pulls = chunk.Has<JointPull2D>() ? chunk.ReadColumn<JointPull2D>() : default;
            for (var i = 0; i < joints.Length; i++)
            {
                ref readonly var joint = ref joints[i];
                var pull = pulls.IsEmpty ? JointPull2D.Without(joint.Kind) : pulls[i];
                if (_slots.Find(joint.Slot) is { Holds: true } held)
                {
                    Frames(held, out var frame, out var b, out var angle);
                    var longest = joint.Axis.Upper > 0f ? joint.Axis.Upper : held.Length * _pixelsPerMeter;
                    var stretched = JointShapes2D.IsStretched(joint, pull, longest, frame, b);
                    JointShapes2D.Draw(lines, joint, pull, frame, b, angle, stretched ? JointShapes3D.Stretched : JointShapes3D.Holding);
                }
                else
                {
                    var place = PlaceOf(chunk.Entities[i]);
                    var frame = Transform2D.FromTrs(place.Origin, place.Rotation + JointMaker2D.FrameAngle(joint.Kind), Vector2.One);
                    JointShapes2D.Draw(lines, joint, pull, frame, place * joint.AnchorB, 0f, JointShapes3D.Inactive);
                }
            }
        }
    }
}
