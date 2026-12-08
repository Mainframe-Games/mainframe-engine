---
summary: >-
  The README's Forest and Neon sections shrink to a two-image table and a line on what the showcase is for; the
  full text moves to the showcase repo's README.
---

# 2026-12-08: README showcase summary

Branch `feature/readme-showcase-summary`. No plan (README only).

## What changed

- `README.md`: "The Forest" and "Neon" become one "The Forest and Neon" section: why the showcase exists, a link to
  mainframe-engine-showcase, and a table with one shot and one line per game. The in-depth text and the twelve shots
  move to the showcase repo's README (its own PR).

## Decisions

- The other ten `docs/images/{forest,neon}/readme-*.jpg` stay: the docs site's landing page
  (`docs-site/src/components/landing/games.ts`) uses them.

## Dead ends

- None.

## Verified

- `check.sh`. No code changed, so the build, test and render gates were not run.

## Not verified

- The README as GitHub renders it; the `#forest`/`#neon` anchors only resolve once the showcase README merges.

## State changes

- None.

## Next

- None.
