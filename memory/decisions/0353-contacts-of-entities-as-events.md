# ADR 0353 — Contacts and triggers of entities are events, compared once per step

- **Date:** 2026-12-24
- **Status:** accepted
- **Docs:** docs/physics/physics.md#contacts-and-triggers-of-entities, docs/engine/ecs.md#events

## Context

Nodes learn what they touch from signals (`BodyEntered`, `Area3D`). Bodies of entities (ADRs 0348, 0349) could not say it at all, so a game of systems had no bullets, pickups or damage zones. Events between
systems exist since ADR 0352.

## Decision

- **Four event types for both dimensions**: `ContactBegan`, `ContactEnded`, `TriggerEntered`, `TriggerExited`, each two entities. A system for damage does not care which physics made the contact.
- **A body reports when it asks to** (`ReportsContacts`), as `ContactMonitor` does for nodes. Reading the contacts of all bodies would cost every game for what few of them need.
- **A trigger is a component of its own** (`Trigger3D`, `Trigger2D`) beside a collider, not a mode of the body: it has no mass, velocity or place in the simulation, and is an overlap query after the step.
- **One sorted list of pairs per kind**, compared with that of the last step. This gives the same order of events on every run and needs no bookkeeping per body, for both physics libraries.
- **A node's body is named by the node's entity**, which mirrors it already.

## Alternatives

- **The libraries' own begin and end events**: Jolt's come from its worker threads and stop for sleeping bodies, Box2D's need flags on both shapes. Both would need the same list to be put in order.
- **Lists of touching entities in a component**: they have no fixed size, and most readers want the change, not the state.

## Consequences

- Reporting costs a look-up per reporting body and step, also while it sleeps.
- A touch that begins and ends within one step is not told.
- No contact point, normal or impulse yet; a system can read velocities, or cast a ray.
