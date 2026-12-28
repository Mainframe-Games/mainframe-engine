# ADR 0456 — The engine asks for Vulkan 1.4 and still runs on less

- **Date:** 2026-12-29
- **Status:** accepted
- **Docs:** docs/rendering/vulkan-renderer.md#initialization

## Context

The owner asked whether the engine can move to Vulkan 1.4. The instance asked for 1.2, and the renderer needs 1.1 plus feature checks ([ADR 0285](0285-s6-vulkan-1-1-baseline.md)). The version an application asks for is the newest one it may use: with 1.2, nothing of 1.3 or 1.4 can be used as core, even on a device that has it.

Who has 1.4 (looked up 2026-12-29):

- **macOS:** the bundled MoltenVK (Silk.NET 2.23) is 1.4.0, which added Vulkan 1.4. Khronos has deprecated MoltenVK: it gets no new versions or extensions. Its successor, KosmicKrisp, conforms to 1.4 and is recommended on Apple silicon with macOS 26 or later; Intel Macs, older macOS and iOS stay on MoltenVK.
- **Linux:** Mesa 25 and NVIDIA's current drivers. Ubuntu 24.04, which CI uses, has a 1.4 lavapipe but a 1.3 loader and a 1.3 validation layer.
- **Windows:** NVIDIA's and AMD's current drivers. Intel's support page lists 1.3 for its integrated graphics and consumer Arc cards.
- **Android:** the mobile plan's baseline is 1.1.

## Decision

- **The instance asks for 1.4.** What a device lacks is not used, so the hardware the engine runs on does not change.
- **With validation on, it asks for no more than the installed layer's version** (`VulkanRenderer.ApiVersionToRequest`). An older layer cannot check a newer version, and the loader warns about it, which fails the validation gate.
- **Anything newer than 1.1 is used only after asking the device**, as before.
- Shaders stay SPIR-V 1.3.

## Ruled out

- **Requiring 1.4.** It would shut out Intel's integrated graphics by Intel's own list, and phones, for nothing the renderer uses today.
- **Asking for the loader's version.** Ubuntu 24.04's 1.3 loader runs a 1.4 device fine; only the layer minds.

## Consequences

- No picture and no speed changes from this alone. Dynamic rendering, synchronization 2 and push descriptors can now be used where the device has them.
- CI checks at 1.3 until its validation layer is newer.

## Revisit when

- The render graph (G21b) is built: it replaces the render passes and barriers, which is when dynamic rendering and synchronization 2 pay, and when requiring 1.3 is worth deciding.
- KosmicKrisp is bundled for macOS.
