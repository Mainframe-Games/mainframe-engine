namespace MainframeEngine;

/// <summary>
/// Marks a field of a component as replicated: entities with a <see cref="Ecs.Networked"/> have its value on every client, which the server sends when it changes
/// (delta snapshots at <see cref="Networking.MultiplayerApi.TickRate"/>). On the component itself it stands for all of its public fields, and on a tag for whether an
/// entity has it (docs/networking/replication-of-entities.md). <c>MainframeEngine.Generators</c> emits typed change detection and serialization for it; no
/// reflection runs.
/// </summary>
/// <remarks>
/// Supported types: <c>bool</c>, integer and floating-point primitives, <c>decimal</c>, <c>char</c>, enums, <c>Vector2/3/4</c>, <c>Vector2D/3D</c>, <c>Quaternion</c>,
/// <c>System.Drawing.Color</c>, <see cref="Transform3D"/>, <see cref="Transform2D"/>, <see cref="Networking.PeerId"/> and structs implementing both
/// <see cref="Networking.INetworkTransferable"/> and <see cref="IEquatable{T}"/>. A component may have at most 64.
/// </remarks>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field | AttributeTargets.Struct, Inherited = true)]
public sealed class ReplicatedAttribute : Attribute
{
    /// <summary>
    /// Clients render the value <see cref="Networking.MultiplayerApi.InterpolationDelay"/> in the past, blending
    /// between snapshots (and extrapolating briefly when they are late) instead of snapping. For <c>float</c>,
    /// <c>double</c>, <c>Vector2/3/4</c>, <c>Vector2D/3D</c> and <c>Quaternion</c> (slerp).
    /// </summary>
    public bool Interpolate { get; set; }
}
