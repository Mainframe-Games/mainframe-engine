# ADR 0289 — The editor and the showcases move to their own repositories, with the engine as a submodule

- **Date:** 2026-12-05
- **Status:** accepted; the editor's Game mode is frozen by [ADR 0291](0291-editor-game-mode-frozen.md)
- **Docs:** [docs/design/repo-split.md](../../docs/design/repo-split.md)

## Context

One repository holds the engine, the editor (`MainframeEngine.Editor`, `MainframeEngine.Video`) and two showcase games
(Forest, Neon). The owner sees the engine and the editor as separate products and may phase the editor out one day. One
`vX.Y.Z` tag versions the engine package and the editor together, and the engine's CI, release, `justfile`, docs site
and `AGENTS.md` carry the editor and the showcases (308 of the repo's Git LFS files are Forest and Neon content). The
engine does not depend on either: nothing under `MainframeEngine/` references them, and the editor uses only the
engine's public API.

## Decision

- The editor moves to `Mainframe-Games/mainframe-editor` ("Mainframe Editor", the name the app already has: ADR 0096).
- Forest and Neon move to `Mainframe-Games/mainframe-engine-showcase`. The Demo stays in the engine repo.
- Both new repos have the engine as a git submodule at `engine/` and reference engine projects through it.
- The editor never changes files under `engine/`: an engine feature or fix it needs is an issue and a PR in
  `mainframe-engine`, then a submodule bump.
- The editor has its own version line, continuing above the last combined release (`v1.1.x`), and releases on its own.
  A released editor is built with `engine/` on an engine release tag, and that tag is the `EngineInfo.Version` it
  reports and uses for New Project.
- Moved files keep their history (`git filter-repo`). The engine repo's history is not rewritten.
- The editor's docs move to its repo with their own small site; the engine site keeps a short Editor section that links
  to it.

## Ruled out

- **"Mainframe Engine Editor" as the name**: longer, and the app is already "Mainframe Editor".
- **The editor consuming the `MainframeEngine` NuGet package**: the editor needs `MainframeEngine.Export`, which no
  package ships; the package adds the generator as an analyzer, which would register the editor's nodes; and the
  editor's render tests need `RenderTests.Host`, which is not packaged. Making packages for all three is more work than
  the submodule, which keeps the "request, don't patch" rule anyway.
- **The showcases consuming the NuGet package**: Forest and Neon have driven engine features before they were released;
  a package would hold them back until an engine release.
- **Editor versions in lockstep with the engine**: an editor-only fix would need an engine release, and the other way
  round.
- **Rewriting the engine's history to drop the moved files**: needs a force push to `main`, which the repo rules forbid.
- **Moving the Demo**: it is tied to the engine (one scene per feature, README screenshots, the template smoke).

## Consequences

- Each repo releases, tests and documents only its own code; dropping the editor later means archiving a repo.
- A single `-p:Version` can no longer stamp a release: the editor and the engine it builds through the submodule get
  separate version properties.
- Installed editors read the engine repo's releases, so one last combined release (the bridge) points them at
  `mainframe-editor`. An editor that skips the bridge stops updating and needs a manual download.
- The editor's Download Forest/Neon fetches from the showcase repo's release tagged with the engine version.
- Engine work the editor needs now takes an engine PR and a submodule bump instead of one PR.
- Three CI setups and three release workflows to keep running; GitHub Actions minutes are split across them.

## Revisit when

- The engine ships `MainframeEngine.Export` and a test host as packages, which would let the editor consume packages
  instead of a submodule.
- The editor is phased out.
