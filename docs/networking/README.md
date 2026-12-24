# Networking

Multiplayer is server-authoritative. A server and its clients exchange typed messages over UDP (ENet), an in-process
loopback, or Steam's relay. On top of that, nodes replicate: the server spawns scenes on clients, `[Replicated]`
members travel as delta snapshots and are interpolated, entities with a `Networked` component do the same with their components, and `[Rpc]` methods are checked for authority. The same game
executable runs as a dedicated server with `--headless`.

## Pages

| Page | What it covers |
|---|---|
| [Networking](networking.md) | Messages, transports, replication, RPCs and the connection lifecycle |
| [Replication of entities](replication-of-entities.md) | What a server's systems do to entities with a `Networked`, on every client |
| [Steamworks](steamworks.md) | Optional Steam integration: identity, friends, lobbies, rich presence, the overlay and achievements |
