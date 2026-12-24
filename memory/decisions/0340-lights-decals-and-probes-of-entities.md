# ADR 0340 — Lights, decals and probes of entities are gathered into what the renderer already reads

- **Date:** 2026-12-23
- **Status:** accepted
- **Docs:** docs/rendering/lights-of-entities.md, docs/proposals/ecs-migration.md

## Context

Issue #371 wants lights, decals and probes as components, with no golden changed. The renderer takes lights from a `LightEnvironment` of `Light` objects, which the
selection of the nearest, the shadow planner and its caches know by reference. Decals and probes it reads from the nodes.

## Decision

- **A light component writes a `Light` object once a frame**, from `EntitySlots<T>`. Nothing past `LightEnvironment` knows whether a light is a node's.
- **A decal is a row**: its box, bounds and colour are worked out once a frame, and each view picks from the nodes and the rows. Textures and fades are in a
  `DecalSettings` resource, so the atlas is checked for each settings, not for each decal.
- **The renderer reads probes through an interface** (`IReflectionProbe`, `ILightProbes`) that the nodes and the entities implement.
- **`LightProbes` only draws.** Baking and relighting read the scene and stay with the node until the scene is entities.
- **Names** differ from the renderer's `SpotLight` and `DirectionalLight` classes, since games use both namespaces: `SpotLightSource`, `DecalProjector`.
- **`RENDER_ENTITIES=1`** turns the nodes of any render test into entities, as `RENDER_ORIGIN` forces an origin. The nodes' goldens then test the entities. (Gone since ADR 0406: the scenes are entities.)

## Alternatives

- **Lights as rows as well.** The selection and the shadow caches keep state per light over frames, which is a rewrite of code that is not slow: at most
  2,048 lights are clustered. It can follow when the nodes go.
- **All of a decal in the component.** Four texture handles and nine numbers for each bullet hole.

## Consequences

- They are in the world of the tree's root only, not in the worlds of sub-viewports.
- Taking away a light looks for it in a list, so thousands taken away in one frame cost milliseconds.
