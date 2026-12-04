---
summary: >-
  Reversed-Z depth for every main view, always on (ADR 0288): distant layered surfaces stop z-fighting. Also TAA in the
  Demo.
---

# 2026-12-05: Reversed-Z depth

Branch `feature/reversed-z`. Plan: [Reversed-Z depth for every main view](../plans/2026-12-05-reversed-z.md).

## What changed

- Main views write reversed depth: near plane 1, far plane 0, cleared to 0, tested `Greater`. With D32 float depth the
  error grows with distance instead of its square (about 0.1 mm instead of 20 cm at 1 km with a 0.3 m near plane).
- `DepthConvention` (C#) and `include/depth.slang` hold the convention; every main-view clear, compare op, depth bias,
  sky test, nearest-depth pick and linearisation goes through them. Shadow maps keep standard depth.
- `PerspectiveCamera` and `OrthographicCamera` return reversed projections; `FrameData.ClipPlanes`, `Frustum` and
  `ShadowMath.SliceSphere` follow. Conservative-depth shaders write `SV_DepthGreaterEqual`.
- `mainframe.math` gains `DEPTH_NEAR`, `DEPTH_FAR` and `linearDepth(depth, projection)` for surface shaders.
- New render test `depth-precision` (`DepthPrecisionTests.ReversedDepthResolvesDistantLayers`).
- The Demo turns on TAA (it had no anti-aliasing; the editor viewport follows the project setting).

## Decisions

- [ADR 0288](../decisions/0288-reversed-z.md): reversed-Z always, no opt-out; supersedes ADR 0004 item 3.
- Orthographic (2D) cameras go reversed too, so there is one convention.
- Demo anti-aliasing is TAA, like Forest and Neon; its 2D scenes render pixel-identical with it.

## Dead ends

- A 2 m gap as the render test's control still z-fought at 1.5 km with near 0.05 (about 9 m of error); the control
  uses 30 m.

## Verified

- `DepthPrecisionTests` failed on standard depth (7920 of 7920 panel pixels showed the wall) and passes after, on
  MoltenVK and lavapipe.
- `just test`: 3791 + 1796 + 464 passed. `just test-render`: 253 of 253 on MoltenVK. Lavapipe: 251 of 253 before the
  golden updates, then the affected tests 7 of 7.
- Four goldens changed, all one z-tie: a grid coplanar with a floor at y = 0 now shows on it (owner inspected).
- solarpunk-colonysim's crowd, still mid view: pixels changing between near 0.3 and near 3 went from 9.66 % to 1.23 %;
  windows and kerbs stable, the rest a shadow cascade split.
- `just qa-editor` and `just demo-screenshots` match `main` apart from motion and timing.
- Release `-warnaserror`, `format-check`, `shaders-check`, `check.sh`.

## Not verified

- Android and other D24/D16 fallback devices (no gain expected there, nothing should change).
- The full lavapipe suite after the golden updates (only the affected tests re-ran).
- Games outside this repo with surface shaders reading `fragCoord.z` raw: their depth is now reversed.

## State changes

None.

## Next

- GPU-driven rendering phase 4's depth pyramid can use max instead of min.
- `Tests/QA/editor-walkthrough.qa`: the update dialog from step 187 still covers the viewport at the box select, so
  two `gizmo-drag` steps fail (also on `main`).
