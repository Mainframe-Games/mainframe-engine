using System.Numerics;
using System.Runtime.InteropServices;
using MainframeEngine.Ecs;

namespace MainframeEngine;

/// <summary>
/// The <see cref="BodyJoint3D"/>s of a world. Around a fixed step: <see cref="Join"/> makes those whose bodies are there and tells the simulation what the game
/// changed, <see cref="Measure"/> breaks those that took too much and writes the <see cref="JointState"/>s.
/// </summary>
internal sealed class EntityJoints3D(World world, PhysicsSpace3D space, EntityBodies3D bodies)
{
    private static readonly ProfilerMarker Marker = new("Entity joints", ProfilerCategory.Physics);

    private readonly JoltBackend3D _backend = space.Backend;
    private readonly Query _query = world.Query<BodyJoint3D, LocalTransform>();
    private readonly EntitySlots<Held> _slots = new();
    private readonly List<int> _apart = []; // for SetExcluded
    private Action<Held>? _release;

    /// <summary>A joint, and what the simulation was last told of it.</summary>
    internal sealed class Held
    {
        public Entity Entity;
        public BodyJoint3D Set;
        public JointAxes3D Axes;
        public nint Joint; // 0: it holds nothing now
        public int A, B; // the slots of its bodies, from 1; 0 is the world
        public Vector3 PlaceA, PlaceB; // its frames, in the bodies
        public Quaternion TurnA, TurnB;
        public float Length; // between the anchors when it was made
        public bool Placed;
        public bool Logged;
        public JointLoad3D Broke;
    }

    /// <summary>Joints of entities, and those of them that hold their bodies.</summary>
    public (int All, int Holding) Count
    {
        get
        {
            var holding = 0;
            foreach (var chunk in _query)
                foreach (ref readonly var joint in chunk.ReadColumn<BodyJoint3D>())
                    holding += _slots.Find(joint.Slot) is { Joint: not 0 } ? 1 : 0;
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
            var joints = chunk.ReadColumn<BodyJoint3D>();
            var axes = chunk.Has<JointAxes3D>() ? chunk.ReadColumn<JointAxes3D>() : default;
            for (var i = 0; i < joints.Length; i++)
            {
                if (!_slots.Meet(joints[i].Slot, entities[i]))
                    Add(entities[i], ref chunk.Column<BodyJoint3D>()[i]);
                var held = _slots[joints[i].Slot];
                Update(held, joints[i], axes.IsEmpty ? new JointAxes3D() : axes[i]);
                if (held.Joint == 0 && held.Set is { Enabled: true, Broken: false })
                    TryJoin(held);
            }
        }

        _slots.TakeBack(_release ??= Unjoin);
    }

    private void Add(Entity entity, ref BodyJoint3D joint)
    {
        joint.Slot = _slots.Give(entity, static () => new Held());
        var held = _slots[joint.Slot];
        (held.Entity, held.Set, held.Placed, held.Logged) = (entity, default, false, false);
    }

    private void Update(Held held, in BodyJoint3D joint, in JointAxes3D axes)
    {
        if (Same(held.Set, joint) && (joint.Kind != JointKind3D.Axes || Same(held.Axes, axes)))
            return;
        var before = held.Set;
        (held.Set, held.Axes) = (joint, axes);
        held.Logged = false;
        if (before.A != joint.A || before.B != joint.B || before.AnchorB != joint.AnchorB || (before.Broken && !joint.Broken))
        {
            Unjoin(held);
            held.Placed = false;
        }
        else if (before.Kind != joint.Kind || before.SliderTurns != joint.SliderTurns || before.BodiesCollide != joint.BodiesCollide || !joint.Enabled || joint.Broken)
        {
            Unjoin(held);
        }
        else if (held.Joint != 0)
        {
            var desc = new JoltJointDesc();
            joint.Describe(axes, held.Length, ref desc);
            JoltWorld.SetJoint(held.Joint, desc);
            Wake(held);
        }
    }

    private void TryJoin(Held held)
    {
        if (!TryFind(held.Set.A, out var a) || !TryFind(held.Set.B, out var b))
            return; // not there yet
        if (a == b)
        {
            if (a != 0)
                LogOnce(held, "both its bodies are the same");
            return;
        }

        if (!held.Placed)
            Place(held);
        if (!(a > 0 && bodies.IsSimulated(a - 1)) && !(b > 0 && bodies.IsSimulated(b - 1)))
            return; // nothing to move: when one becomes dynamic, it has another body
        try
        {
            held.Joint = Make(held, a, b);
        }
        catch (ArgumentException e)
        {
            LogOnce(held, e.Message);
            return;
        }

        (held.A, held.B) = (a, b);
        if (a > 0)
            bodies.JointsOf(a - 1).Add(held);
        if (b > 0)
            bodies.JointsOf(b - 1).Add(held);
        if (!held.Set.BodiesCollide)
            KeepApart(held);
        Wake(held);
    }

    private nint Make(Held held, int a, int b)
    {
        var desc = new JoltJointDesc
        {
            Body1 = a > 0 ? _backend.BodyOf(a - 1) : MfJolt.NoBody,
            Body2 = b > 0 ? _backend.BodyOf(b - 1) : MfJolt.NoBody,
            Frame1 = new JoltPlace(held.PlaceA, held.TurnA),
            Frame2 = new JoltPlace(held.PlaceB, held.TurnB),
        };
        held.Set.Describe(held.Axes, held.Length, ref desc);
        return _backend.AddJoint(desc);
    }

    /// <summary>The bodies are all <paramref name="by"/> further in the simulation (<see cref="PhysicsSpace3D.Origin"/>), and so is what holds them to the world.</summary>
    public void MoveAll(Vector3 by)
    {
        foreach (var chunk in _query)
        {
            foreach (ref readonly var joint in chunk.ReadColumn<BodyJoint3D>())
            {
                if (_slots.Find(joint.Slot) is not { Placed: true } held || (!held.Set.A.IsNull && !held.Set.B.IsNull))
                    continue;
                if (held.Set.A.IsNull)
                    held.PlaceA += by;
                if (held.Set.B.IsNull)
                    held.PlaceB += by;
                if (held.Joint == 0)
                    continue;
                _backend.RemoveJoint(held.Joint); // its frame in the world is fixed: another one takes over
                held.Joint = Make(held, held.A, held.B);
            }
        }
    }

    private bool TryFind(Entity entity, out int body)
    {
        body = 0;
        if (entity.IsNull)
            return true;
        if (!bodies.TryFind(entity, out var slot) || _backend.BodyOf(slot) == MfJolt.NoBody)
            return false;
        body = slot + 1;
        return true;
    }

    // Where the joint is in its bodies, from the components: a kinematic body may still be on its way there in the simulation.
    private void Place(Held held)
    {
        PlaceOf(held.Entity, out var place);
        place.Decompose(out var at, out var turn, out _);
        turn = Quaternion.Normalize(turn);
        var other = place.TransformPoint(held.Set.AnchorB);
        In(held.Set.A, at, out held.PlaceA, out held.TurnA);
        In(held.Set.B, other, out held.PlaceB, out held.TurnB);
        held.Length = Vector3.Distance(at, other);
        held.Placed = true;

        void In(Entity body, Vector3 point, out Vector3 local, out Quaternion localTurn)
        {
            var (origin, back) = (Vector3.Zero, Quaternion.Identity);
            if (!body.IsNull)
            {
                PlaceOf(body, out var its);
                its.Decompose(out origin, out var rotation, out _);
                back = Quaternion.Conjugate(Quaternion.Normalize(rotation));
            }

            local = Vector3.Transform(point - origin, back);
            localTurn = Quaternion.Normalize(back * turn);
        }

        void PlaceOf(Entity entity, out Transform3D its)
        {
            EntityPlace.TryNext(world, entity, out var global, out var cell, drawn: false);
            its = global.ToTransform3D();
            its.Origin += cell.RelativeTo(space.Origin);
        }
    }

    private void Wake(Held held)
    {
        if (held.A > 0 && bodies.IsSimulated(held.A - 1))
            _backend.Wake(held.A - 1);
        if (held.B > 0 && bodies.IsSimulated(held.B - 1))
            _backend.Wake(held.B - 1);
    }

    private void Unjoin(Held held)
    {
        if (held.Joint == 0)
            return;
        Wake(held);
        _backend.RemoveJoint(held.Joint);
        held.Joint = 0;
        if (held.A > 0)
            bodies.JointsOf(held.A - 1).Remove(held);
        if (held.B > 0)
            bodies.JointsOf(held.B - 1).Remove(held);
        KeepApart(held);
        held.A = held.B = 0;
    }

    /// <summary>The body in <paramref name="slot"/> is about to go: its joints go first, and wait for the next one of the entity.</summary>
    public void OnBodyRemoved(int slot)
    {
        var joints = bodies.JointsOf(slot);
        while (joints.Count > 0)
            Unjoin(joints[^1]);
    }

    // Which bodies each of the two passes through: all that a joint holds it to.
    private void KeepApart(Held held)
    {
        if (held.A == 0 || held.B == 0 || held.Set.BodiesCollide && held.Joint != 0)
            return; // nothing collides with the world
        Tell(held.A);
        Tell(held.B);

        void Tell(int body)
        {
            _apart.Clear();
            foreach (var joint in bodies.JointsOf(body - 1))
            {
                if (joint.A > 0 && joint.B > 0 && !joint.Set.BodiesCollide)
                    _apart.Add((joint.A == body ? joint.B : joint.A) - 1);
            }

            _backend.SetExcluded(body - 1, CollectionsMarshal.AsSpan(_apart));
        }
    }

    private static void LogOnce(Held held, string problem)
    {
        if (!held.Logged)
            Log.Error($"[Physics] The joint of {held.Entity} joins nothing: {problem}.");
        held.Logged = true;
    }

    private static bool Same<T>(in T a, in T b)
        where T : unmanaged =>
        MemoryMarshal.AsBytes(new ReadOnlySpan<T>(in a)).SequenceEqual(MemoryMarshal.AsBytes(new ReadOnlySpan<T>(in b)));

    // ------------------------------------------------------------------------------------------------------------
    // After the step
    // ------------------------------------------------------------------------------------------------------------

    /// <summary>What the joints took in the last step.</summary>
    /// <param name="substep">The length of the part of a step that loads are measured in.</param>
    public void Measure(float substep)
    {
        if (_slots.InUse == 0)
            return;
        using var scope = Marker.Auto();
        foreach (var chunk in _query)
        {
            var joints = chunk.ReadColumn<BodyJoint3D>();
            var states = chunk.Has<JointState>() ? chunk.ReadColumn<JointState>() : default;
            for (var i = 0; i < joints.Length; i++)
            {
                var held = _slots[joints[i].Slot];
                var breakable = held.Set.BreakForce > 0f || held.Set.BreakTorque > 0f;
                if (!breakable && states.IsEmpty)
                    continue;
                var load = default(JointLoad3D);
                if (held.Joint != 0)
                {
                    load = JoltWorld.ReadJoint(held.Joint);
                    load = new JointLoad3D(load.LinearImpulse / substep, load.AngularImpulse / substep);
                    if ((held.Set.BreakForce > 0f && load.LinearImpulse > held.Set.BreakForce) || (held.Set.BreakTorque > 0f && load.AngularImpulse > held.Set.BreakTorque))
                    {
                        chunk.Column<BodyJoint3D>()[i].Broken = held.Set.Broken = true;
                        held.Broke = load;
                        Unjoin(held);
                        space.CountBrokenJoint();
                        world.EventsOf<JointBroke>().Send(new JointBroke(held.Entity, load.LinearImpulse, load.AngularImpulse));
                    }
                }

                if (states.IsEmpty)
                    continue;
                var state = held.Set.Broken ? new JointState { Force = held.Broke.LinearImpulse, Torque = held.Broke.AngularImpulse }
                    : held.Joint != 0 ? StateOf(held, load) : default;
                if (!Same(state, states[i]))
                    chunk.Column<JointState>()[i] = state;
            }
        }
    }

    private JointState StateOf(Held held, in JointLoad3D load)
    {
        Frame(held.A, held.PlaceA, held.TurnA, out var a, out var turnA);
        Frame(held.B, held.PlaceB, held.TurnB, out var b, out var turnB);
        var state = new JointState { Holds = true, Force = load.LinearImpulse, Torque = load.AngularImpulse, Separation = Vector3.Distance(a, b) };
        switch (held.Set.Kind)
        {
            case JointKind3D.Hinge:
                state.Value = JointMath.AngleAbout(JointMath.Relative(turnA, turnB), Vector3.UnitZ);
                break;
            case JointKind3D.Slider:
                state.Value = Vector3.Dot(b - a, Vector3.Transform(Vector3.UnitX, turnA));
                break;
            case JointKind3D.Cone:
                state.Value = JointMath.Swing(JointMath.Relative(turnA, turnB));
                break;
            case JointKind3D.Distance:
                state.Value = state.Separation;
                break;
        }

        return state;

        void Frame(int body, Vector3 place, Quaternion turn, out Vector3 at, out Quaternion rotation)
        {
            (at, rotation) = (place, turn);
            if (body == 0)
                return;
            _backend.Read(body - 1, out var position, out var its, out _, out _);
            (at, rotation) = (position + Vector3.Transform(place, its), its * turn);
        }
    }

    /// <summary>Adds the joints to <paramref name="lines"/>: those that hold where their bodies are drawn, the others where they are themselves.</summary>
    public void DrawDebug(DebugLines lines)
    {
        foreach (var chunk in _query)
        {
            var joints = chunk.ReadColumn<BodyJoint3D>();
            var axes = chunk.Has<JointAxes3D>() ? chunk.ReadColumn<JointAxes3D>() : default;
            for (var i = 0; i < joints.Length; i++)
            {
                ref readonly var joint = ref joints[i];
                var its = axes.IsEmpty ? new JointAxes3D() : axes[i];
                if (_slots.Find(joint.Slot) is { Joint: not 0 } held)
                {
                    Drawn(held.Set.A, held.PlaceA, held.TurnA, out var a, out var turnA);
                    Drawn(held.Set.B, held.PlaceB, held.TurnB, out var b, out var turnB);
                    var frame = Transform3D.FromTrs(a, turnA, Vector3.One);
                    var turn = JointMath.Relative(turnA, turnB);
                    var stretched = JointShapes3D.IsStretched(joint, its, joint.LongestOf(held.Length), JointShapes3D.Offset(frame, b), turn);
                    JointShapes3D.Draw(lines, joint, its, frame, b, turn, stretched ? JointShapes3D.Stretched : JointShapes3D.Holding);
                }
                else if (EntityPlace.TryPlace(world, chunk.Entities[i], space.World3D.OriginCell, out var place))
                {
                    place.Decompose(out var at, out var turn, out _);
                    JointShapes3D.Draw(lines, joint, its, Transform3D.FromTrs(at, Quaternion.Normalize(turn), Vector3.One), place.TransformPoint(joint.AnchorB), Quaternion.Identity,
                        JointShapes3D.Inactive);
                }
            }
        }

        void Drawn(Entity body, Vector3 place, Quaternion turn, out Vector3 at, out Quaternion turned)
        {
            (at, turned) = (place, turn);
            if (body.IsNull || !EntityPlace.TryPlace(world, body, space.World3D.OriginCell, out var its))
                return;
            its.Decompose(out var position, out var rotation, out _);
            rotation = Quaternion.Normalize(rotation);
            (at, turned) = (position + Vector3.Transform(place, rotation), Quaternion.Normalize(rotation * turn));
        }
    }
}
