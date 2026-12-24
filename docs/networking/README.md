# Networking

Multiplayer is server-authoritative. A server and its clients exchange typed messages over UDP (ENet), an in-process
loopback, or Steam's relay. On top of that, entities with a `Networked` replicate: what the server spawns appears on the clients, `[Replicated]`
components travel as delta snapshots and are interpolated, and messages arrive as events for systems. The same game
executable runs as a dedicated server with `--headless`.

## Pages

| Page | What it covers |
|---|---|
| [Networking](networking.md) | Messages, transports, replication and the connection lifecycle |
| [Replication of entities](replication-of-entities.md) | What a server's systems do to entities with a `Networked`, on every client |
| [Steamworks](steamworks.md) | Optional Steam integration: identity, friends, lobbies, rich presence, the overlay and achievements |
