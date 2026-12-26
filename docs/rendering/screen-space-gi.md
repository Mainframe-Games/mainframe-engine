# Screen-space global illumination

**Decision:** [ADR 0444](../../memory/decisions/0444-light-from-what-is-on-screen.md) · **Related:**
[Post-processing](post-processing.md) (the prepass and the stages), [Screen-space reflections](screen-space-reflections.md)
(whose colour history it reads), [Lighting → Light probes](lighting.md#light-probes)

A sunlit red wall colours the floor in front of it. Screen-space global illumination (SSGI) adds that light from the
surfaces that are on screen, so it follows moving things, lamps and anything built at run time, with nothing to bake.
It adds to the sky's and the probes' light and does not replace them: a wall outside the picture lights nothing here.

```csharp
environment.PostProcess = new PostProcessProfile { SsgiEnabled = true };
```

| `PostProcessProfile` | Default | What it does |
|---|---|---|
| `SsgiEnabled` | false | Turns it on for the world, and with it the depth prepass and the colour history |
| `SsgiIntensity` | 1 | Multiplies the light. 1 is the physical value; much more can feed back, because last frame's picture holds this light too |
| `SsgiRadius` | 4 | How far light is gathered from, in metres. On screen at most a third of the image height |
| `SsgiThickness` | 0.3 | How thick a surface on screen is taken to be, in metres. Thinner lets more light and shade pass behind things |

A profile saves them only when they differ from the defaults, and they never turn the post tonemap pass on.

## How it works

`SsgiEffect` is the last effect of the `AfterPrepass` stage, before the lit scene pass:

1. **Gather** (`Post/Ssgi`, half resolution). Each texel takes 2 slices through the view vector and marches 8 samples
   each way, closer together near the texel. The half circle around the surface is a mask of 32 sectors
   ([Therrien, Levesque and Gilet 2023](https://arxiv.org/abs/2301.11376)): a sample covers the sectors between its front
   and its back, and its light counts in those no nearer sample covered. So a twig hides what is behind it and not the
   whole horizon. A sample whose surface faces away gives nothing.
2. **Blur** (`Post/SsgiDenoise`, twice). 4 × 4 depth-aware taps, first neighbours, then 4 texels apart.
3. **Upsample** (`Post/SsgiUpsample`) to full resolution.

The light is last frame's lit colour, the history that screen-space reflections keep
([layer 0 of their chain](screen-space-reflections.md)), read where each sample was last frame. It holds the light this
effect added then, so light bounces on over a few frames. The first frame and the first after a resize have no history:
the effect leaves them as they are.

## How the shaders read it

The image at set 0 binding 5 (`ssaoTexture`) is an array. Layer 0 is the
[screen-space occlusion](post-processing.md#ambient-occlusion-binding). With SSGI on the effect binds a two-layer image of its
own: layer 0 a copy of what SSAO and the contact shadows wrote, layer 1 the light (rgb) and the view depth it belongs to
(a). `screenLight(worldPos)` returns it, 0 where the prepass drew another surface, and `lights.slang` adds
`screenLight × albedo` for every lit surface. No shader needs one more image: the terrain splat already uses 16.

`multiBounceAo`, the fit that gives bright surfaces back some of the light that occlusion takes, is off while SSGI is on:
that light is now measured.

`frame.ambientOcclusion.w` is the intensity, 0 when off.

## Cost and limits

- Memory: two half-resolution images, a full-resolution image of two layers and the reflections' chain, all
  `R16G16B16A16_SFLOAT`. `RenderServer.SsgiGpuMilliseconds` has the GPU time.
- What is off screen, or behind something, gives no light ([voxel GI](voxel-gi.md) has that). Turning the camera makes such light come and go at the edges.
- Normals come from depth, so normal maps do not bend this light.
- Moving things are looked up where they were by the camera's motion only.

## Tests

`SsgiTests` (`ssgi`): the floor beside a red and a green wall takes their colours (golden) and is neutral without it;
it shares its image with SSAO and contact shadows; it turns on and off while running; 0 B per frame.
