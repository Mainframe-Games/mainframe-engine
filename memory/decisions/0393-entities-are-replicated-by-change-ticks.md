# ADR 0393 — Entities are replicated by slots and change ticks, through the same `MultiplayerApi`

- **Date:** 2026-12-24
- **Status:** accepted
- **Docs:** docs/networking/replication-of-entities.md

## Context

Replication knew nodes only: an object per node with a state object per declaring type (ADR 0040), captured by asking each node for each member at every net tick. Games of systems have thousands of entities, most of which do not change from one tick to the next,
and the ECS already knows which columns were written. Issue #378 asks for ten times as many at the per-entity cost of a node.

## Decision

- **A component `Networked` makes an entity replicated**, whichever way it was spawned. `MultiplayerApi.RegisterScene(EntityScene)` stamps the scene into the `Networked`s of its prefab, so that a copy says itself what it is a copy of, and no spawn call is special.
- **`[Replicated]` is the one attribute**, on fields of components, on a whole component, or on a tag. The generator writes a static `IReplicationCodec<T>`; the loops are compiled per component type and nothing is boxed or virtual per field.
- **Every entity has a slot, given by the server and used by all peers.** All state is in arrays by slot. The wire has slots, which are short.
- **Capture reads change ticks, then compares values.** The ticks skip whole chunks. The comparison finds the fields, because `ref` marks a column whether anything differs or not, and because clients need ticks per field.
- **The protocol of nodes stays**: ticks, acknowledgements per entity, budget, handshake and interpolation are shared. Entities follow the nodes in a snapshot.
- **Clients write only what moves.** Blended values are written while they are on their way, and not afterwards, so that change ticks mean something on a client as well.

## Alternatives

- **Sending chunks of columns as they are**: smaller and faster while everything changes, but archetypes and rows differ between peers, and a lost packet or a budget then costs much more.
- **Ids from a counter**, as nodes have: a dictionary look-up for each entity in each snapshot, and longer ids.
- **A separate server class for entities**: two connections, two clocks, or the sharing under another name.

## Consequences

- A game may have networked nodes and entities at the same time until the node tree goes.
- RPCs, `Entity` fields and reparenting of entities are not covered yet, nor interest management.
- Memory is one value per slot and component type, on the server and the client, and 16 of the blended ones on the client.
