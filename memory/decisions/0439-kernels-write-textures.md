# ADR 0439 — A kernel can write a texture that a surface shader reads

- **Date:** 2026-12-26
- **Status:** accepted
- **Docs:** docs/shaders/compute.md#textures

## Context

Kernels bound storage buffers only, and a game's surface shader reads only textures and parameters. So a game could simulate water, heat or snow on the GPU, but could not draw it. The simulated
beach (issue #668, docs/proposals/beach-simulation-demo.md) needs this, by the owner's exception to ADR 0290.

## Decision

- **`ComputeTexture`** is bound to a pass like a buffer and given to a material as an ordinary `Texture2D`. The scheduler moves its layout and places the barriers; the game sees neither.
- **One format, `RGBA16F`,** which every Vulkan device can write and filter. The kernel declares it (`[[vk::image_format("rgba16f")]]`), because a storage image without a format needs a device feature.
- **It is cleared to 0 when it is made,** so a frame drawn before the first write does not show memory.
- **Only kernels that write textures have the new version of the layout file.** The others keep their bytes and locks, so no game has to rebuild its shaders.

## Ruled out

- **Buffers in surface shaders:** no filtering between cells, a second kind of parameter for materials, and every pipeline's layout would change.
- **Sampled textures in kernels:** nothing needs them yet.

## Consequences

- A mesh displaced by a texture is still culled by its own flat bounds.
- `ComputeBinding.Buffer` may be null, when the binding is a texture.
