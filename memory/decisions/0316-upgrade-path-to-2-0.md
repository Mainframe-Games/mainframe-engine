# ADR 0316 — The 2.0 upgrade path: 1.3 is the last 1.x and carries the upgrade tools

- **Date:** 2026-12-21
- **Status:** accepted (direction and release placement decided by the owner; the open items are listed in the doc)
- **Docs:** docs/design/future/upgrade-path.md

## Context

2.0 replaces the node tree with an ECS (docs/design/future/ecs-migration.md). The owner builds games with agents and
asked that an agent can move a 1.x game (MOTH first) to 2.0 easily, with the game behaving exactly the same. An audit of
`main` at v1.2.3 found that every file kind is versioned with upgrade steps, but the steps run only in memory on load
and nothing rewrites files on disk; that no API carries `[Obsolete]` and no check catches API breaks; and that only UI
files hot-reload, though reload functions for resources, textures and translations exist unwired.

A separate 1.4 "bridge" release was proposed to carry the baseline recording. The owner's games are prototypes, so the
owner decided against it: whatever the upgrade needs goes into 1.3.

## Decision

- **1.3 is the last 1.x release** and carries, beside G1g, the upgrade pieces that change no game behaviour: the
  `FileFormats` table with a fixture per past version, `mfe upgrade` for 1.x files (the editor's legacy-name migration
  moves into it), the `MF2xxx` readiness analyzer, package validation against v1.2.3, the `docs/upgrade/2.0/` guide with
  its PR check, and a lightweight baseline (`--seed`, `.mfinput` record and replay, `mfe upgrade baseline`).
- **`[Obsolete]` only where a replacement exists in the same release.** APIs whose replacement arrives with the ECS
  get an info-level readiness diagnostic with the same id and guide link, so games built with warnings as errors keep
  building. A rule becomes `[Obsolete]` in the PR that ships its replacement.
- **Sameness is checked by replay**, not claimed: a baseline of input replays, screenshots and a watch list of named
  values recorded on 1.3, compared per tick on 2.0 through a node-path-to-entity map (`mfe upgrade verify`).
- **The migration guide is written by the PRs that make the changes**, one entry per change with the reason, before and
  after code and its sameness pitfall.
- **The profiler stays the separate F12 overlay**, usable in play mode and in the in-game editor's edit mode; 2.0 adds a
  marker per ECS system and ECS counters, not a new profiler.

## Ruled out

- **A 1.4 bridge release:** more release work than prototypes justify.
- **`[Obsolete]` on every node API in 1.3:** the replacements do not exist yet, and the warnings would break game builds.
- **Comparing the agent tooling's raw state hash across 1.3 and 2.0:** the node tree and the ECS store state
  differently, so the hash cannot match; named values can.
- **Merging the profiler into the in-game editor:** the owner wants it separate.

## Consequences

- 1.3 grows by steps U0 and U1 of the proposal; they are tracked as their own issues so they land before the rest.
- The baseline is light by default (one replay per scene, a few screenshots, a short watch list); a game can record a
  fuller one later.
- Two rows of the editor phase-out change: `FileExtensionMigration` moves into `mfe`, and `GameAssemblyLoader` stays if
  code hot reload (step U6) is approved.
