using MainframeEngine.Networking;

namespace MainframeEngine.Ecs;

/// <summary>
/// An entity that the server shows to the clients (docs/networking/replication-of-entities.md). While a <see cref="MultiplayerApi"/> is a
/// server, clients have a copy of it with its <see cref="ReplicatedAttribute"/> components, its transform and its <see cref="Authority"/>, which follow the
/// server's; when it is despawned or loses this component, the copies go. Without a server it does nothing.
/// </summary>
/// <remarks>
/// It goes on the root of a scene that is registered with <see cref="MultiplayerApi.RegisterScene(EntityScene, string)"/>, and on the entities below that change on
/// their own; on an entity of a level that every peer loads; or on one of no scene, whose copies then have its replicated components only.
/// </remarks>
[Component]
public struct Networked
{
    /// <summary>Whether <see cref="LocalTransform"/> or <see cref="LocalTransform2D"/> is replicated, smoothly. Turn it off for what stands still or what clients move themselves.</summary>
    public bool Transform = true;

    /// <summary>On the server, with a <see cref="MultiplayerApi.InterestCellSize"/>: whether all clients have it, however far away they are.</summary>
    public bool Everywhere;

    internal int Slot; // server and client: its number in EntityReplication; -1 for one that cannot be shown
    internal uint Scene; // the hash of the registered scene it came from; 0 for none
    internal int Part; // which of the scene's networked entities it is, 0 for the root

    /// <summary>As it is by default.</summary>
    public Networked()
    {
    }

    /// <summary>
    /// The peer it belongs to: the server unless one is set, on the server. It follows to the clients, and decides what becomes of the entity when that peer
    /// leaves (<see cref="MultiplayerApi.DespawnOwnedOnDisconnect"/>).
    /// </summary>
    public PeerId Authority { readonly get; set; }

    /// <summary>What it is called on every peer; 0 until the server's first tick with it.</summary>
    public uint Id { readonly get; internal set; }
}

/// <summary>An event on a client: an entity has come from the server, with everything that is attached to it and the values it has there.</summary>
/// <param name="Entity">The entity; the root of a scene.</param>
public readonly record struct NetworkSpawned(Entity Entity);

/// <summary>An event on a client: the server has despawned an entity, or the connection has ended. It is gone when systems read this.</summary>
/// <param name="Id">Its <see cref="Networked.Id"/>.</param>
/// <param name="IsOutOfSight">Whether it is still there on the server, and only too far away (<see cref="MultiplayerApi.InterestCellSize"/>). It has the same id when it comes back.</param>
public readonly record struct NetworkDespawned(uint Id, bool IsOutOfSight = false);
