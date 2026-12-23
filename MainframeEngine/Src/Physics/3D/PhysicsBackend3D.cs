using System.Numerics;

namespace MainframeEngine;

/// <summary>
/// The simulation under a <see cref="PhysicsSpace3D"/>: bodies with their shapes, the step, what touches what, and the
/// queries (ADR 0342). The space keeps the nodes' side (records, pending changes, interpolation, signals) and calls this
/// for everything a physics library does, so the library can be exchanged: <see cref="JitterBackend3D"/>
/// today, <see cref="JoltBackend3D"/> from J5 on.
/// </summary>
/// <remarks>
/// Bodies are named by their <see cref="BodyRecord3D"/>; a backend keeps its own handles in it. All calls come from the
/// main thread, between steps. A call that takes a record with a body needs <see cref="BodyRecord3D.HasBody"/>, except
/// where it says otherwise. Nothing here allocates in steady state.
/// </remarks>
internal abstract class PhysicsBackend3D : IDisposable
{
    /// <summary>Gravity in m/s².</summary>
    public abstract Vector3 Gravity { get; set; }

    /// <summary>Bodies currently awake.</summary>
    public abstract int ActiveBodyCount { get; }

    // ---- bodies --------------------------------------------------------------------------------------------------

    /// <summary>Creates the record's body, of the record's kind and without shapes (not for areas).</summary>
    public abstract void CreateBody(BodyRecord3D record, Vector3 position, Quaternion rotation);

    /// <summary>Removes the record's shapes and body (if any); bodies resting on it wake.</summary>
    public abstract void Remove(BodyRecord3D record);

    /// <summary>The record's <see cref="BodyRecord3D.Kind"/> changed.</summary>
    public abstract void SetKind(BodyRecord3D record);

    /// <summary>Applies the node's gravity scale, damping, CCD, sleeping and axis locks; damping is for steps of <paramref name="delta"/>.</summary>
    public abstract void SetProperties(BodyRecord3D record, float delta);

    /// <summary>The node's contact monitor was turned on or off (<see cref="CollectTouching"/> is only asked for bodies with one).</summary>
    public abstract void OnContactMonitorChanged(BodyRecord3D record, float delta);

    public abstract void SetMaterial(BodyRecord3D record, float friction, float restitution);

    /// <summary>The record's layer, mask or group changed: contacts it no longer allows end now, and what touched it wakes.</summary>
    public abstract void OnFilterChanged(BodyRecord3D record);

    /// <summary>The record's <see cref="BodyRecord3D.Excluded"/> changed. When it <paramref name="grew"/>, contacts it no longer allows end now.</summary>
    public abstract void OnExclusionsChanged(BodyRecord3D record, bool grew);

    public abstract void GetPose(BodyRecord3D record, out Vector3 position, out Quaternion rotation);

    /// <summary>Moves the body there at once; its velocities are kept, and it wakes unless it is static.</summary>
    public abstract void SetPose(BodyRecord3D record, Vector3 position, Quaternion rotation);

    public abstract Vector3 GetLinearVelocity(BodyRecord3D record);

    public abstract Vector3 GetAngularVelocity(BodyRecord3D record);

    public abstract void SetLinearVelocity(BodyRecord3D record, Vector3 velocity);

    public abstract void SetAngularVelocity(BodyRecord3D record, Vector3 velocity);

    /// <summary>Both velocities at once: how a kinematic body is driven each step.</summary>
    public abstract void SetVelocity(BodyRecord3D record, Vector3 linear, Vector3 angular);

    public abstract bool IsAwake(BodyRecord3D record);

    public abstract void Wake(BodyRecord3D record);

    /// <summary>A force (N) for the next step at a world position (null: the centre of mass); wakes the body.</summary>
    public abstract void AddForce(BodyRecord3D record, Vector3 force, Vector3? position);

    /// <summary>An impulse (N·s) now at a world position (null: the centre of mass); wakes the body.</summary>
    public abstract void AddImpulse(BodyRecord3D record, Vector3 impulse, Vector3? position);

    /// <summary>A torque (N·m) for the next step; wakes the body.</summary>
    public abstract void AddTorque(BodyRecord3D record, Vector3 torque);

    /// <summary>Gravity for the coming step on awake bodies whose gravity scale is neither 0 nor 1.</summary>
    public abstract void AddScaledGravity(List<BodyRecord3D> records);

    // ---- shapes (records without a body too: areas) --------------------------------------------------------------

    /// <summary>
    /// <paramref name="shape"/> will be added under <paramref name="linear"/> before the next step or query: a backend may start making it on the job
    /// workers.
    /// </summary>
    public virtual void BuildAhead(Shape3D shape, in Basis linear)
    {
    }

    public abstract void ClearShapes(BodyRecord3D record);

    /// <summary>
    /// Adds <paramref name="shape"/> under <paramref name="linear"/> (rotation and scale) and <paramref name="translation"/>
    /// in the record's space, and returns how many shapes that made. Throws <see cref="ArgumentException"/> or
    /// <see cref="InvalidOperationException"/>, having added nothing, for a degenerate shape.
    /// </summary>
    public abstract int AddShape(BodyRecord3D record, CollisionShape3D owner, Shape3D shape, in Basis linear, Vector3 translation);

    /// <summary>The record's shapes are complete (after <see cref="ClearShapes"/> and the <see cref="AddShape"/> calls).</summary>
    public abstract void OnShapesAdded(BodyRecord3D record);

    /// <summary>
    /// Mass (kg), with the inertia its shapes give it. Throws <see cref="ArgumentException"/> or
    /// <see cref="InvalidOperationException"/> when they give none.
    /// </summary>
    public abstract void SetMass(BodyRecord3D record, float mass);

    public abstract void SetUnitInertia(BodyRecord3D record, float mass);

    /// <summary>Whether <see cref="RayCast"/> may run on several threads at once.</summary>
    public virtual bool ConcurrentQueries => false;

    // ---- joints (see PhysicsSpace3D.Joints) ----------------------------------------------------------------------

    /// <summary>
    /// Joins <see cref="JointRecord3D.A"/> and <see cref="JointRecord3D.B"/> (null: the world) at the record's frames.
    /// <see cref="SetJoint"/> follows. Throws <see cref="ArgumentException"/> for degenerate data.
    /// </summary>
    public abstract void CreateJoint(JointRecord3D record);

    /// <summary>Does nothing for a joint that was not created.</summary>
    public abstract void RemoveJoint(JointRecord3D record);

    public abstract void SetJointEnabled(JointRecord3D record, bool enabled);

    /// <summary>Takes the limits, motors and springs from the node.</summary>
    public abstract void SetJoint(JointRecord3D record);

    /// <summary>The target and strength of a <see cref="BoneDrive3D"/>.</summary>
    public abstract void SetPull(JointRecord3D record, in JointPull3D pull);

    /// <summary>What the joint applied in the last substep.</summary>
    public abstract JointLoad3D GetJointLoad(JointRecord3D record);

    // ---- stepping ------------------------------------------------------------------------------------------------

    /// <summary>Called right before <see cref="Step"/>, after the forces of the nodes.</summary>
    public virtual void BeforeStep(float delta)
    {
    }

    public abstract void Step(float delta);

    /// <summary>Adds the bodies touching <paramref name="record"/>'s after the step (one may come twice).</summary>
    public abstract void CollectTouching(BodyRecord3D record, List<BodyRecord3D> results);

    /// <summary>Called once per step before the area calls below, with every area of the space.</summary>
    public abstract void BeginAreaScan(List<BodyRecord3D> areas);

    /// <summary>Adds each body on a layer of the area's mask that overlaps the area, once.</summary>
    public abstract void CollectBodiesInArea(BodyRecord3D area, List<BodyRecord3D> results);

    public abstract bool AreasOverlap(BodyRecord3D area, BodyRecord3D other);

    // ---- queries (see PhysicsDirectSpaceState3D) -----------------------------------------------------------------

    public abstract bool RayCast(Vector3 from, Vector3 direction, out RayHit3D hit, uint mask, BodyRecord3D? exclude, bool hitFromInside);

    public abstract bool ShapeCast(Shape3D shape, Vector3 position, Quaternion rotation, Vector3 motion, out ShapeCastHit3D hit, uint mask,
        BodyRecord3D? exclude);

    public abstract int IntersectShape(Shape3D shape, Vector3 position, Quaternion rotation, List<CollisionObject3D> results, uint mask,
        BodyRecord3D? exclude);

    public abstract int IntersectPoint(Vector3 point, List<CollisionObject3D> results, uint mask, BodyRecord3D? exclude);

    // ---- character queries (see PhysicsSpace3D) ------------------------------------------------------------------

    public abstract bool CastBody(BodyRecord3D record, Vector3 position, Quaternion rotation, Vector3 motion, out BodyCastHit3D hit);

    public abstract int RecoverBody(BodyRecord3D record, ref Vector3 position, Quaternion rotation, float margin,
        Span<CharacterContact3D> contacts, out bool pushed);

    public abstract bool SettleBody(BodyRecord3D record, ref Vector3 position, Quaternion rotation, float margin, BodyRecord3D other, float maxGap);

    public abstract void Dispose();
}

/// <summary>Impulses of a joint in one substep: N·s and N·m·s. Angular motors do not count (ADR 0211).</summary>
internal readonly record struct JointLoad3D(float LinearImpulse, float AngularImpulse);

/// <summary>Body B's target pose in body A's space and how strongly it is drawn there; a frequency or maximum of 0 turns a part off.</summary>
internal record struct JointPull3D
{
    public Quaternion TargetRotation;
    public Vector3 TargetPosition;
    public float AngularFrequency, AngularDampingRatio, MaxTorque;
    public float LinearFrequency, LinearDampingRatio, MaxForce;
}
