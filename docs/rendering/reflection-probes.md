# Reflection probes

`ReflectionProbe3D` (ADR 0307, issue #308): a local reflection source between screen-space reflections and the sky.
The scene around the probe is captured into a cube, prefiltered like the sky's radiance, and PBR surfaces, glass and
water inside the probe's box reflect it instead of the sky wherever SSR misses: off screen, behind the camera, at
grazing angles. The capture is made at run time and again on demand, so a probe follows the day. Proposal:
[future/reflection-probes.md](../proposals/reflection-probes.md).

## Using it

```csharp
var probe = new ReflectionProbe3D
{
    Position = new Vector3(0f, 4f, 0f),   // the capture position, and the box's centre
    Extents = new Vector3(12f, 6f, 20f),  // half the box (m)
    BoxProjection = true,                 // a street or a room whose walls are the box
    BlendDistance = 1f,                   // fades to the sky over the last metre inside the box
    UpdateMode = ReflectionProbeUpdateMode.SunStep, // re-captures when the DayNightCycle steps its sun
};
scene.AddChild(probe);
probe.Update(); // re-capture now (a lit window, a moved prop)
```

| Member | Default | |
|---|---|---|
| `Extents` | (10, 10, 10) | Half the box, centred on the node. The box is axis-aligned: rotation and scale are ignored, as for `LightProbeVolume` |
| `BoxProjection` | false | Lagarde's box projection: the reflection vector is intersected with the box and looked up from the capture position (Godot's default is off too) |
| `BlendDistance` | 1 | Metres inside the box edge over which the probe fades to the sky's reflection (0: a hard edge) |
| `Intensity` | 1 | Multiplies the captured light |
| `UpdateMode` | `Once` | `Once`: on entering the tree and on `Update()`. `SunStep`: also whenever the cycle's `SunSteps` changes |
| `DayNightCycle` | "" | `SunStep`: the cycle to follow (empty: the first in the scene, as the light probes' relight) |
| `Update()` | | Queues a capture; one in progress finishes first |
| `CaptureCount`, `CapturePending` | | Diagnostics and tests |

A world binds up to `MaxReflectionProbes` (8, `limits.json`) probes, the first that entered; more log a warning once.
A point inside several boxes uses the smallest (Unreal's and Godot's order); one probe per point, blended over the sky.

## How it works

**Binding (ADR 0307).** Set 0's mesh fragment stage is at 16 of 16 images ([Rendering features → Binding
budget](rendering-features.md#binding-budget)), so the probes take no new binding: binding 2, the sky's radiance, is a
`SamplerCubeArray` (`radianceMap` in `include/environment.slang`). Cube 0 is the sky; cubes 1..N are probes. A world
without probes binds a one-cube array view of the sky's own radiance (`SkyRadiance`'s default view) or of the black
fallback (`FrameContext.FallbackRadianceDescriptor`), so its image is unchanged. A world with captured probes binds its
`ReflectionProbeAtlas` (`Rendering/Sky/`) through an `EnvironmentMaps` whose irradiance is still the sky's.

**The atlas.** One `R16G16B16A16_SFLOAT` cube-array image of the sky radiance's size (`Sky.RadianceSize`, 128 by default;
probes in a world without sky lighting use 128) and `SkyRadiance.RadianceMips` mips, so the roughness → mip mapping
(`kRadianceMaxMip`) is shared. It holds 1 + `Capacity` cubes, `Capacity` a power of two up to the limit; more probes,
or a new sky size, recreate it and every probe captures again. After each sky bake (`SkyRadiance.BakeCount`) cube 0 is
copied from the sky (`vkCmdCopyImage`, six mips). The whole image is cleared once at creation, so every layer the view
covers is in `SHADER_READ_ONLY_OPTIMAL`.

**The capture** (`RenderServer.ReflectionProbes.cs`). In `RenderOffscreen`, after the sky lighting the render server
updates each world's atlas (slots, the sky copy, `ReflectionProbe3D.PollSunStep`, the packed rows); after the
sub-viewports it draws **one face a frame** per world in the next free frame view (`FrameContext.MaxViews`): the world
as a sub-viewport draws it (sky, meshes, visuals, refracting water, particles, labels) into a `SceneColorFormat` target
of the atlas's size, with exposure 1, no post-processing, no shadows (the main view's cascades fit its camera) and no
reflection probes (binding 2 is the sky's: no feedback). The capture camera is mirror-free
(`ReflectionProbeAtlas.CaptureView`: the sky capture's `FaceView` with x negated, a rotation), so the scene pipelines'
back-face culling holds; the face is then blitted into a capture cube with x flipped, which is where the cube face's
handedness comes in. After the sixth face the capture cube gets its mip chain (blits) and the sky's GGX prefilter
(`Sky/SkyPrefilter.vk.frag`, `SkyRadiance.BakePush`) writes the probe's cube, all six mips. The old capture shows until
then; a capture takes six frames.

**The data.** `FrameData` (1248 bytes) ends with `reflectionProbeInfo` (x = probes, y = the mask of box-projected ones)
and three rows per probe (`ReflectionProbeRows`): box min and cube index, box max and blend distance, capture position
and intensity. `ReflectionProbePacking.Pack` sorts the captured, visible probes by box volume (insertion sort, no
allocation) once per frame per world; `FrameContext.WriteCamera` copies them into every view of the world.

**The shaders.** `reflectionProbe(worldPos, R, roughness)` (`environment.slang`) walks the rows and returns the first
probe whose box holds the point: its capture around `R` (box-projected when its bit is set) × intensity in rgb, and
its weight in a (1 inside, 0 at the edge, linear over `BlendDistance`). `shadeLightsPbr` (`lights.slang`) and
`waterSkyReflection` (`water.slang`) blend it over the sky's reflection, after the light probes' specular occlusion
(the capture already holds its own occlusion), and SSR still goes on top. Blinn-Phong surfaces do not use it.

## Cost

A capture face is a scene render at the probe size (128² by default) without post or shadows, plus a blit; the sixth
face adds the mip chain and 36 prefilter passes (128 GGX samples a texel), as one sky bake. A probe updated every frame
(`Update()` each frame) keeps one face a frame going. Shading adds a loop over at most eight rows and one cube sample.
Every per-frame path allocates nothing (`ReflectionProbeTests.CapturingEveryFrameAllocatesNothing`).

## Tests

- Unit (`Tests/MainframeEngine.Tests/Lighting/ReflectionProbeTests.cs`): registration and `Update()`, `SunStep` polling,
  packing order, mask and clamps, the atlas capacity, the capture views (rotations mirroring the sky faces in x), the
  `FrameData` size.
- Render (`ReflectionProbeTests`, scene `reflection-probe`): a mirror sphere between a red and a green wall reflects red
  on its right and green on its left (pixel checks and a golden), the sky without a probe (`--count 1`), blue after
  the red wall turns blue and `Update()` (`--count 2`, golden), and 0 B per frame re-capturing every frame (`--count 3`).

## Limits

- One probe per point, no probe-to-probe blending; boxes are world-aligned.
- No shadows in the capture: lights light it unshadowed, so a capture under a roof shows the sun's light inside.
- The capture includes the sky's sun disk; the sky's own radiance leaves it out.
- Captures are not saved: a scene's probes capture on load (six frames each, one probe at a time).
- Moving a probe keeps its capture (and capture position) until the next `Update()`.
- Game surface shaders compiled against the old `environment.slang` (`.slang` + committed SPIR-V) must be rebuilt
  (`just canvas-shaders` in the game repo): binding 2's type changed.

## Changes from the proposal

None in the design. The render test checks orientation with pixel probes as well as goldens.
