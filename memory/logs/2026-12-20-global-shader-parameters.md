---
summary: >-
  #312: global shader parameters for spatial surface shaders. `struct Globals` in the shader, `Globals g` in
  vertex()/fragment(), values set by name with RenderServer.SetGlobalShaderParameter. Each shader gets its own std140
  block at the binding after its textures in the material set, so every pass reads it and set 0 gains no binding
  (ADR 0308).
---

# 2026-12-20: global shader parameters (#312)

Branch `feature/global-shader-parameters`. Plan: `memory/plans/2026-12-20-global-shader-parameters.md` (pre-approved:
the owner was away and asked for the open issues to be fixed and merged without review). Decision: ADR 0308.

## What changed

- **Shader side**: `SurfaceShaderSource` reads `struct Globals`, its literal defaults and where `Globals` sits among each
  entry's optional parameters (`EntryParameters.GlobalsPosition`). Canvas shaders reject it. The probe declares the
  block at set 3; `SlangReflection` reads it into `SurfaceShaderLayout.Globals` (scalars and vectors only). The entries
  declare `ConstantBuffer<Globals> mf_globals` at `GlobalsBinding` (1 + textures) of the material set and pass it to the
  user functions. A shader without `Globals` generates the same layout and entries as before, so no existing lock went
  stale.
- **Runtime**: `GlobalShaderParameters` (name → `Vector4`, version). `RenderServer.SetGlobalShaderParameter` overloads,
  plus `TryGetGlobalShaderParameter` and `RemoveGlobalShaderParameter`. `MeshRenderer.Spatial` adds the binding to the
  shader's set layout and keeps one device-local block per shader, rewritten when the version moves.
  `MaterialDescriptorAllocator` takes a uniform-buffer count. `ShaderValues.Store`/`IsInteger` are shared.
- **Tests**: `SurfaceShaderTests` (parse, positions, errors, reflection from the new `globals` fixture, entries in every
  pass, layout round trip, block writing, 0 B set + write). Render tests `SpatialShaderGlobalsTests`: `spatial-globals`
  and `-taa` (white at rest, then red and lifted in the colour pass, the prepass, the casters with their shadows moving
  up the wall, and the ID pass's picks), and `spatial-globals-alloc` (a global set every frame, 0 B).
  Two new test shaders: `spatial_globals.slang` (globals only) and `spatial_globals_textured.slang`.
- Docs: `shaders.md` (contract, Global parameters, Not yet), `materials-and-meshes.md`, README, landing.

## Why there

Godot packs all globals into one buffer with slots resolved at its run-time shader compile. Unreal's Material Parameter
Collections bake one layout into every material that uses them. With prebuilt SPIR-V and set 0 full (11 is #301's,
12 the clouds'), a per-shader block in the material set reaches the casters too, which do not bind the frame. It costs
a few bytes per shader and one upload per change (ADR 0308's Ruled out).

## State changes

- `docs/milestones.md`: none (no milestone row).
- `memory/context/current-state.md`: spatial surface shaders have global shader parameters (`struct Globals`,
  `RenderServer.SetGlobalShaderParameter`, ADR 0308, #312).
