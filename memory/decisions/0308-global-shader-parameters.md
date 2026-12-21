# ADR 0308 — Global shader parameters are a per-shader block in the material set

- **Date:** 2026-12-20
- **Status:** accepted
- **Docs:** docs/shaders/shaders.md (Global parameters), docs/rendering/materials-and-meshes.md (ShaderMaterial),
  memory/plans/2026-12-20-global-shader-parameters.md; issue #312 (solarpunk-colonysim#39)

## Context

#312: spatial surface shaders (ADR 0237) had no global parameters, Godot's `global uniform`. Sol City sets its night
amount on every window and lamp-head material. The issue asked for `RenderServer.SetGlobalShaderParameter(name, value)`
and one uniform buffer of named floats and colours bound to every spatial pass.

How the others do it:

- **Godot 4**: the project declares each global (name, type, default) in its settings. The server packs every value
  into one large buffer and gives each a slot. A `global uniform` compiles to a read at its slot, which works because
  Godot compiles its shaders at run time, when the slots are known.
- **Unreal**: a Material Parameter Collection asset (up to 1024 scalars and 1024 vectors) is one uniform buffer. A
  material referencing it bakes the collection's layout into its shader, so adding a parameter recompiles every material
  that uses the collection. `SetScalarParameterValue` writes the buffer.

Our SPIR-V is built ahead of time (mf-shaders) and committed. Set 0 has no free binding to spare: 11 is taken by the
clustered lights (#301), 12 by the clouds. The shadow casters' set 0 is the light matrix, not the frame.

## Decision

- **A shader declares the globals it reads** in `struct Globals` (scalars and vectors, `[color]`, literal defaults, as
  `Material`). `vertex()`/`fragment()` take `Globals g` in any position among their optional parameters. Canvas shaders
  reject it for now.
- **Each shader's `Globals` is its own std140 block**, reflected like `Material`. It sits in the material set at the
  binding after the textures (`1 + textures`): set 2, and set 1 in the casters. So every pass reads it, and set 0 gains
  no binding. The layout JSON carries `globals` only when the shader has them, so other shaders' layouts, entries and
  locks are unchanged.
- **Values live on `RenderServer`** (`GlobalShaderParameters`: name → up to four floats, plus a version). Setters cover
  `float`, `int`, `bool`, `Vector2/3/4` and `Color`, with `TryGet` and `Remove`. `MeshRenderer` keeps one device-local
  block per shader with globals and rewrites it from the values when the version changes. Every material set of that
  shader binds it. Setting a value that exists allocates nothing.

## Ruled out

- **One project-wide buffer with slots** (Godot, and the issue's wording). Slots in prebuilt SPIR-V need a project-wide
  layout fixed at build time (Unreal's rebuild-everything on a new parameter). The alternative is runtime slot lookup
  through specialization constants per field. Both cost more than a few bytes per shader, and need a binding in every
  pass's set 0.
- **Fields appended to the frame UBO** (set 0 binding 0). This adds no binding, but the shadow casters do not bind the
  frame, so displacement by a global would differ between the shadow and the surface.
- **Boxed `object` values** reusing `Shader.WriteUniformBlock`'s dictionary. A game moving a value every frame would
  allocate.

## Consequences

- A name means one value for every shader. Each shader's default applies until the value is set, so two shaders can
  disagree on an unset global's default.
- A value change costs one small upload per shader with globals that frame. Nothing is uploaded otherwise.
- Global textures, globals in canvas shaders and a project-level list of globals (Godot's) are not done. Each would
  extend the same block or set.
