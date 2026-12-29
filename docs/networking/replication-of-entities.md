# Replication of entities

## Purpose

What a server's systems do to its entities, on every client: they appear, move, change and go. An entity with a `Networked` is replicated by the [`MultiplayerApi`](networking.md#replication) of the scene tree. ([ADR 0393](../../memory/decisions/0393-entities-are-replicated-by-change-ticks.md))

```csharp
[Component, Replicated]                                      // all of its public fields
public struct Health { public int Points = 100; public Health() { } }

public struct Aim
{
    [Replicated(Interpolate = true)] public float Pitch;     // only these fields
    [Replicated] public Weapon Weapon;
    public float Recoil;                                     // each peer's own
}

[Replicated] public struct Stunned : ITag;                   // whether an entity has it

// Both ends, before starting: the scenes that are spawned, in the same order.
api.RegisterScene(tank);                                     // an EntityScene; its root has a Networked
api.RegisterScene(shell);

// Server: spawn them like anything else.
commands.Spawn(tank.Prefab, place);
api.Spawn(tank, place, authority: peer);                     // the same at once, for a player who joined

[System]                                                     // server: change them like anything else
private static void Burn(ref Health health, in Burning burning) => health.Points -= burning.Damage;
```

There is nothing to call for a change, and nothing to send. `Networked.Transform` (on by default) adds the entity's `LocalTransform` or `LocalTransform2D`, blended; `WorldCell` comes along with it. `MultiplayerApi` is a resource of the world
(`Res<MultiplayerApi>`), so that systems can ask `IsServer`.

## What a client has

| On the server | On the clients |
|---|---|
| A copy of a registered scene, spawned in any way | A copy of the same scene. Entities below the root that have a `Networked` of their own are kept up to date too; the others are what the scene says |
| An entity of the level (`SceneTree.ChangeScene`) | The entity of the same place in the same file, once the client has loaded that level: before the server's news or after it |
| An entity of no scene | A new entity with its replicated components, nothing else |
| `Parent` on a new root: a networked entity, or one of the level | The same. A `Parent` that changes later is **not** followed |
| A replicated component or tag added or removed | The same |
| Despawned, or its `Networked` removed | Despawned, with what hangs on it |
| A client joins late | It gets all of it, as it is then |

Fields that are not replicated keep the scene's values, and what a client's systems write to replicated ones stays until the server's next change of that field. So let systems that decide things run on the server only:

```csharp
[System]
private static void Decay(Res<MultiplayerApi> net, ref Health health)
{
    if (net.Value.IsServer) …
}
```

Offline, `IsServer` is true, and the same game runs by itself.

- **Which entity:** `Networked.Id` is the same number on all peers; `api.FindEntity(id)` finds it. It is 0 until the first net tick after the spawn. An id is used again only after 255 others in its place.
- **Whose:** `Networked.Authority` is the peer it belongs to. Set it on the server; it follows. When that client leaves, its entities are despawned, also those spawned since the last net tick, or are the server's again (`DespawnOwnedOnDisconnect = false`). Entities of the level always stay.
- **Events on a client:** `NetworkSpawned(entity)` when something is there with its values, and `NetworkDespawned(id, isOutOfSight)` when it has gone.

## Only what is near

In a large world a client gets only the entities near its own ([ADR 0414](../../memory/decisions/0414-network-interest-by-cell.md)):

```csharp
api.InterestCellSize = 100f;                                 // on the server, before it starts
var tank = api.Spawn(tank, place, authority: peer);          // from here on the peer sees what is around its tank
```

The world is cut into square cells: X and Z in 3D, whatever the height, and X and Y in 2D. A client has what is in the cells of the entities with its `Authority`, and in the eight around each. With a size of 100 that is everything up to 80 m
away, and nothing beyond 230 m. Choose it by how far something has to be seen.

- **A client with nothing of its own sees nothing** but what is everywhere. Give someone who only watches an entity to fly around with.
- **Everywhere:** what has no transform, such as a score, and what has `Networked.Everywhere`, such as the towers on everyone's map.
- **Out of sight:** the client's copy is despawned, and `NetworkDespawned.IsOutOfSight` tells it from one that is really gone, so that nothing explodes. When it comes near again there is a new copy with the values of that moment, the same `Id`,
  and a `NetworkSpawned`.
- **Entities of the level** stay on the client, as they were when last seen, and are brought up to date when they are near again. It hears at once when one is despawned.
- **What was spawned with a networked `Parent`** comes and goes with it, wherever it is itself.
- **Messages** still go to everyone they are sent to, and `FindEntity` is null for what a client does not have. `api.IsSeenBy(peer, entity)` tells whom a message about an entity concerns.
- A border counts a tenth of a cell further out for what is inside already, so nothing flickers there.

## Messages

What a client wants, such as the input of its player, and what happens once, such as an explosion, go as messages. Systems read them as [events](../engine/ecs.md#events).
([ADR 0407](../../memory/decisions/0407-messages-of-a-game-are-events.md))

```csharp
public struct Drive : INetworkTransferable { public uint Tank; public Vector2 Stick; … }

api.RegisterMessage<Drive>();                                // both ends, before starting, in the same order

[System]                                                     // the player's side
private static void Steer(ResMut<MultiplayerApi> net, in LocalPlayer player, in Networked tank)
    => net.Value.SendToServer(new Drive { Tank = tank.Id, Stick = player.Stick }, NetChannel.Unreliable);

[System]                                                     // the server's
private static void Drive(Res<MultiplayerApi> net, EventReader<Received<Drive>> drives, LookupMut<Engine> engines)
{
    foreach (ref readonly var it in drives)
    {
        if (net.Value.IsServer && net.Value.FindEntity(it.Message.Tank, it.Sender) is { IsNull: false } tank)
            engines[tank].Throttle = Vector2.Clamp(it.Message.Stick, -Vector2.One, Vector2.One);
    }
}
```

| Call | Who gets it |
|---|---|
| `SendToServer(message)` | The server's systems. From the server itself and offline too, so the player who hosts needs no code of their own |
| `SendToClients(message)` | The systems of every client that has joined, and the server's own, for its player |
| `SendToClient(peer, message)` | One of them; `ServerPeerId` is the server itself |

- **Check who asks.** Anyone can send any id. `FindEntity(id, sender)` finds the entity only when `sender` is its `Authority`; check the values as well.
- `Received<T>.Sender` is `ServerPeerId` for what comes from the server and for what it sends to itself. Its own messages arrive at the start of the next frame.
- A system that sends takes `ResMut<MultiplayerApi>`, because two cannot send at once.
- An entity has no `Id` in the frame it is spawned. Where something starts with it, give it a component, or let clients read `NetworkSpawned`.
- Reliable messages come in order with spawns and despawns. Unreliable ones may come before the spawn or after the despawn of what they are about; `FindEntity` is null then.
- What comes from a peer that has not joined, or has been thrown out, is not heard.

## Which fields

Fields and properties of `bool`, integers, `float`, `double`, `decimal`, `char`, enums, `Vector2/3/4`, `Vector2D/3D`, `Quaternion`, `System.Drawing.Color`, `Transform3D`, `Transform2D`, `PeerId`, and structs that implement
`INetworkTransferable` **and** `IEquatable<T>` (finding changes must not box). No strings and other references: a component has none. At most 64 to a component. `Interpolate` blends `float`, `double`, vectors and quaternions, 0.1 s behind;
the others are set as they arrive. The generator (`ReplicatedComponentGenerator`) writes an `IReplicationCodec<T>` for each component and reports what it cannot send (MFG007, also for `[Replicated]` in a class; MFG009).

An `Entity` field cannot be replicated yet: its handle means nothing to another peer. Send the `Networked.Id` of what it points to.

## How it works

```mermaid
flowchart LR
    S["Systems write columns"] --> C
    C["Capture, each net tick<br/>skips chunks that nothing wrote to,<br/>compares fields in the others"] --> T["Per slot: values, and the tick<br/>of each field's last change"]
    T --> W["For each client: what is newer<br/>than it has acknowledged"]
    W --> R["Client: values by slot"] --> E["Entities at once,<br/>or blended every frame"]
```

- **Slots.** Every networked entity has a slot, a small number that the server gives and all peers use. It indexes flat arrays, on both ends; nothing is looked up by a key. With an 8-bit generation it is the entity's `Id`.
- **Change ticks.** A column that nobody took as `ref` since the last net tick costs one comparison per chunk ([change ticks](../engine/ecs.md#change-ticks)). In the others, each field is compared with the last captured value,
  so a system that writes what was there already sends nothing. Structure (spawns, despawns, removed components) is looked at only when `World.StructureVersion` has moved.
- **Spawns** go out on the reliable channel in messages of about a kilobyte, parents first, with all values.
- **[Snapshots](networking.md#delta-snapshots)** have for each entity `slot (varint) · generation (byte) · length (varint) · per component: index (varint), mask (varint), changed fields`, and a slot of 0 at the end.
  A mask of 0 says that the component is gone. What a client acknowledged is kept per entity, so that loss and reordering are harmless. With a `MaxSnapshotBytes`, the next snapshot goes on where the last had to stop.
- **Interest.** Each root has its cell, looked at only where a transform changed, and each client the set of cells it sees. The two are compared when an entity gets into another cell, or something of the client's does. What a client does not
  have counts as acknowledged for ever, so a snapshot passes over it like over what stands still.
- **Blending.** A client keeps the last 16 values of each blended component, and works only on those that are still on their way; what stands still is not written, so nothing downstream takes it for changed. Angles of `LocalTransform2D` take the short way round,
  and values from before a change of `WorldCell` are counted from the new cell.
- **Agreement.** The replication fingerprint covers the registered scenes, and the names and fields of all replicated components. Peers that differ are refused with `ProtocolMismatch`.

## Performance

0 bytes in steady state. `EntityReplicationBenchmarks`, with a transform and one more component changed on every entity; the goal of [the migration](../proposals/ecs-migration.md) is that an entity among 10,000 costs no more than a node did among 1,000.

| 0 B each (M5) | 1,000 nodes | 1,000 entities | 10,000 entities | Goal |
|---|---|---|---|---|
| `CaptureChanges` (the server finds what changed) | 13.5 µs | 10.6 µs | 100 µs | 110 µs |
| `EncodeSnapshot` (one client's snapshot) | 13.5 µs | 14.5 µs | 138 µs | 158 µs |
| `DecodeSnapshot` (a client reads and applies it) | 23.4 µs | 18.9 µs | 198 µs | 248 µs |

With 10,000 entities on 5 km by 5 km that all move, and 64 clients, a net tick takes 0.35 ms with cells of 50 m and 9.8 ms with everything for everyone (`InterestBenchmarks`, on a cloud machine; 0 B).
A snapshot with nine moving neighbours has a few hundred bytes.

Entities that do not change cost next to nothing: 10,000 are 0.1 µs to capture and 1.4 µs for each client. The goals are ten times what 1,000 nodes cost before.

## Known issues / limits

- **What comes into sight at once is sent at once**, on the reliable channel: a client that jumps into a crowd gets all of it in one tick.
- **Within sight, all entities count the same**: there is no lower rate for those further away.
- **An entity that leaves its parent, or gets another, does so on the server only.**
- **A part of a scene is replicated only in a new copy of it**: a `Networked` that is added below a root later is an entity of its own, without the scene's other components on the clients.
- **At most 16.7 million** networked entities at a time.

## Related docs

[Networking](networking.md) · [ECS](../engine/ecs.md) · [Scenes of entities](../assets/entity-scenes.md)
