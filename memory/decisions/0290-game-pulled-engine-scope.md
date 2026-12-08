# ADR 0290 — Games pull engine features; genre systems live in the game

- **Date:** 2026-12-08
- **Status:** accepted
- **Docs:** [docs/milestones.md](../../docs/milestones.md), [ADR 0283](0283-gameplay-toolkit-split-into-milestones.md),
  [ADR 0289](0289-editor-and-showcase-repos.md)

## Context

The roadmap is organised by feature, not by game: 59 open rows across the G milestones, M11–M13 and consoles. Many
features were built ahead of any game that needed them (navigation alone has grid A*, polygon navmeshes, Recast 3D,
ORCA avoidance and async queries). Every one of them is code to maintain while the games wait.

Two games now build on the engine through the `engine/` submodule, and they need different things. The Solarpunk
colony sim (`Crowd`) needs thousands of agents, a job scheduler and a simulation tick, which one node per entity will
not carry. Buy My Snake Oil needs none of that. Building both games' needs into the engine "for any game" is how it
turns into a generic engine that serves neither.

## Decision

- **Engine scope is what every game needs:** rendering, content and packs, input, audio, UI, saves, physics, export,
  localization, the profiler and tooling. What is already built stays.
- **New engine features are pulled by a game.** A feature starts from an issue that names the game and what it is
  blocked on. No game asking means it is not built. Roadmap rows no game has asked for can be marked ⏭ skipped
  (ADR 0283) at the next state sync; their proposals stay.
- **Genre systems live in the game repo**, built on the engine's public API: colony simulation, economies, card rules,
  crowd agents. Games may skip the node tree for hot paths and drive the servers (`RenderServer`, the physics and
  navigation servers) from their own data.
- **The engine adds the hook, not the system.** When a game cannot build its system outside the engine (an internal
  type, a missing server call, a per-frame cost only the engine can remove), the request is for that seam.
- **Promotion:** when a second game needs a system one game already has, it moves into the engine, generalised only
  as far as those two games need.
- The Demo and the showcases show existing features; they do not pull new ones on their own.
- Unchanged: games never patch `engine/` (ADR 0289, the workflow's engine-bug page). Building a system on the API is
  not patching.

## Ruled out

- **Rewriting the engine as a modular framework** (optional packages, plug-in layers): more generic-engine work with
  no game asking for it. The node tree over servers already lets a game replace the parts it needs to.
- **A fork of the engine per game:** fixes stop flowing between games, and there are n engines to maintain.
- **Freezing the engine:** games still need fixes, hooks and performance work only the engine can do.
- **Keeping the feature roadmap as is:** the trap this decision exists to avoid.

## Consequences

- The engine grows slower, and every new engine feature has a game to test it against.
- Game repos carry more of their own code, and two games may duplicate a system until it is promoted.
- Engine proposals and milestone rows say which game pulls them.
- API gaps show up sooner: a game building on the servers finds missing calls that engine-internal features never
  hit.

## Revisit when

- The engine gets users outside Mainframe Games who ask for features no in-house game needs.
- Duplicated systems across games cost more than promoting them early.
- A game's genre needs an engine change too deep to express as a hook (for example a different scene model).
