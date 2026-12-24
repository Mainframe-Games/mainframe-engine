# ADR 0440 — A 1.x game is scaffolded, not translated

- **Date:** 2026-12-24
- **Status:** accepted
- **Docs:** docs/upgrade/2.0/converting.md, docs/proposals/upgrade-path.md

## Context

Step U4 of the upgrade path (#433). `mfe scene upgrade` (ADR 0403) converts the engine's nodes and stops at a game's own. An agent that ports a game needs the game's data in the scenes, code that
builds, and a list of what is left.

## Decision

- **Behaviour is not translated.** Each callback becomes a system with the old body in a comment. A translated body that is nearly right is harder to find than an empty one, and `mfe upgrade verify` says when it is right.
- **The code is read with Roslyn's syntax trees and never compiled.** On 2.0 the 1.x game does not compile, and the 1.x engine is not there to compile it against. Types are known by their simple names; the ones that are
  gone come from the API baseline (`GoneTypes.txt`, held to `CompatibilitySuppressions.xml` by a test). `mfe` ships `Microsoft.CodeAnalysis.CSharp` for it.
- **What cannot build is switched off with `#if MAINFRAME_1X`,** with all that uses it, so that the game builds at once and each piece is ported on a green build.
- **The game's components are written as JSON.** Their types are not in the process of `mfe`, so they cannot go through the registry.
- **All scenes or none.** A node of an unknown type stops the command before it writes. A node of an engine type without components does not: its entity keeps the place, and the report names it. One ragdoll would hold up a whole game otherwise.
- **`upgrade-map.json` has every node,** with null for one that is no entity, so that `verify` can compare a recording that names nodes.

## Consequences

- A game class with the name of a type that is gone is taken for that type, and the code that uses it is switched off for nothing.
- The 1.x Demo (23 scenes, 59 node classes) goes through and builds without a warning. CI does this with the smaller `Examples/UpgradeSample/v1`, whose source stays on 1.x for it.
