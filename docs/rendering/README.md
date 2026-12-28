# Rendering

The renderer is Vulkan 1.4, and a 1.2 driver is enough (through MoltenVK on macOS). Scenes are lit with physically based materials in a forward
pass into an HDR target, then post-processed and tonemapped. Lights are components and the sky is a resource of the world, shadows come from cascades,
an atlas and cube maps, and many small lights are binned into clusters. Around that sit the features a 3D game
expects: particles, reflections, clouds, level of detail, decals and texture streaming.

## Pages

| Page | What it covers |
|---|---|
| [Vulkan renderer](vulkan-renderer.md) | The device, swapchain, frame, passes and shared GPU services |
| [GPU resources](gpu-resources.md) | Memory allocation, buffers, images, uploads and deferred deletion |
| [Materials and meshes](materials-and-meshes.md) | Meshes, `StandardMaterial3D`, textures, batching and model import |
| [Render world](render-world.md) | What the renderer keeps of every mesh instance, and how changes of entities get there |
| [GPU scene](gpu-scene.md) | The GPU culls the main view and its shadow passes (`RenderServer.GpuCulling`, off by default), and leaves out what is behind something (`OcclusionCulling`) |
| [Pipelined frame](pipelined-frame.md) | A frame recorded on a thread of its own beside the next update (`rendering.pipelinedFrames`, off by default) |
| [Render origin](render-origin.md) | What GPU positions are relative to, so that worlds can be any size |
| [Lighting](lighting.md) | Directional, point and spot lights, light clusters, light probes, fog and the day and night cycle |
| [Lights, decals and probes of entities](lights-of-entities.md) | The same as components of the ECS world |
| [Camera and environment of entities](camera-and-environment-of-entities.md) | The camera as a component, the environment as a resource |
| [Shadow system](shadow-system.md) | Cascades, the shadow atlas and point-light cube shadows |
| [Sky](sky.md) | The procedural and physical sky, panoramas and image-based lighting |
| [Clouds](clouds.md) | Volumetric clouds and cloud shadows |
| [Colour pipeline](color-pipeline.md) | sRGB and linear colour, HDR, exposure and tonemapping |
| [Post-processing](post-processing.md) | The effect stack: depth prepass, ambient occlusion, TAA, glow, light shafts and FXAA |
| [Reflection probes](reflection-probes.md) | Captured cube maps for local reflections |
| [Screen-space reflections](screen-space-reflections.md) | Hi-Z traced reflections for water and opaque surfaces |
| [Screen-space global illumination](screen-space-gi.md) | Light that surfaces on screen give each other |
| [Voxel global illumination](voxel-gi.md) | Bounced light and shade worked out while the game runs, with nothing to bake |
| [Rendering features](rendering-features.md) | Mesh levels of detail, visibility-range fade, decals and HDR sky panoramas |
| [Texture streaming](texture-streaming.md) | Loading texture detail on demand under a memory budget |
| [Particles](particles-3d.md) | CPU and GPU particles in 2D and 3D |
| [Gizmos](gizmos.md) | Anti-aliased lines, solids and icons for tools |
| [Scene grid](scene-grid.md) | The infinite reference grid |

## Planned

Proposals for work that is not built yet, or that records how a shipped feature was designed.

- [GPU-driven rendering](../proposals/gpu-driven-rendering.md): GPU instances, culling and occlusion
- [Rendering backend abstraction](../proposals/rendering-backend-abstraction.md): D3D12 and WebGPU beside Vulkan
- [Speed and image quality](../proposals/speed-and-image-quality.md): renderer architecture and photoreal lighting
- [Reflection probes](../proposals/reflection-probes.md): the proposal behind probes that follow the time of day
- [Texture streaming](../proposals/texture-streaming.md): the proposal behind streaming and its later phases
- [DLSS upscaling for RTX cards](../proposals/dlss.md): built under Linux; Windows and DLSS 5 are still to come
- [TAA resolve in compute](../proposals/taa-compute-resolve.md): tried, measured and dropped

## Related

- [Shaders](../shaders/README.md): writing shaders and compute kernels
- [Terrain and worlds](../worlds/README.md): terrain, water and trees
- [2D canvas](../2d/canvas.md): how 2D draws
- [World-space UI](../ui/world-space-ui.md): text and panels in the 3D scene
