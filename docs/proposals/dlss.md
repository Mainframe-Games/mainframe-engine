# Proposal: DLSS upscaling for RTX cards

**Status:** D0 to D3 accepted (owner, 2026-12-26), and 2.0 waits for DLSS on Linux (D0 to D2). D4, DLSS 5, waits for NVIDIA's SDK.
**Milestone:** [DLSS upscaling](https://github.com/Mainframe-Games/mainframe-engine/milestone/19), issue
[#674](https://github.com/Mainframe-Games/mainframe-engine/issues/674).
**Pulled by:** the owner, for the Forest and the games on RTX cards.
**Related:** [Post-processing, render and output resolution](../rendering/post-processing.md#render-and-output-resolution),
[ADR 0174](../../memory/decisions/0174-taa-upscaling.md) (TAAU), [Steam Audio](../audio/steam-audio.md) (the model for an opt-in package),
[Natives](../export/natives.md), [NuGet packages](../export/distribution-nuget.md).

## Problem

The Forest renders at 0.75 of the window's size and the engine's own TAAU fills in the rest. On an RTX card, DLSS does that
job with a trained network. It usually keeps more detail from fewer pixels, so the same picture costs less, or the same
time buys a better one. The engine cannot use it today: ADR 0174 left DLSS out as closed.

## Summary and recommendation

- **Add DLSS Super Resolution and DLAA** (the same network at full resolution, as anti-aliasing) for RTX cards on Linux and Windows.
- **As an opt-in package**, `MainframeEngine.Dlss`. The engine gets one general hook for upscalers and nothing of NVIDIA's.
- **Everyone else gets TAAU**, without the game doing anything: AMD, Intel, the Mac, an old driver, or a game without the package.
- **NVIDIA's files stay out of this repository and out of our NuGet package.** The developer's machine fetches them from NVIDIA. [Why](#nvidias-files-and-licence).
- **DLSS 5 gets its place in the frame, and is built when NVIDIA opens its SDK.** Nobody outside NVIDIA's partners can build on it today. [What we can do now](#dlss-5).
- **Four steps now, a fifth for DLSS 5.** The first is a spike on the RTX 3070 Ti that can still stop the work cheaply.

DLSS gives speed and cleaner edges. It does not make the lighting more real; that is
[G22's work](speed-and-image-quality.md#g22-photoreal-lighting-ranked-by-visible-gain-per-week).

## What is in and what is not

| DLSS feature | In? | Why |
| --- | --- | --- |
| Super Resolution, DLAA | **Yes** | Runs on every RTX card, the owner's 3070 Ti included |
| Frame Generation | No | [NVIDIA's guide](https://github.com/NVIDIA-RTX/Streamline/blob/main/docs/ProgrammingGuideDLSS_G.md) asks for Windows, and it needs an RTX 40 or later. Neither development machine could test it |
| Ray Reconstruction | No | It cleans up ray-traced light, and the engine traces no rays |
| DLSS 5 (neural rendering) | **When its SDK is public** | [Below](#dlss-5) |
| MetalFX on the Mac | No | A different closed library. The hook would fit it, as a proposal of its own |

## What the engine has and lacks

| DLSS needs | Today on `2.0` | Gap |
| --- | --- | --- |
| Scene colour in linear HDR, at render size | `SceneTextures.RenderColor`, `RGBA16F` | None |
| Depth | Reversed (near = 1) | None: a flag says so |
| Motion vectors | `R16G16_SFLOAT`, this frame's UV minus last frame's, without jitter | DLSS wants pixels, pointing back to last frame. It takes a scale, so minus the render size, and no extra pass |
| Projection jitter in render pixels | Halton (2, 3), 8 samples / scale², rounded up to a power of two | None. Its sign is checked in D0 |
| Texture mip bias | log2(scale) | NVIDIA advises 1 lower. Compared in D2; foliage may shimmer with it |
| Exposure | Auto exposure runs after the upscale | DLSS works it out itself (a flag) |
| A reset on camera cuts | `ResetTemporalHistory`, `HistoryValid` | None |
| An output image that compute can write | `scene output` can only be drawn to, and exists only below a scale of 1 | Storage usage while an upscaler is on, and the image at a scale of 1 too, for DLAA |
| Its own Vulkan extensions | The renderer picks its extensions itself | A question to the upscaler before the instance and the device are made |

**Water and particles** write no motion vectors, so TAAU trusts their history less through a mask. NVIDIA's guide says not
to use its mask with the current networks. So this is the risk to the picture: in the Forest the river is looked at first. If it smears,
these surfaces write depth and motion before the upscale, as glass and labels already do.

## Design

### The engine's hook

```csharp
/// <summary>Brings the 3D view from its render size to the window's, from this frame and the ones before.</summary>
public abstract class TemporalUpscaler : RenderFeature
{
    public abstract void Resize(Extent2D render, Extent2D output);       // the device is idle
    public abstract void Record(CommandBuffer commands, in UpscalerFrame frame); // colour, depth, motion, output, jitter, reset
}

/// <summary>Something from outside the engine that works on the frame, and needs a say in how the Vulkan device is made.</summary>
public abstract class RenderFeature : IDisposable
{
    public abstract string Name { get; }

    // Before the Vulkan instance and device are made. Extensions that the device lacks turn the upscaler off.
    public virtual void AddInstanceExtensions(ICollection<string> extensions) { }
    public virtual void AddDeviceExtensions(in RenderFeatureDevice device, ICollection<string> extensions) { }

    // After the device is made. False, with a reason for the log, and the engine uses TAAU.
    public abstract bool TryInitialize(in RenderFeatureDevice device, out string? reason);
    public abstract void Dispose();
}
```

```csharp
GameHost.Upscaler = new DlssUpscaler();   // in the Desktop project's Program.cs, before GameHost.Run
```

- **`Scaling3DMode.Dlss`** joins `Bilinear`, `Fsr` and `Taau`. With `scaling3DScale` at 1 it is DLAA. Project files need no migration.
- **`IVulkanContext.ActiveScaling3DMode`** says what really runs, for a settings menu and for tests. When DLSS cannot run, that is
  `Taau` below a scale of 1 and TAA at 1, with one log line that gives the reason.
- **`UpscalerEffect`** takes `TaaEffect`'s place at `PostEffectOrder.Taa`, with the same needs: prepass, velocity, jitter. Glass and
  labels write their depth and motion just before it, as they do for TAA. Glow, exposure and the tonemap after it do not change.
- **The upscaler leaves its own Vulkan state bound**, so the effect assumes nothing bound after `Record`.
- **Sub-viewports stay as they are**, as with TAAU.

### The package

`MainframeEngine.Dlss` has `DlssUpscaler` with `Quality`, `Balanced`, `Performance` and `Dlaa` as named scales (0.667, 0.58, 0.5, 1),
and a choice of network. It talks to NVIDIA's NGX SDK through a small C shim, `mfdlss`, because the SDK is a static library with C headers.
It does not use Streamline, NVIDIA's newer wrapper, which [has no Linux version](https://github.com/nvpro-samples/vk_streamline/issues/4).

**The network matters on RTX 30.** From NVIDIA's guide, for one frame at 1440p on an RTX 3070:

| Network | Time | Memory |
| --- | --- | --- |
| K | 1.53 ms | 144 MB |
| M | 3.03 ms | 283 MB |
| L | 4.01 ms | 279 MB |

NVIDIA's default for Performance is M. The package uses K on RTX 20 and 30 in every mode, unless the game chooses.

### NVIDIA's files and licence

Read on 2026-12-26: [LICENSE.txt](https://github.com/NVIDIA/DLSS/blob/main/LICENSE.txt) of the DLSS SDK (14 March 2024). This is our reading, not legal advice.

- A **game** may ship the library as part of it. The SDK may not be passed on **as a product of its own**, nor come under an open-source licence.
  This repository is public and MIT, and an engine package on nuget.org is not a game. The licence does not say if that is allowed, so we do not rely on it.
- So **`mfe add dlss`** adds the package to a game, shows the licence, downloads a pinned version of the SDK from NVIDIA's GitHub, checks its hash, and
  compiles `mfdlss` into a cache on that machine. The shim links NVIDIA's static library, so the compiled shim is not in the package either, only its source.
- **The price:** the developer needs a C compiler once (gcc or clang, MSVC on Windows). Players need nothing.
- If NVIDIA confirms in writing that the package may carry the files, the download and the compiler go away. Asking costs one message, which the owner would send.

A game that ships with DLSS has to:

1. show NVIDIA's mark on its splash screen, in its about box and in its credits;
2. tell NVIDIA before its commercial release, through their form;
3. ship the release library, never the development one, which draws a watermark.

`mf-export` copies the release library and the licence, refuses the development library, and prints this list.

### DLSS 5

DLSS 5 redraws the finished frame with a network that adds light and material detail, from
[the frame's colour and its motion vectors](https://developer.nvidia.com/blog/whats-new-for-game-developers-dlss-5-with-3d-guided-neural-rendering-nvidia-ace-updates-and-new-rtx-kit-capabilities/).
Two things stand in the way, and neither is ours to change:

- **No SDK.** In November 2026 NVIDIA's staff wrote that it is
  [not public](https://forums.developer.nvidia.com/t/official-dlss-5-neural-rendering-plugin-access-for-unreal-engine-5-8-2/382731), with no preview or evaluation licence.
  They expect the release within a year. Tools built on a leaked library exist; we do not use them.
- **No card.** It officially runs on RTX 50, with RTX 40 planned. No plan for RTX 30 is known.

What we do now, so that it is a small step later:

- **D1 splits the hook in two:** `RenderFeature` (extensions, start-up, the reason why it is off) and `TemporalUpscaler` on top of it. DLSS 5 becomes a second kind of
  `RenderFeature`, with the same colour, depth, motion and reset.
- **Its place in the frame** is after the upscale and before the UI, as NVIDIA calls it the final stage. If that is before or after the tonemap is for its guide to say.
- **Its controls are known** from NVIDIA's announcement: a choice of model, structure and tone intensity, and masks for objects that it must leave alone. The engine draws no such mask yet. It is
  designed with the real SDK, not guessed now.
- **Better light helps it.** NVIDIA says that ray-traced or path-traced lighting gives much more accurate results, so global illumination comes first either way.

The owner can [sign up at NVIDIA](https://developer.nvidia.com/blog/whats-new-for-game-developers-dlss-5-with-3d-guided-neural-rendering-nvidia-ace-updates-and-new-rtx-kit-capabilities/) to hear of the release.

## Steps

| Step | What | Where | Done when |
| --- | --- | --- | --- |
| **D0** Spike | NGX from C# through a first `mfdlss`: images saved from the Forest, upscaled in a small program | RTX 3070 Ti, Linux | A sharp, steady picture. Signs of jitter and motion, image layouts and time per frame are written here |
| **D1** Hook | `RenderFeature`, `TemporalUpscaler`, `Scaling3DMode.Dlss`, `UpscalerEffect`, the output image, the extensions, the fallback | Cloud, CI | Every existing golden is unchanged; a fake upscaler passes the tests below |
| **D2** Package | `MainframeEngine.Dlss` on Linux, `mfe add dlss`, the Forest with DLSS | RTX 3070 Ti, Linux | The [measurements](#measurements) are here, and the owner has looked at both pictures in motion |
| **D3** Shipping | Windows, `mf-export`, the setting in `SettingsMenu` (only where DLSS runs), a guide in `docs/rendering/`, notices | Windows PC with an RTX card, or a tester | An exported game runs with DLSS on a machine without the SDK |
| **D4** DLSS 5 | Its place in the frame, its controls, masks | A PC with a card that it supports | Starts when NVIDIA's SDK is public. Not part of the 2.0 release |

One pull request for each of D1 to D3. D0 changes no engine code and D1 does not wait for it, but D2 does.

**Stop after D0** if NGX does not run with the driver on cachyos, or if a frame at 1440p costs more than 2.5 ms with network K. The hook
is then built only if something else needs it.

## Scenarios

- Given a game without the package, or a machine without an RTX card, when it asks for `Scaling3DMode.Dlss`, then it gets TAAU, pixel for pixel, and one
  log line with the reason.
- Given an RTX card and the package, when the Forest runs at 0.667, then DLSS brings it to the window's size, with no validation messages and 0 B a frame.
- Given a scale of 1, when DLSS is on, then the frame is anti-aliased at full resolution (DLAA).
- Given a camera cut, a resize or a new scale, when the next frame draws, then nothing of the old picture shows in it.
- Given a download whose hash is wrong, when `mfe add dlss` runs, then it stops and leaves the game as it was.
- Given a game with DLSS, when it is exported, then the release library and its licence are in it, and the development library never is.

## Tests

CI has no NVIDIA card, so what it can prove is the hook, not the picture.

- **With a fake upscaler** that copies the image, on lavapipe: inputs have the promised sizes, layouts and signs; resize, scale change, camera cut and DLAA;
  no validation messages; 0 B per frame.
- **The fallback:** no package, `TryInitialize` false, an extension missing: `ActiveScaling3DMode` is `Taau`, and the picture is TAAU's golden exactly.
- **On the 3070 Ti**, run by hand and skipped elsewhere: the scenes of ADR 0174 against a 4 × supersampled frame, DLSS beside TAAU.
- **`mfe add dlss`:** a wrong hash stops it, and the exporter refuses the development library.

## Measurements

To fill in from D2, on the 3070 Ti in the Forest at 1440p, full screen. The target there is 60 fps, with quality before extra frames.

| | GPU time of the upscale | Whole frame | dB against 4 × supersampled |
| --- | --- | --- | --- |
| TAAU 0.75 | | | |
| DLSS 0.75 | | | |
| DLSS Quality (0.667) | | | |
| DLSS Performance (0.5) | | | |
| DLAA | | | |

## Risks

- **The gain may be small.** The Forest already runs near 100 fps there with TAAU at 0.75. What DLSS buys is then mostly picture, which only the owner's eye settles.
- **Water and particles may smear**, as above.
- **A closed library.** A driver or SDK update can change the picture or break it. The version is pinned, TAAU stays first-class, and no other code may depend on DLSS.
- **Vulkan extensions.** On Linux NGX [asked for](https://github.com/zortos293/Lichii/pull/800) `VK_NVX_binary_import`, `VK_NVX_image_view_handle`, `VK_EXT_buffer_device_address` and `VK_KHR_push_descriptor`.
  The third clashes with the same feature in Vulkan 1.2, which the engine does not enable today but may one day.
- **No Windows machine** with an RTX card is among the owner's, and D3 needs one.

## Ruled out

- **DLSS inside the engine package:** its licence, its size and a dependency that most machines cannot use.
- **Streamline:** no Linux.
- **Loading a DLSS library that the player supplies:** a mod's way, not a product's.
- **Only improving TAAU instead:** it goes on anyway, for the Mac, but it has no trained network.

## Decided by the owner (2026-12-26)

1. **2.0 waits for D0 to D2.** Windows (D3) may follow the release, if no machine is at hand by then.
2. **NVIDIA's files are fetched on the developer's machine.** The owner accepted the SDK's licence for the work on their Linux PC.
