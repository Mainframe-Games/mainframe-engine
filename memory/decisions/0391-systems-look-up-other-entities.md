# ADR 0391 — Systems read and write components of other entities through `Lookup<T>` and `LookupMut<T>`

- **Date:** 2026-12-24
- **Status:** accepted
- **Docs:** docs/engine/ecs.md#other-entities

## Context

A `[System]` method saw the components of the entity it ran on, resources and events. Whatever chases, aims at or belongs to another entity had no way to read that one. The Demo's scenes worked round it with a resource per question ("where is the hero") or with `Commands.Add` over a component that was there already. Games have such cases everywhere.

## Decision

- **Two more parameters:** `Lookup<T>` reads, `LookupMut<T>` writes. They are named and shaped as `Res<T>` and `ResMut<T>` are.
- **The scheduler knows them.** A lookup counts as a read or write of `T` when systems are compared, so none runs beside a writer. It adds nothing to the query.
- **`LookupMut<T>` runs the system on one thread**, as a write to a resource does: two chunks could write the same entity.
- **A system that writes `T` cannot look `T` up too.** Its chunks run on several threads, so the read would depend on their timing. The generator reports it (MFG013) and says what to take instead.

## Alternatives

- **The whole `World` as a parameter:** nothing would be known about what is touched, so such a system would run alone.
- **Queries as parameters,** as Bevy has: they cover more (all enemies, for each turret), at the price of a second way to write a loop. Navigation, physics queries and events cover those cases so far. This does not stand in their way.

## Consequences

- A lookup goes through the entity's record, about as `World.Read<T>` does: right for one or two per entity, not a way to loop over many.
