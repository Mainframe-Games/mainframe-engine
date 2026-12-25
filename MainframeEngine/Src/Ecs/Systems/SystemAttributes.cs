namespace MainframeEngine.Ecs;

/// <summary>When in the frame a system runs (docs/engine/ecs.md#schedules). The host runs the schedules in this order.</summary>
public enum Schedule
{
    /// <summary>The fixed tick, 0 or more times a frame: simulation and physics.</summary>
    FixedUpdate,

    /// <summary>Once a frame: gameplay.</summary>
    Update,

    /// <summary>Once a frame after <see cref="Update"/>: work that reads what gameplay wrote (transform propagation).</summary>
    PostUpdate,

    /// <summary>Once a frame after <see cref="PostUpdate"/>: copying render data out of the world.</summary>
    Extract,
}

/// <summary>
/// Makes a static method a system (docs/engine/ecs.md#systems). The method's parameters say what it touches:
/// <c>ref T</c> writes a component, <c>in T</c> reads one, <see cref="Entity"/> is the row's entity,
/// <see cref="Res{T}"/> and <see cref="ResMut{T}"/> are world resources, and <see cref="Commands"/> records structural
/// changes. With <see cref="Span{T}"/> and <see cref="ReadOnlySpan{T}"/> parameters instead of <c>ref</c> and
/// <c>in</c>, the method is called once per chunk with whole columns. The source generator turns the method into an
/// <see cref="EcsSystem"/> nested in its class (<c>IntegrateSystem</c> for <c>Integrate</c>) and gives the class an
/// <c>AddSystems(Schedules)</c> method. The class must be <c>partial</c>.
/// </summary>
/// <example><code>
/// public static partial class MovementSystems
/// {
///     [System(Schedule.FixedUpdate)]
///     static void Integrate(ref Position position, in Velocity velocity, Res&lt;FixedTime&gt; time) =>
///         position.Value += velocity.Value * time.Value.Delta;
/// }
/// </code></example>
[AttributeUsage(AttributeTargets.Method)]
public sealed class SystemAttribute(Schedule schedule = Schedule.Update) : Attribute
{
    /// <summary>The schedule the system runs in.</summary>
    public Schedule Schedule { get; } = schedule;
}

/// <summary>The system only visits entities that also have these components or tags, without reading them.</summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = true)]
public sealed class WithAttribute(params Type[] components) : Attribute
{
    /// <summary>The component and tag types.</summary>
    public Type[] Components { get; } = components;
}

/// <summary>The system skips entities that have any of these components or tags.</summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = true)]
public sealed class WithoutAttribute(params Type[] components) : Attribute
{
    /// <summary>The component and tag types.</summary>
    public Type[] Components { get; } = components;
}

/// <summary>
/// The system skips a chunk unless one of these components changed in it since the system last ran
/// (docs/engine/ecs.md#change-ticks). A component that is not a parameter is required on the entity, and counts as read.
/// </summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = true)]
public sealed class ChangedAttribute(params Type[] components) : Attribute
{
    /// <summary>The component types.</summary>
    public Type[] Components { get; } = components;
}

/// <summary>
/// The system runs after another system of the same schedule. When that one records <see cref="Commands"/>, they are
/// applied before this system starts.
/// </summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = true)]
public sealed class AfterAttribute(Type type, string method) : Attribute
{
    /// <summary>The class that declares the other system.</summary>
    public Type Type { get; } = type;

    /// <summary>The other system's method name.</summary>
    public string Method { get; } = method;
}

/// <summary>
/// The system runs before another system of the same schedule, and the <see cref="Commands"/> it records are applied
/// before that one starts.
/// </summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = true)]
public sealed class BeforeAttribute(Type type, string method) : Attribute
{
    /// <summary>The class that declares the other system.</summary>
    public Type Type { get; } = type;

    /// <summary>The other system's method name.</summary>
    public string Method { get; } = method;
}
