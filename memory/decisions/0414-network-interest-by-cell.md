# ADR 0414 — Network interest by cell

- **Date:** 2026-12-25
- **Status:** accepted
- **Docs:** docs/networking/replication-of-entities.md#only-what-is-near

## Context

Every client got every networked entity (ADR 0393). With 10,000 of them a snapshot is far beyond a packet, and the server writes all of them once for each client (#448).

## Decision

- **A client sees from what it owns.** `Networked.Authority` already says whose an entity is, so there is no component for viewpoints. That fits one hero and an army alike.
- **Square cells of the game's own size**, not `WorldCell`: how far a client sees is a matter of the game, and 64 m is right for few. A client has its cells and their neighbours.
- **What leaves is despawned on the client**, with the same id when it returns, rather than frozen: a frozen enemy is worse than none. Entities of the level are the exception, as the client loaded them itself.
- **Off by default**: small games are simpler when every client has everything.
- **No grid of entities.** A client's set of cells changes when something of its own crosses a border; then all entities are looked at, about 0.1 ms for 10,000. Otherwise only those that crossed one are.

## Consequences

- With the snapshots in sight bounded by what is near, `MaxSnapshotBytes` is a guard against crowds and no longer the rule.
- A snapshot from before an entity left may arrive after it came back. The client leaves out what is older than the copy it has.
- A new entity attached to one that clients had already was sent together with that one again, which the client refused, so it never appeared. The rewrite of the spawn messages fixes that.
