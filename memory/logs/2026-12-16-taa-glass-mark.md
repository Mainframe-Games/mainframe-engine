---
summary: >-
  After #292's temporal moments, glass edges smeared into the background while the Demo's camera orbited: blended
  surfaces write no depth or motion vectors, so the moments under them described the opaque surface behind. Blended
  meshes in the main pass now mark their presence in the scene alpha (BlendMode.AlphaMarked) and TAA keeps the moments
  out there. The shake the owner sees on the checker pillar is a different problem, left open as #293.
---

# 2026-12-16: TAA keeps the temporal moments out from under glass

Branch `fix/taa-blended-shake`. Small fix after #292, no plan.

## What changed

- `PipelineBuilder`: `BlendMode.AlphaMarked` (straight alpha; `a = dst · (1 − PresenceMark)` from a blend constant,
  `PresenceMark` = 1/64). Every pipeline now sets blend constant alpha to `1 − PresenceMark`; only this mode reads it.
- `MeshRenderer`: blended meshes in the main scene pass that are not water blend with `AlphaMarked`.
- `Taa.vk.frag.slang`: where the scene alpha marks the pixel, the moments are not used, and they are written with
  variance −64 so the next frame does not use them either. The −64 stays negative through the bilinear fetch at a
  coverage edge.
- Render test `TaaTests.AMovingPaneOfGlassLeavesNoTrail` (host scene `taa-ghost-glass`, `TaaGhostScene.Glass`). Without
  the mark it fails with 3690 trail pixels.

## Measured

- Demo orbit at 2560 × 1316: pixels more than 48 away from the frame without anti-aliasing, over frames 300–306.
  - Glass sphere: 3765 now, 3748 before #292, 8907 on main.
  - Glass banner: 4462 now, 4350 before #292, 6422 on main.
- Still camera, pixels changing by more than 20 between frames, at 240°, 150° and 20°: 3, 3 and 9. Main had 3, 1 and 1,
  and the resolve before #292 had 145, 91 and 7. The checkered top seen through the glass has lost #292's moments.

## Learned

- Water's reactive cut on glass (`AlphaReactive` for every blended mesh) fixed the smear. It also brought back the
  flicker of the checkered top seen through the glass: 33 pixels over 20 at 20°.
- Two other attempts made things worse:
  - **Tracking coverage in the moments** (variance + 16 per covered pixel), to keep the moments inside glass: the glass
    sphere got noisier in motion.
  - **A history cut on coverage changes:** without a speed gate, the jitter flips edge coverage under a still camera,
    and the still-camera edges flickered (593 pixels at 20°). Gated by speed, the cut left a dark speckled band at the
    sphere's edge while orbiting.
- The second difference of consecutive frames rewards smear: blur lowers it. Comparing with the frame rendered without
  anti-aliasing catches lag and ghosts.
- The owner's recording put the shake on the checker pillar's edge-on side face, not on the glass. Making the Demo's
  checker 256 × 256, linear, mipmapped and 16× anisotropic did not stop it.
- The model importer ignores glTF samplers. The texture's `.mfmeta` decides filtering.

## Still open

- #293: the pillar's side face and faint vertical streaks right of it shake under TAA in the live Demo. The cause is
  not found. Fixed-fps captures did not show it clearly.

## State changes

None.
