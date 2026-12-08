---
summary: >-
  ADR 0290: games pull engine features, genre systems live in the game repo on the engine's API, the engine adds
  hooks, and a system moves into the engine when a second game needs it. AGENTS.md points to it.
---

# 2026-12-08: game-pulled engine scope

Branch `feature/game-pulled-engine-scope`. No plan (small: one decision and a pointer).

## What changed

- `memory/decisions/0290-game-pulled-engine-scope.md`: engine scope is what every game needs; a new engine feature
  starts from a game's issue; genre systems (the colony sim's simulation and crowds, Snake Oil's rules) live in the
  game repo and may drive the servers directly; the engine adds the hook, not the system; a system is promoted when a
  second game needs it.
- `AGENTS.md`: a three-line pointer to ADR 0290 in the Workflow section.

## Decisions

- [ADR 0290](../decisions/0290-game-pulled-engine-scope.md). The owner raised the risk of building a generic engine
  while the Solarpunk colony sim and Buy My Snake Oil need different things.

## Verified

- `check.sh`: ok.

## Not verified

- The build and test gates were not run: the change is Markdown only.
- The ADR says the Demo and the showcases do not pull new features on their own. The owner has not confirmed that
  line.

## State changes

None. Marking roadmap rows no game has asked for as ⏭ skipped (ADR 0283) is for the owner at a state sync.

## Next

- For each game, list the systems it needs that the engine lacks, marked game-owned or engine hook.
