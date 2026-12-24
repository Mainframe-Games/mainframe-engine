# ADR 0407 — The messages of a game are events

- **Date:** 2026-12-25
- **Status:** accepted
- **Docs:** docs/networking/replication-of-entities.md

## Context

Nodes have RPCs: a method that runs on another peer, on the same node. Entities have no methods (ADR 0393 left this open), and the nodes go with #381. Games could send messages on
`MultiplayerApi.Bus`, but its handlers are not systems, have to be subscribed again after each start, are not called for the player who hosts, and leave every check to the game.

## Decision

- **`RegisterMessage<T>()`** makes a message type one that systems read as `EventReader<Received<T>>`: who sent it, and what. It holds for every start of the `MultiplayerApi`.
- **`SendToServer`, `SendToClients` and `SendToClient` also reach the sender itself** where it is one of those meant: a server is its own client, and so is a game that runs offline. What `CallLocal` was for
  RPCs is always so. A game has one path for input, whether its player hosts, joins or plays alone.
- **`FindEntity(id, owner)`** is what `RpcMode.Authority` was: the entity, if it belongs to that peer.
- **Nothing is generated.** A message is a struct that writes itself, like those of the bus.

## Consequences

- What a server sends to itself is held until the next frame, so that a system may send while another reads.
- An event is read by whoever wants to. A system for clients that must not run on a server without a player asks `IsServer`, or is not added there.
- Message types that are only registered with `Messages` behave as before: `SendToServer` is false on a server.
- `mfe upgrade` cannot turn an RPC into a message; it is work for whoever upgrades the game.
