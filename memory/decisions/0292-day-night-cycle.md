# ADR 0292 — Day/night cycle: physics first, a sun and a moon as child lights, stepped for the shadow cache

- **Date:** 2026-12-05
- **Status:** accepted
- **Docs:** docs/rendering/lighting.md#daynight-cycle, docs/rendering/sky.md#night, docs/rendering/sky.md#parameters

## Context

The engine had no time of day. A scene's sun was a `DirectionalLight3D` with an authored colour, the physical sky
(ADR 0154) took that light's colour × energy as its sun and rendered nothing once the sun was down, and ambient light,
fog colour and shadows had no idea what hour it was. solarpunk-colonysim's Crowd city, the engine's test bed, asked for
a sun that moves and changes colour, a sky that matches it, real shadows, sky ambient, haze with distance and a
readable blue night with a moon, measured in its benchmark rather than guessed.

Four facts of the engine shaped the design:

- The physical sky takes its sun from the world's first directional light, and its shader already applies the
  atmosphere's transmittance. Tinting the light by the transmittance would attenuate the sky twice.
- Directional lights are kept in registration order; hiding a light unregisters it and showing it appends it. Hiding
  the sun at night would make the moon the first light, and so the sky's sun.
- Only the first shadowed directional light gets cascades.
- `ShadowCacheMode.Staggered` re-renders every cascade whenever the light direction differs at all (an exact compare),
  and the sky's lighting capture re-bakes whenever the sky changes.

## Decision

1. **Physics first.** The sun follows a standard solar path (`SolarPosition`: latitude, day of year, hour angle). Its
   colour is the atmosphere's transmittance towards it (`PhysicalSkySettings.SunTransmittance`, public; the
   `AtmosphereModel` stays internal), normalized by its largest channel, and its energy `SunIlluminance` × that channel.
   Sky, ambient and fog follow the physical sky. There are a few art controls only (`MoonEnergy`, `MoonColor`,
   `NightAmbientFloor`, the sky's night glow and stars), no per-hour colour curves.
2. **The sky keeps top-of-atmosphere sunlight.** `DirectionalLight3D.SkyIlluminance` (null by default: colour × energy
   as before) replaces the light's colour × energy as the sky's sun. The cycle sets it to the untinted sunlight, so the
   sky attenuates once.
3. **One node, two child lights.** `DayNightCycle` owns `Sun` and `Moon` (`DirectionalLight3D`s) created in that order
   and never hidden, so the sun is the first directional light all day and night (as long as no other directional light is registered first; the cycle warns when one is) and the sky renders real twilight as it
   sinks. The moon is the sun's position 12 h later (a full moon every night), stylized brighter and bluer than a real
   one, fading in below −2° of sun and over its own first 5°.
4. **One shadow caster at a time.** The cycle sets `CastsShadows` on the sun above −4° of elevation and on the moon below.
   The shadow planner then hands the cascades over with no engine change; at −4° both lights are faint.
5. **Stepping.** Lights, sky inputs and ambient change only when the sun has moved `SunStepDegrees` (0.25°) since the
   last step. Between steps directions are exactly equal, so `Staggered` shadow caching, the sky-view LUT and the
   lighting capture all stay valid; at a 24-minute day a step comes about once a second and re-renders every cascade in
   that frame. Changing an input to a different value forces a step; setting the same value does nothing.
6. **A night on the physical sky.** A uniform night glow (in the lighting capture, so ambient turns blue), a hashed star
   field and a moon disc (both out of the capture), all off by default, driven by the cycle through `NightFactor`,
   `MoonDirection`, `MoonColor` and `StarsRotation`. The owner's look (2026-12-05): night is clearly dark with a lit
   moon, not a blue day; the glow stays low and exposure must not lift night to day level.
7. **Fog follows the sky.** `WorldEnvironment.FogAerialPerspective` blends the fog colour towards the sky just above the
   horizon in the view direction, from the baked radiance cube's sharp mip, and the sky pass fogs towards the same
   colour, so far geometry meets the horizon without a seam. It needs a sky, reflections not `Disabled` and the
   radiance baked; otherwise the fog keeps its authored colour.

## Ruled out

- **Hand-authored per-hour curves** (sun colour, ambient, fog, sky over 24 h). Full art control, but realism depends on
  tuning and every scene needs its own curves. Optional tints on top of the physical result can be added later without
  changing this API.
- **A CPU in-scattering model for the fog colour.** The sky's colours exist only in the GPU's LUTs; duplicating them on
  the CPU (or reading them back) costs more than sampling the radiance cube the lit shaders already bind.
- **Hiding the sun at night, or one light that becomes the moon.** Hiding reorders the light list; one light would make
  the sky's sun jump to the moon's direction and colour.
- **Moving the light every frame.** Every cascade and the far shadow would re-render every frame and the capture would
  re-bake every few frames, for a sun that moves a fraction of a degree per second.
- **Re-baking light probes as the sun moves.** A probe volume is baked for one sun direction (ADR 0170) and takes seconds;
  the Crowd does not use probes. Scenes with a cycle should not use them. Superseded for probes by ADR 0300: a
  relightable bake's bounce follows the cycle without a re-bake.

## Consequences

- Sunrise and sunset light is warm in every scene with a physical sky and a cycle, with no tuning; the `day-night` render
  test checks that the lit ground's R/B at sunset is over 1.5 × noon's.
- The cycle's cost is per step, not per frame: a still clock costs nothing, a fast clock (a day in seconds) steps every
  frame and re-renders the sky and the cascades each time (the honest worst case a benchmark segment measures).
- Night brightness is an art choice (`NightSkyEnergy`, `MoonEnergy`, `NightAmbientFloor`, the exposure), not physics;
  realism holds in direction, shadows and the sun's colour.
- `WorldEnvironment.AmbientEnergy` belongs to the cycle while one runs: it scales the value it found when ready.

## Revisit when

- A game needs seasons, a phased or textured moon, or a moon on its own orbit.
- The step spike shows in a benchmark (measured: about +3 ms GPU per step, mostly the sky LUT/IBL re-bake in GPU
  other, about +0.5 ms the shadow cascades): make the sky re-bake cheaper or spread it (and the cascades) over
  frames (its own decision, with numbers).
- A game needs per-hour art control on top of the physical result (approach 3: tints over this API).
