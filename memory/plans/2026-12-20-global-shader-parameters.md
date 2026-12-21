# Plan: global shader parameters (#312)

**Status:** done
**Docs:** [Shaders → Global parameters](../../docs/shaders/shaders.md#global-parameters),
[ADR 0308](../decisions/0308-global-shader-parameters.md)
**Started:** 2026-12-20

Issue: [#312](https://github.com/Mainframe-Games/mainframe-engine/issues/312) (Sol City's night amount for windows and
lamp heads, solarpunk-colonysim#39). Medium work; the owner pre-approved the plan (away, auto-merge run).

## Approach

- **Shader side** (`SurfaceShaderSource`, `SlangReflection`, `SurfaceShaderCompiler`): an optional `struct Globals`,
  scalars and vectors only, `[color]` and literal defaults as in `Material`. `vertex()`/`fragment()` take `Globals g` in
  any position. The probe declares it at set 3 for reflection; the entries declare
  `ConstantBuffer<Globals> mf_globals` at binding `1 + textures` of the material set (set 2; set 1 in the casters).
  Canvas shaders reject `Globals` with an error. Shaders without `Globals` generate exactly what they did (no lock churn).
- **Layout** (`SurfaceShaderLayout`, `SpatialShaderProgram`): `Globals` + `GlobalBlockSize`, written to the layout JSON
  only when present.
- **Runtime**: `GlobalShaderParameters` (name → `Vector4`, a version), `RenderServer.SetGlobalShaderParameter(name,
  float|int|bool|Vector2|Vector3|Vector4|Color)`, `TryGetGlobalShaderParameter`, `RemoveGlobalShaderParameter`.
  `MeshRenderer` keeps one device-local buffer per spatial shader with globals, rewrites it when the version moves, and
  every material set of that shader binds it. 0 B per frame, also when a game sets a value every frame.

## Steps

1. Source/reflection/compiler/layout changes + unit tests (`SurfaceShaderTests`: parse, layout round trip, generated
   entries, canvas error, block writing). Verify: `just test`.
2. Runtime store, `RenderServer` API, `MeshRenderer` binding. Verify: `just build`.
3. Render test `spatial-globals` (`spatial_globals.slang`, two shaders: one with `Material` + a texture, one with
   `Globals` only): defaults, then a tint and a vertex lift set through the API (colour, pick, shadow); an alloc variant
   that sets a global every frame. Verify: `just test-render-filter SpatialShader`, `…SpatialGlobals`.
4. Docs: `docs/shaders/shaders.md` (contract, a Global parameters section, Not yet), materials-and-meshes pointer,
   README + landing, log with State changes, ADR 0308.
5. Gates: `just build`, Release build, `just test`, `just format-check`, `just shaders-check`.

## Done when

- A spatial shader with `struct Globals` builds and reads values set with `RenderServer.SetGlobalShaderParameter` in all
  five passes (render test green, validation clean, 0 B with a value set every frame).
- Existing surface shaders' locks stay current (`just shaders-check` without rebuilding them).
- `docs/shaders/shaders.md` documents it; ADR 0308 records the per-shader block.
