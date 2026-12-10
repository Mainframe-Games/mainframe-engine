---
summary: >-
  Issue #244: every documented `dotnet msbuild … -t:MainframeShaders` command gets `-restore` (MSB4057 on a package game
  with no obj/), and the template smoke runs the shader check on a tree that was never built.
---

# 2026-12-10: MainframeShaders needs -restore

Branch `fix/shaders-restore-docs`. Small fix, no plan. Issue #244 (from Mainframe-Games/solarpunk-colonysim#3).

## What changed

- `-restore` on every documented `-t:MainframeShaders` command, build and check forms: `MainframeEngine/PACKAGE.md`,
  `Templates/MainframeEngine.Templates/PACKAGE.md`, the template's `example.slang` comment (its `.mfspvlock` rebuilt for
  the new source hash; the SPIR-V is unchanged), the `build/MainframeGame.props` comment, `docs/design/shaders.md` and
  `docs/design/distribution-nuget.md` (which now says why).
- `build/template-smoke.sh`: before the first build, deletes the game's `obj/` and `bin/` and runs the documented check
  command, so CI's package smoke catches a missing restore. The later `MainframeShaders` calls use `-restore` too.

## Decisions

- Docs and a smoke step, no target change: a package game's target only exists after a restore, so nothing in the
  props can fix the command itself.

## Dead ends

- None.

## Verified

- Reproduced first: the new clean-tree step without `-restore` failed `just template-smoke-package` with MSB4057
  ("The target "MainframeShaders" does not exist in the project").
- With `-restore`: `just template-smoke-package` and `just template-smoke` pass (macOS).
- Gates: `just build`, the Release build, `just test`, `just format-check`, `just shaders-check`,
  `just workflow-check`, `just test-render` (253 passed).

## Not verified

- Linux and Windows: CI's template jobs run the new step on this PR.

## State changes

- None.

## Next

- None.
