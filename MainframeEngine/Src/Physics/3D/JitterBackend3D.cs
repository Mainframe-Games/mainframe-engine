using System.Numerics;
using Jitter2;
using Jitter2.Collision;
using Jitter2.Collision.Shapes;
using Jitter2.DataStructures;
using Jitter2.Dynamics;
using Jitter2.LinearMath;

namespace MainframeEngine;

/// <summary>
/// <see cref="PhysicsBackend3D"/> on Jitter2: one Jitter2 <c>World</c>. A body's record is its <c>Tag</c>, and the record
/// holds the body and its shapes. Joints still reach the <see cref="World"/> themselves (<c>PhysicsSpace3D.Joints.cs</c>).
/// </summary>
internal sealed class JitterBackend3D : PhysicsBackend3D
{
    private readonly World _world;
    private readonly bool _multiThreaded;
    private readonly Dictionary<RigidBodyShape, CollisionShape3D> _shapeOwners = [];
    private readonly List<RigidBodyShape> _shapeScratch = [];
    private readonly List<IDynamicTreeProxy> _proxies = [];
    private readonly Dictionary<BodyRecord3D, JBoundingBox> _areaBounds = [];
    private readonly QueryFilters _filters = new();
    private long _scan;

    public JitterBackend3D(PhysicsSettings3D settings)
    {
        _multiThreaded = settings.MultiThreaded;
        _world = new World
        {
            Gravity = settings.Gravity.ToJ(),
            SubstepCount = settings.SubstepCount,
            SolverIterations = (settings.SolverIterations, settings.RelaxationIterations),
            AllowDeactivation = settings.AllowDeactivation,
            BroadPhaseFilter = new LayerFilter(),
            SolveMode = settings.Deterministic ? SolveMode.Deterministic : SolveMode.Regular,
        };
        _world.NarrowPhaseFilter = new SphereContactFilter(_world, _world.NarrowPhaseFilter);
    }

    /// <summary>The Jitter2 world, for the joints' constraints.</summary>
    public World World => _world;

    public override Vector3 Gravity
    {
        get => _world.Gravity.ToNumerics();
        set => _world.Gravity = value.ToJ();
    }

    public override int ActiveBodyCount => _world.RigidBodies.ActiveCount;

    // ------------------------------------------------------------------------------------------------------------
    // Bodies
    // ------------------------------------------------------------------------------------------------------------

    public override void CreateBody(BodyRecord3D record, Vector3 position, Quaternion rotation)
    {
        var body = _world.CreateRigidBody();
        body.Tag = record;
        body.Position = position.ToJ();
        body.Orientation = rotation.ToJ();
        record.JitterBody = body;
        SetKind(record);
    }

    public override void Remove(BodyRecord3D record)
    {
        if (record.JitterBody is { } body)
        {
            foreach (var shape in record.JitterShapes)
                _shapeOwners.Remove(shape);
            WakeTouching(body);
            _world.Remove(body);
            record.JitterBody = null;
        }

        record.JitterShapes.Clear();
        _areaBounds.Remove(record);
    }

    public override void SetKind(BodyRecord3D record) => record.JitterBody!.MotionType = record.Kind switch
    {
        PhysicsBodyKind.Static => MotionType.Static,
        PhysicsBodyKind.Dynamic => MotionType.Dynamic,
        _ => MotionType.Kinematic,
    };

    public override void SetProperties(BodyRecord3D record, float delta)
    {
        var body = record.JitterBody!;
        if (record.Node is RigidBody3D rigid && record.Kind == PhysicsBodyKind.Dynamic)
        {
            body.AffectedByGravity = rigid.GravityScale == 1f;
            body.Damping = (StepDamping(rigid.LinearDamp, delta), StepDamping(rigid.AngularDamp, delta));
            body.EnableCcd = rigid.Ccd;
            body.DeactivationTime = rigid.CanSleep ? TimeSpan.FromSeconds(1) : TimeSpan.FromSeconds(1e7);
            body.AllowedMotion = (MotionAxes)((int)MotionAxes.All & ~(int)rigid.AxisLocks);
        }
        else
        {
            body.AffectedByGravity = false;
            body.AllowedMotion = MotionAxes.All; // locks are a dynamic-body feature; kinematic moves must reach their target
        }
    }

    public override void OnContactMonitorChanged(BodyRecord3D record, float delta)
    {
    }

    // Godot-style per-second damping → Jitter2's per-step velocity multiplier (1 − d).
    private static float StepDamping(float perSecond, float delta) => Math.Clamp(1f - MathF.Exp(-perSecond * delta), 0f, 1f);

    public override void SetMaterial(BodyRecord3D record, float friction, float restitution)
    {
        var body = record.JitterBody!;
        body.Friction = friction;
        body.Restitution = restitution;
    }

    public override void OnFilterChanged(BodyRecord3D record)
    {
        // Jitter2 keeps resting contacts until they break: drop them so the new filter applies now.
        var body = record.JitterBody!;
        WakeTouching(body);
        body.ClearContactCache();
        if (record.Kind != PhysicsBodyKind.Static)
            body.SetActivationState(true);
    }

    public override void OnExclusionsChanged(BodyRecord3D record, bool grew)
    {
        // Resting contacts survive filter changes: drop them so the pair separates now (as layer changes do).
        if (grew)
            record.JitterBody!.ClearContactCache();
    }

    private static void WakeTouching(RigidBody body)
    {
        foreach (var arbiter in body.Contacts)
        {
            var other = ReferenceEquals(arbiter.Body1, body) ? arbiter.Body2 : arbiter.Body1;
            if (other.MotionType != MotionType.Static)
                other.SetActivationState(true);
        }
    }

    public override void GetPose(BodyRecord3D record, out Vector3 position, out Quaternion rotation)
    {
        var body = record.JitterBody!;
        position = body.Position.ToNumerics();
        rotation = body.Orientation.ToNumerics();
    }

    public override void SetPose(BodyRecord3D record, Vector3 position, Quaternion rotation)
    {
        var body = record.JitterBody!;
        body.Position = position.ToJ();
        body.Orientation = rotation.ToJ();
    }

    public override Vector3 GetLinearVelocity(BodyRecord3D record) => record.JitterBody!.Velocity.ToNumerics();

    public override Vector3 GetAngularVelocity(BodyRecord3D record) => record.JitterBody!.AngularVelocity.ToNumerics();

    public override void SetLinearVelocity(BodyRecord3D record, Vector3 velocity) => record.JitterBody!.Velocity = velocity.ToJ();

    public override void SetAngularVelocity(BodyRecord3D record, Vector3 velocity) => record.JitterBody!.AngularVelocity = velocity.ToJ();

    public override void SetVelocity(BodyRecord3D record, Vector3 linear, Vector3 angular)
    {
        var body = record.JitterBody!;
        body.Velocity = linear.ToJ();
        body.AngularVelocity = angular.ToJ();
    }

    public override bool IsAwake(BodyRecord3D record) => record.JitterBody!.IsActive;

    public override void Wake(BodyRecord3D record) => record.JitterBody!.SetActivationState(true);

    public override void AddForce(BodyRecord3D record, Vector3 force, Vector3? position)
    {
        if (position is { } at)
            record.JitterBody!.AddForce(force.ToJ(), at.ToJ());
        else
            record.JitterBody!.AddForce(force.ToJ());
    }

    public override void AddImpulse(BodyRecord3D record, Vector3 impulse, Vector3? position)
    {
        if (position is { } at)
            record.JitterBody!.ApplyImpulse(impulse.ToJ(), at.ToJ());
        else
            record.JitterBody!.ApplyImpulse(impulse.ToJ());
    }

    public override void AddTorque(BodyRecord3D record, Vector3 torque)
    {
        var body = record.JitterBody!;
        body.Torque += torque.ToJ();
        body.SetActivationState(true);
    }

    public override void AddScaledGravity(List<BodyRecord3D> records)
    {
        var gravity = Gravity;
        foreach (var record in records)
        {
            if (record.JitterBody is { IsActive: true } body && record.Node is RigidBody3D rigid)
                body.AddForce((gravity * (rigid.GravityScale * body.Mass)).ToJ(), wakeup: false);
        }
    }

    // ------------------------------------------------------------------------------------------------------------
    // Shapes
    // ------------------------------------------------------------------------------------------------------------

    public override void ClearShapes(BodyRecord3D record)
    {
        if (record.JitterBody is { } body && record.JitterShapes.Count > 0)
        {
            foreach (var shape in record.JitterShapes)
                _shapeOwners.Remove(shape);
            body.ClearShapes(MassInertiaUpdateMode.Preserve);
        }

        record.JitterShapes.Clear();
    }

    public override int AddShape(BodyRecord3D record, CollisionShape3D owner, Shape3D shape, in Basis linear, Vector3 translation)
    {
        _shapeScratch.Clear();
        shape.CreateShapes(_shapeScratch, linear, translation); // throws before anything was added to the body
        foreach (var created in _shapeScratch)
        {
            record.JitterShapes.Add(created);
            if (record.JitterBody is not { } body)
                continue;
            _shapeOwners[created] = owner;
            body.AddShape(created, MassInertiaUpdateMode.Preserve);
        }

        var count = _shapeScratch.Count;
        _shapeScratch.Clear();
        return count;
    }

    public override void OnShapesAdded(BodyRecord3D record)
    {
    }

    public override void SetMass(BodyRecord3D record, float mass) => record.JitterBody!.SetMassInertia(mass);

    public override void SetUnitInertia(BodyRecord3D record, float mass) => record.JitterBody!.SetMassInertia(JSymmetricMatrix.Identity, mass);

    // ------------------------------------------------------------------------------------------------------------
    // Stepping
    // ------------------------------------------------------------------------------------------------------------

    public override void Step(float delta)
    {
        if (_multiThreaded)
            JitterPoolWarmUp.Once(); // the pool's locks block for the first time now, not in a later slow frame
        _world.Step(delta, _multiThreaded);
    }

    public override void CollectTouching(BodyRecord3D record, List<BodyRecord3D> results)
    {
        var body = record.JitterBody!;
        foreach (var arbiter in body.Contacts)
        {
            var other = ReferenceEquals(arbiter.Body1, body) ? arbiter.Body2 : arbiter.Body1;
            if (other.Tag is not BodyRecord3D otherRecord || otherRecord.Removed)
                continue;
            ref var data = ref arbiter.Handle.Data;
            if ((data.UsageMask & ContactData.MaskContactAll) != 0) // 0: all contact points broken this step
                results.Add(otherRecord);
        }
    }

    // Bounds first: every monitoring area tests the others' (areas have no Jitter2 body, so no broadphase entry).
    public override void BeginAreaScan(List<BodyRecord3D> areas)
    {
        _areaBounds.Clear();
        foreach (var area in areas)
        {
            var position = area.CurrentPosition.ToJ();
            var rotation = area.CurrentRotation.ToJ();
            var bounds = JBoundingBox.SmallBox;
            for (var i = 0; i < area.JitterShapes.Count; i++)
            {
                area.JitterShapes[i].CalculateBoundingBox(rotation, position, out var shapeBox);
                bounds = i == 0 ? shapeBox : JBoundingBox.CreateMerged(bounds, shapeBox);
            }

            _areaBounds[area] = bounds;
        }
    }

    public override void CollectBodiesInArea(BodyRecord3D area, List<BodyRecord3D> results)
    {
        var position = area.CurrentPosition.ToJ();
        var rotation = area.CurrentRotation.ToJ();
        var scan = ++_scan;
        _proxies.Clear();
        var sink = new ProxySink(_proxies);
        _world.DynamicTree.Query(ref sink, _areaBounds[area]);
        foreach (var proxy in _proxies)
        {
            if (proxy is not RigidBodyShape { RigidBody: { } otherBody } otherShape ||
                otherBody.Tag is not BodyRecord3D other || other.Removed || other.ScanStamp == scan || (area.Mask & other.Layer) == 0)
                continue;
            foreach (var areaShape in area.JitterShapes)
            {
                if (NarrowPhase.Overlap(areaShape, otherShape, rotation, otherBody.Orientation, position, otherBody.Position))
                {
                    other.ScanStamp = scan;
                    results.Add(other);
                    break;
                }
            }
        }

        _proxies.Clear();
    }

    public override bool AreasOverlap(BodyRecord3D area, BodyRecord3D other)
    {
        if (Disjoint(_areaBounds[area], _areaBounds[other]))
            return false;
        var rotationA = area.CurrentRotation.ToJ();
        var rotationB = other.CurrentRotation.ToJ();
        var positionA = area.CurrentPosition.ToJ();
        var positionB = other.CurrentPosition.ToJ();
        foreach (var shapeA in area.JitterShapes)
            foreach (var shapeB in other.JitterShapes)
                if (NarrowPhase.Overlap(shapeA, shapeB, rotationA, rotationB, positionA, positionB))
                    return true;
        return false;
    }

    private static bool Disjoint(in JBoundingBox a, in JBoundingBox b) =>
        a.Max.X < b.Min.X || b.Max.X < a.Min.X || a.Max.Y < b.Min.Y || b.Max.Y < a.Min.Y || a.Max.Z < b.Min.Z || b.Max.Z < a.Min.Z;

    // ------------------------------------------------------------------------------------------------------------
    // Queries
    // ------------------------------------------------------------------------------------------------------------

    private CollisionShape3D? FindShapeOwner(IDynamicTreeProxy proxy) =>
        proxy is RigidBodyShape shape && _shapeOwners.TryGetValue(shape, out var owner) ? owner : null;

    public override bool RayCast(Vector3 from, Vector3 direction, out RayHit3D hit, uint mask, BodyRecord3D? exclude, bool hitFromInside)
    {
        hit = default;
        _filters.Begin(mask, exclude?.JitterBody);
        try
        {
            if (!_world.DynamicTree.RayCast(from.ToJ(), direction.ToJ(), 1f, _filters.RayPre, hitFromInside ? null : _filters.RayPostOutside,
                    out var proxy, out var normal, out var lambda) ||
                proxy is not RigidBodyShape { RigidBody.Tag: BodyRecord3D record })
                return false;
            hit = new RayHit3D(record.Node, FindShapeOwner(proxy), from + direction * lambda, normal.ToNumerics(), lambda);
            return true;
        }
        finally
        {
            _filters.End();
        }
    }

    public override bool ShapeCast(Shape3D shape, Vector3 position, Quaternion rotation, Vector3 motion, out ShapeCastHit3D hit, uint mask,
        BodyRecord3D? exclude)
    {
        hit = default;
        var query = shape.GetQueryShape();
        _filters.Begin(mask, exclude?.JitterBody);
        try
        {
            if (!_world.DynamicTree.SweepCast(query, rotation.ToJ(), position.ToJ(), motion.ToJ(), 1f, _filters.SweepPre, null,
                    out var proxy, out _, out var pointB, out var normal, out var lambda) ||
                proxy is not RigidBodyShape { RigidBody.Tag: BodyRecord3D record })
                return false;
            var surface = normal.ToNumerics() == Vector3.Zero ? Vector3.Zero : Vector3.Normalize(-normal.ToNumerics());
            hit = new ShapeCastHit3D(record.Node, FindShapeOwner(proxy), pointB.ToNumerics(), surface, lambda);
            return true;
        }
        finally
        {
            _filters.End();
        }
    }

    public override int IntersectShape(Shape3D shape, Vector3 position, Quaternion rotation, List<CollisionObject3D> results, uint mask,
        BodyRecord3D? exclude)
    {
        var query = shape.GetQueryShape();
        var positionJ = position.ToJ();
        var rotationJ = rotation.ToJ();
        query.CalculateBoundingBox(rotationJ, positionJ, out var box);
        return Collect(box, results, mask, exclude, (query, positionJ, rotationJ),
            static (state, other, otherBody) => NarrowPhase.Overlap(state.query, other, state.rotationJ, otherBody.Orientation, state.positionJ, otherBody.Position));
    }

    public override int IntersectPoint(Vector3 point, List<CollisionObject3D> results, uint mask, BodyRecord3D? exclude)
    {
        var p = point.ToJ();
        var box = new JBoundingBox(p - new JVector(1e-4f), p + new JVector(1e-4f));
        return Collect(box, results, mask, exclude, p,
            static (state, other, otherBody) =>
                NarrowPhase.PointTest(other, JMatrix.CreateFromQuaternion(otherBody.Orientation), otherBody.Position, state));
    }

    private int Collect<TState>(in JBoundingBox box, List<CollisionObject3D> results, uint mask, BodyRecord3D? exclude, TState state,
        Func<TState, RigidBodyShape, RigidBody, bool> test)
    {
        _proxies.Clear();
        var sink = new ProxySink(_proxies);
        _world.DynamicTree.Query(ref sink, box);
        var excluded = exclude?.JitterBody;
        var added = 0;
        try
        {
            foreach (var proxy in _proxies)
            {
                if (proxy is not RigidBodyShape { RigidBody: { } body } shape || ReferenceEquals(body, excluded) ||
                    body.Tag is not BodyRecord3D { Removed: false } record || (record.Layer & mask) == 0 || results.Contains(record.Node))
                    continue;
                if (!test(state, shape, body))
                    continue;
                results.Add(record.Node);
                added++;
            }
        }
        finally
        {
            _proxies.Clear();
        }

        return added;
    }

    // ------------------------------------------------------------------------------------------------------------
    // Character queries
    // ------------------------------------------------------------------------------------------------------------

    // Jitter2's sweep reports contacts within a few millimetres as "already touching" (fraction 0, no normal); the normal
    // then comes from a distance (or penetration) query against the hit shape.
    public override bool CastBody(BodyRecord3D record, Vector3 position, Quaternion rotation, Vector3 motion, out BodyCastHit3D hit)
    {
        hit = default;
        if (record.JitterBody is not { } self)
            return false;
        using var mute = new JitterLogMute();
        _filters.Begin(record.Mask, self);
        var best = float.MaxValue;
        var positionJ = position.ToJ();
        var rotationJ = rotation.ToJ();
        var motionJ = motion.ToJ();
        try
        {
            foreach (var shape in record.JitterShapes)
            {
                if (!_world.DynamicTree.SweepCast(shape, rotationJ, positionJ, motionJ, 1f, _filters.SweepPre, null,
                        out var proxy, out _, out var pointB, out var normal, out var lambda) || lambda >= best)
                    continue;
                if (proxy is not RigidBodyShape { RigidBody: { Tag: BodyRecord3D other } otherBody } otherShape)
                    continue;
                best = lambda;
                hit.Fraction = lambda;
                hit.Point = pointB.ToNumerics();
                hit.Collider = other.Node;
                // Jitter2's sweep normal points from the swept shape towards the hit one; surfaces face the other way.
                var surface = -normal.ToNumerics();
                if (surface.LengthSquared() < 1e-12f &&
                    !ContactNormal(shape, otherShape, otherBody, rotationJ, positionJ, out surface, out hit.Point))
                    surface = Vector3.Zero;
                hit.Normal = surface == Vector3.Zero ? Vector3.Zero : Vector3.Normalize(surface);
            }
        }
        finally
        {
            _filters.End();
        }

        return best <= 1f;
    }

    /// <summary>The surface normal of <paramref name="other"/> facing <paramref name="shape"/> when they touch or overlap.</summary>
    private static bool ContactNormal(RigidBodyShape shape, RigidBodyShape other, RigidBody otherBody, in JQuaternion rotation,
        in JVector position, out Vector3 normal, out Vector3 point)
    {
        if (NarrowPhase.Distance(shape, other, rotation, otherBody.Orientation, position, otherBody.Position,
                out _, out var pointB, out var n, out _) ||
            NarrowPhase.MprEpa(shape, other, rotation, otherBody.Orientation, position, otherBody.Position,
                out _, out pointB, out n, out _))
        {
            normal = -n.ToNumerics(); // both report the direction from the shape towards the other one
            point = pointB.ToNumerics();
            return normal.LengthSquared() > 1e-12f;
        }

        normal = default;
        point = default;
        return false;
    }

    public override int RecoverBody(BodyRecord3D record, ref Vector3 position, Quaternion rotation, float margin, Span<CharacterContact3D> contacts,
        out bool pushed)
    {
        pushed = false;
        if (record.JitterBody is not { } self || record.JitterShapes.Count == 0)
            return 0;
        using var mute = new JitterLogMute();
        var rotationJ = rotation.ToJ();
        var box = JBoundingBox.SmallBox;
        for (var i = 0; i < record.JitterShapes.Count; i++)
        {
            record.JitterShapes[i].CalculateBoundingBox(rotationJ, position.ToJ(), out var shapeBox);
            box = i == 0 ? shapeBox : JBoundingBox.CreateMerged(box, shapeBox);
        }

        box.Min -= new JVector(margin * 2);
        box.Max += new JVector(margin * 2);
        _proxies.Clear();
        var sink = new ProxySink(_proxies);
        _world.DynamicTree.Query(ref sink, box);
        var found = 0;
        foreach (var proxy in _proxies)
        {
            if (proxy is not RigidBodyShape { RigidBody: { } otherBody } otherShape || ReferenceEquals(otherBody, self) ||
                otherBody.Tag is not BodyRecord3D other || other.Removed || (record.Mask & other.Layer) == 0)
                continue;
            foreach (var shape in record.JitterShapes)
            {
                // Both queries report the normal from the body towards the other shape: back out along its negative.
                JVector normal, pointB;
                float push;
                // EPA first (ADR 0128): one signed distance for touching, separated and overlapping shapes, accurate to
                // well under a millimetre on large shapes where GJK and MPR answer near contact are off by millimetres.
                if (NarrowPhase.Collision(shape, otherShape, rotationJ, otherBody.Orientation, position.ToJ(), otherBody.Position,
                        out _, out pointB, out normal, out var epaDepth))
                {
                    if (epaDepth <= -margin * 2)
                        continue;
                    push = MathF.Max(0f, epaDepth + margin);
                }
                else if (NarrowPhase.Distance(shape, otherShape, rotationJ, otherBody.Orientation, position.ToJ(), otherBody.Position,
                        out _, out pointB, out normal, out var distance))
                {
                    // Within two margins counts as touching (a resting or slope-walking body hovers at about one
                    // margin); only closer than one margin is pushed back out.
                    if (distance >= margin * 2)
                        continue;
                    push = MathF.Max(0f, margin - distance);
                }
                else if (NarrowPhase.MprEpa(shape, otherShape, rotationJ, otherBody.Orientation, position.ToJ(), otherBody.Position,
                             out _, out pointB, out normal, out var penetration) && penetration >= 0)
                {
                    push = penetration + margin;
                }
                else
                {
                    continue;
                }

                var direction = -normal.ToNumerics();
                if (direction.LengthSquared() < 1e-12f)
                    continue;
                direction = Vector3.Normalize(direction);
                position += direction * push;
                pushed |= push > 0;
                if (found < contacts.Length)
                    contacts[found++] = new CharacterContact3D { Normal = direction, Point = pointB.ToNumerics(), Collider = other.Node };
            }
        }

        _proxies.Clear();
        return found;
    }

    // ADR 0128: Jitter2's sweep reports hits up to a few millimetres early on large shapes, which left bodies resting above
    // the band recovery treats as touching. EPA gives the exact signed distance along its normal.
    public override bool SettleBody(BodyRecord3D record, ref Vector3 position, Quaternion rotation, float margin, BodyRecord3D other, float maxGap)
    {
        if (other.JitterBody is not { } otherBody)
            return false;
        using var mute = new JitterLogMute();
        var rotationJ = rotation.ToJ();
        var best = float.MaxValue;
        var bestNormal = JVector.Zero;
        foreach (var shape in record.JitterShapes)
            foreach (var otherShape in other.JitterShapes)
                if (NarrowPhase.Collision(shape, otherShape, rotationJ, otherBody.Orientation, position.ToJ(), otherBody.Position,
                        out _, out _, out var normal, out var depth) && -depth < best)
                {
                    best = -depth; // separation
                    bestNormal = normal;
                }

        if (best <= margin || best > margin + maxGap)
            return false;
        var direction = bestNormal.ToNumerics();
        if (direction.LengthSquared() < 1e-12f)
            return false;
        position += Vector3.Normalize(direction) * (best - margin); // the normal points from the body towards the other shape
        return true;
    }

    public override void Dispose()
    {
        _shapeOwners.Clear();
        _areaBounds.Clear();
        _world.Dispose();
    }

    // ------------------------------------------------------------------------------------------------------------
    // Filters
    // ------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Collision layers on Jitter2's broad phase (Godot OR semantics). Runs on worker threads: it only reads record
    /// fields, which change on the main thread between steps.
    /// </summary>
    private sealed class LayerFilter : IBroadPhaseFilter
    {
        public bool Filter(IDynamicTreeProxy proxyA, IDynamicTreeProxy proxyB)
        {
            if (proxyA is not RigidBodyShape { RigidBody.Tag: BodyRecord3D a } || proxyB is not RigidBodyShape { RigidBody.Tag: BodyRecord3D b })
                return true;
            if ((a.Layer & b.Mask) == 0 && (b.Layer & a.Mask) == 0)
                return false;
            if (a.Group != 0 && a.Group == b.Group)
                return false;
            if (a.Excluded is { } excluded)
                foreach (var other in excluded)
                    if (ReferenceEquals(other, b))
                        return false;
            return true;
        }
    }

    /// <summary>Cached query filter delegates over mutable state (no per-query allocation).</summary>
    private sealed class QueryFilters
    {
        private uint _mask;
        private RigidBody? _exclude;

        public QueryFilters()
        {
            RayPre = Accept;
            SweepPre = Accept;
            RayPostOutside = static result => result.Normal != JVector.Zero;
        }

        public DynamicTree.RayCastFilterPre RayPre { get; }

        /// <summary>Rejects shapes that contain the ray's origin (Jitter2 reports them with a zero normal).</summary>
        public DynamicTree.RayCastFilterPost RayPostOutside { get; }
        public DynamicTree.SweepCastFilterPre SweepPre { get; }

        public void Begin(uint mask, RigidBody? exclude)
        {
            _mask = mask;
            _exclude = exclude;
        }

        public void End() => _exclude = null;

        public bool Accept(IDynamicTreeProxy proxy) =>
            proxy is RigidBodyShape { RigidBody: { } body } && !ReferenceEquals(body, _exclude) &&
            body.Tag is BodyRecord3D { Removed: false } record && (record.Layer & _mask) != 0;
    }

    /// <summary>Collects tree query results into a reused list.</summary>
    private readonly struct ProxySink(List<IDynamicTreeProxy> list) : ISink<IDynamicTreeProxy>
    {
        public void Add(in IDynamicTreeProxy item) => list.Add(item);
    }
}

/// <summary>
/// Detaches Jitter2's log listener for the scope of a character query (cast, recovery, settle). Jitter2 formats a warning
/// string for every EPA that does not converge (<c>string.Format</c>, only while a listener is set); character queries
/// expect that on dense terrain (ADR 0128: the next query takes over), so warning about it would allocate on the main
/// thread every few seconds of walking and break the 0 B frame. Queries run on the main thread outside the world step.
/// </summary>
internal readonly ref struct JitterLogMute
{
    private readonly Action<Jitter2.Logger.LogLevel, string>? _listener;

    public JitterLogMute()
    {
        _listener = Jitter2.Logger.Listener;
        Jitter2.Logger.Listener = null;
    }

    public void Dispose() => Jitter2.Logger.Listener = _listener;
}
