---
summary: >-
  #304: point and spot lights (PointLight/SpotLight, OmniLight3D/SpotLight3D) no longer cast shadows by default, as
  Godot's shadow_enabled; directional lights still do. OmniLight3D and SpotLight3D are serialized version 2, and the v1
  migration writes CastsShadows back when a file omitted it, so existing scenes keep their shadows.
---

# 2026-12-20: Omni and spot lights cast no shadow by default

Branch `claude/omni-shadow-default-18b1fc`. Small fix, no plan. Issue #304 (game issue
Mainframe-Games/solarpunk-colonysim#31).

## Cause

`Light.CastsShadows` defaulted to true for every light type, so each new `OmniLight3D` silently cost a shadow cube map
(six passes a frame) and each `SpotLight3D` an atlas tile.

## What changed

- `Light` takes its `CastsShadows` default from the subclass: `DirectionalLight` true, `PointLight` and `SpotLight`
  false.
- `OmniLight3D` and `SpotLight3D` are `[SerializedVersion(2)]`; their v1 migration (`Light3D.KeepV1ShadowDefault`) adds
  `CastsShadows: true` when absent, the same pattern as `StandardMaterial3D` v1 → v2 (ADR 0255). Game types deriving
  from them carry their own version and get no migration (noted in `docs/design/lighting.md`).
- Lights built in code that relied on the old default now set `CastsShadows = true`: the Demo's torch, workshop lamp,
  door-latch indicator, fire light and shader lamp (Demo scenes regenerated: `v: 2` and `CastsShadows: true`, no
  visual change), the render-test host scenes (goldens unchanged), the Showcase fixture builder (fixture regenerated),
  `ShadowPlannerTests`/`LightSelectionTests` helpers and `ShadowSetupBenchmarks`.
- Tests: `LightShadowSettingsTests.DefaultsDependOnTheLightType` (per type, node and renderer light) and
  `VersionOneOmniAndSpotLightsKeepTheirShadows` (v1 without props, with other props, explicit false; v2).

## Why this way

Keeping old files' meaning through a type-version migration is the documented rule for a changed default
(`docs/design/scene-serialization.md#versioning`); a scene-format bump would touch every type. Clustered lights (#332,
ADR 0306) move lights with `CastsShadows = false` out of the lights UBO into clusters, so the new default also sends new
lamps down that cheaper path. After the rebase onto it, the UBO and selection tests (`LightEnvironmentTests`,
`LightSelectionTests`, `LightClusterTests`' casters, #334's `ShadowQualityCapTests`), `LightUboBenchmarks` and the clustered scene's `Shadowed` lamp set
`CastsShadows = true` explicitly, so they still exercise the UBO.

## State changes

- Lighting: `OmniLight3D`/`SpotLight3D` (and `PointLight`/`SpotLight`) default to `CastsShadows = false`; directional
  lights keep true. Old scenes keep their shadows through the v1 → v2 migration (#304).
