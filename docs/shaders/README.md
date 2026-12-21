# Shaders

Shaders are written in [Slang](https://shader-slang.org/) and compiled to SPIR-V when the game builds. A game writes
a surface shader: a `.slang` file that imports `mainframe.spatial` or `mainframe.canvas` and fills in the material,
and the engine generates every pass it needs from it. Games can also run their own compute kernels each frame and
draw instances that those kernels write.

## Pages

| Page | What it covers |
|---|---|
| [Shaders](shaders.md) | The build pipeline, the rules for writing shaders, surface shaders, `ShaderMaterial` and global parameters |
| [Compute](compute.md) | Compute kernels from game code: buffers, passes, readback and GPU instance sources |

## Planned

Proposals for work that is not built yet, or that records how a shipped feature was designed.

- [GPU-driven rendering](../proposals/gpu-driven-rendering.md): the plan that public compute is the first part of

## Related

- [Materials and meshes](../rendering/materials-and-meshes.md): the built-in materials
