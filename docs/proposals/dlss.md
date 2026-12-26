# Proposal: DLSS upscaling for RTX cards

**Status:** D0 to D3 accepted (owner, 2026-12-26), and 2.0 waits for DLSS on Linux (D0 to D2). D0 to D2 are done ([measurements](#measurements)), and of D3 the export on Linux. D4, DLSS 5, waits for NVIDIA's SDK.
**Milestone:** [DLSS upscaling](https://github.com/Mainframe-Games/mainframe-engine/milestone/19), issue
[#674](https://github.com/Mainframe-Games/mainframe-engine/issues/674).
**Pulled by:** the owner, for the Forest and the games on RTX cards.
**Related:** [Post-processing, render and output resolution](../rendering/post-processing.md#render-and-output-resolution),
[ADR 0174](../../memory/decisions/0174-taa-upscaling.md) (TAAU), [ADR 0445](../../memory/decisions/0445-dlss-is-in-the-engine-nvidias-files-are-not.md) (DLSS in the engine),
[Natives](../export/natives.md), [NuGet packages](../export/distribution-nuget.md).

## Problem

The Forest renders at 0.75 of the window's size and the engine's own TAAU fills in the rest. On an RTX card, DLSS does that
job with a trained network. It usually keeps more detail from fewer pixels, so the same picture costs less, or the same
time buys a better one. The engine cannot use it today: ADR 0174 left DLSS out as closed.

## Summary and recommendation

- **Add DLSS Super Resolution and DLAA** (the same network at full resolution, as anti-aliasing) for RTX cards on Linux and Windows.
- **In the engine package itself**, as the owner decided, with nothing of NVIDIA's in it.
- **Everyone else gets TAAU**, without the game doing anything: AMD, Intel, the Mac, an old driver, or a game without NVIDIA's files.
- **NVIDIA's files stay out of this repository and out of our NuGet package.** One command on the developer's machine fetches them from NVIDIA. [Why](#nvidias-files-and-licence).
- **DLSS 5 gets its place in the frame, and is built when NVIDIA opens its SDK.** Nobody outside NVIDIA's partners can build on it today. [What we can do now](#dlss-5).
- **Four steps now, a fifth for DLSS 5.** The first, a spike on the RTX 3070 Ti, [went well](#what-the-spike-showed).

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
| Projection jitter in render pixels | Halton (2, 3), 8 samples / scale², rounded up to a power of two | None: as it is, x right and y down |
| Texture mip bias | log2(scale) | NVIDIA advises 1 lower. Compared in D2; foliage may shimmer with it |
| Exposure | Auto exposure runs after the upscale | None passed. DLSS's own (a flag) dims thin bright lines in a dark frame: 23.9 dB against 35.3 dB without it |
| A reset on camera cuts | `ResetTemporalHistory`, `HistoryValid` | None |
| An output image that compute can write | `scene output` can only be drawn to, and exists only below a scale of 1 | Storage usage while an upscaler is on, and the image at a scale of 1 too, for DLAA |
| Its own Vulkan extensions and two device features | The renderer picks its extensions itself | A question to the upscaler before the instance and the device are made; `bufferDeviceAddress` and `shaderStorageImageWriteWithoutFormat` on |

**Water and particles** wrote no motion vectors, so TAAU trusts their history less through a mask. NVIDIA's guide says not
to use its mask with the current networks. The river did smear in the Forest, so water now writes its depth and motion before the upscale, as glass and labels do. Particles do not yet.

## Design

### The engine's hook

Built in D1: [Post-processing, DLSS](../rendering/post-processing.md#dlss). It differs from the first plan in one thing: with DLSS in the engine package no game plugs an upscaler in, so
`TemporalUpscaler` is internal, there is no `GameHost.Upscaler`, and no second class for DLSS 5 before its SDK exists.

### DLSS in the engine

[Post-processing, DLSS](../rendering/post-processing.md#dlss). `DlssUpscaler`, internal, in `Src/Rendering/Dlss/`, talks to NVIDIA's NGX SDK through a small C shim, `mfdlss`, because the SDK is a static library with C headers.
It does not use Streamline, NVIDIA's newer wrapper, which [has no Linux version](https://github.com/nvpro-samples/vk_streamline/issues/4).
The renderer looks for the shim and NVIDIA's library when it starts, and without them DLSS is off. A game chooses the scale as it does for TAAU: 0.667 is NVIDIA's Quality, 0.58 Balanced, 0.5 Performance, 1 DLAA.

**The network matters on RTX 20 and 30**, so the engine uses K in every mode. NVIDIA's default for Performance is M. On newer cards M and L cost less, and the choice can be opened when one is there to test.

### What the spike showed

D0, on 2026-12-26: SDK 310.9.16 from C# on the owner's RTX 3070 Ti, driver 620.85.02, Linux. A small ray-traced scene with thin wires, a moving ball and a moving camera. No Forest, no water, no comparison with TAAU yet.

| At 1440p, medians of two runs | K | M |
| --- | --- | --- |
| Render scale 0.667 | 1.79, 1.63 ms | 4.89, 4.99 ms |
| 0.5 | 1.79, 1.82 ms | 3.08, 3.29 ms |
| 1 (DLAA) | 1.86, 1.89 ms | 9.26, 9.52 ms |
| Memory | 151 MB | 207 to 482 MB |
| dB against 4 × 4 samples a pixel at 0.667, moving (bilinear: 29.93) | 34.93 | 35.50 |

- **Signs:** the engine's jitter unchanged, the motion times minus the render size. Every other combination was 1 to 13 dB worse. Flags: HDR, low-resolution motion, inverted depth. The auto exposure flag, used in this step, turned out worse in the engine (D2).
- **Images:** colour and motion in `SHADER_READ_ONLY_OPTIMAL` and depth in `DEPTH_STENCIL_READ_ONLY_OPTIMAL`, as the engine has them. NGX clears the output with a transfer before it writes it.
- **Validation:** K is clean. M gives one error on an image inside NGX (`VUID-VkImageMemoryBarrier-oldLayout-01197`).
- **Start-up** takes 0.26 s. DLAA takes only 2534 × 1426 to 2560 × 1440 as its input at 1440p, so scales just under 1 need rounding to one or the other.
- **No DLSS 5** in that SDK, neither in its headers nor as a library.

### NVIDIA's files and licence

Read on 2026-12-26: [LICENSE.txt](https://github.com/NVIDIA/DLSS/blob/main/LICENSE.txt) of the DLSS SDK (14 March 2024). This is our reading, not legal advice.

- A **game** may ship the library as part of it. The SDK may not be passed on **as a product of its own**, nor come under an open-source licence.
  This repository is public and MIT, and an engine package on nuget.org is not a game. The licence does not say if that is allowed, so we do not rely on it.
- So **`mfe add dlss`** shows the licence, downloads a pinned version of the SDK from NVIDIA's GitHub, checks its hash, and
  compiles `mfdlss` on that machine. The shim links NVIDIA's static library, so the compiled shim is not in the package either, only its source.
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

It is on the engine's feature list as planned. Once the SDK is out and the engine calls it, that becomes "available, untested" until somebody runs it on a card that supports it.

What makes it a small step later:

- **D1 has what it shares with DLSS:** extensions asked for before the device is made, a start that may fail with a reason, and colour, depth, motion and reset for each frame.
  What more it needs is read from the real SDK.
- **Its place in the frame** is after the upscale and before the UI, as NVIDIA calls it the final stage. If that is before or after the tonemap is for its guide to say.
- **Its controls are known** from NVIDIA's announcement: a choice of model, structure and tone intensity, and masks for objects that it must leave alone. The engine draws no such mask yet. It is
  designed with the real SDK, not guessed now.
- **Better light helps it.** NVIDIA says that ray-traced or path-traced lighting gives much more accurate results, so global illumination comes first either way.

The owner can [sign up at NVIDIA](https://developer.nvidia.com/blog/whats-new-for-game-developers-dlss-5-with-3d-guided-neural-rendering-nvidia-ace-updates-and-new-rtx-kit-capabilities/) to hear of the release.

## Steps

| Step | What | Where | Done when |
| --- | --- | --- | --- |
| **D0** Spike | NGX from C# through a first `mfdlss`: images saved from the Forest, upscaled in a small program | RTX 3070 Ti, Linux | A sharp, steady picture. Signs of jitter and motion, image layouts and time per frame are written here |
| **D1** Hook | `TemporalUpscaler`, `Scaling3DMode.Dlss`, `UpscalerEffect`, the output image, the extensions, the fallback | Cloud, CI | Every existing golden is unchanged; a fake upscaler passes the tests below |
| **D2** DLSS | `DlssUpscaler` in the engine, on Linux, `mfe add dlss`, the feature list, the Forest with DLSS | RTX 3070 Ti, Linux | The [measurements](#measurements) are here, and the owner has looked at both pictures in motion |
| **D3** Shipping | Windows, `mf-export`, the setting in `SettingsMenu` (only where DLSS runs), a guide in `docs/rendering/`, notices | Windows PC with an RTX card, or a tester | An exported game runs with DLSS on a machine without the SDK |
| **D4** DLSS 5 | Its place in the frame, its controls, masks | A PC with a card that it supports | Starts when NVIDIA's SDK is public. Not part of the 2.0 release |

One pull request for each of D1 to D3. D0 changes no engine code and D1 does not wait for it, but D2 does.

## Scenarios

- Given a game without NVIDIA's files, or a machine without an RTX card, when it asks for `Scaling3DMode.Dlss`, then it gets TAAU, pixel for pixel, and one
  log line with the reason.
- Given an RTX card and NVIDIA's files, when the Forest runs at 0.667, then DLSS brings it to the window's size, with no validation messages and 0 B a frame.
- Given a scale of 1, when DLSS is on, then the frame is anti-aliased at full resolution (DLAA).
- Given a camera cut, a resize or a new scale, when the next frame draws, then nothing of the old picture shows in it.
- Given a download whose hash is wrong, when `mfe add dlss` runs, then it stops and leaves the game as it was.
- Given a game with DLSS, when it is exported, then the release library and its licence are in it, and the development library never is.

## Tests

CI has no NVIDIA card, so what it can prove is the hook, not the picture.

- **With a small upscaler of the tests**, on lavapipe: inputs have the promised sizes, layouts and signs; resize, scale change, camera cut and DLAA;
  no validation messages; 0 B per frame.
- **The fallback:** no files, `TryInitialize` false, an extension missing: `ActiveScaling3DMode` is `Taau`, and the picture is TAAU's exactly.
- **On the 3070 Ti**, run by hand and skipped elsewhere: the scenes of ADR 0174 against a 4 × supersampled frame, DLSS beside TAAU.
- **`mfe add dlss`:** a wrong hash stops it, and the exporter refuses the development library.

## Measurements

D2, on 2026-12-26: the Forest on the RTX 3070 Ti, Linux, 2560 × 1440 full screen, no VSync, a flight of 900 frames. TAAU three runs, the others two each.
One TAAU run at 81 fps with no known cause is left out, and so is a first set of six that drifted. Compare the GPU times: the fps moved in steps of the screen's refresh.

| | GPU time of the upscale | GPU time of the frame | Average fps | Graphics memory |
| --- | --- | --- | --- | --- |
| TAAU 0.75 (the Forest's setting) | 0.45 ms | 7.95 ms | 119 | 2628 MB |
| DLSS 0.75 | 1.59 ms | 9.05 ms | 99 to 105 | 2851 MB |
| DLSS Quality (0.667) | 1.59 ms | 8.29 ms | 113 to 115 | 2787 MB |
| DLSS Performance (0.5) | 1.56 ms | 6.82 ms | 135 to 137 | 2787 MB |
| DLAA (1) | 1.66 ms | 12.44 ms | 79 to 80 | 2878 to 2956 MB |

DLSS costs 1.1 ms more than TAAU here, so of these scales only 0.5 is faster than TAAU at 0.75.

The same evening with voxel GI and the finest trees out to 50 m, from the showcase's menu option (928ed9e): two flights of 1,800 frames each. The per-frame GPU total was not recorded.

| | Average fps | Average frame | p99 frame | Frames over 16.7 ms (each flight) |
| --- | --- | --- | --- | --- |
| TAAU 0.75 (the Forest's setting) | 84 | 11.9 ms | 14.5 ms | 0, 1 |
| DLSS 0.75 | 70 | 14.2 ms | 17.2 ms | 34, 69 |
| DLSS 0.65 | 83 | 12.1 ms | 14.5 ms | 0, 0 |
| DLSS 0.5 | 93 | 10.7 ms | 13.1 ms | 0, 0 |
| TAAU 0.5 | 104 | 9.6 ms | 13.0 ms | 0, 0 |
| DLAA (1) | 61 | 16.4 ms | 19.5 ms | 666, 697 |

DLSS at 0.65 runs as fast as TAAU at 0.75. Both DLSS flights at 0.75 had one frame of about 54 ms, with no known cause.

dB against the supersampled frame, `taa-edges-drift` (thin bright lines, moving) at 640 × 480:

| Scale | DLSS | TAAU | Bilinear |
| --- | --- | --- | --- |
| 0.75 | 35.25 | 31.90 | 25.72 |
| 0.5 | 29.95 | 28.56 | 22.38 |
| 1 | 35.62 | 34.08 | 25.52 |

The picture in the Forest, DLSS at 0.75 and 0.667 beside TAAU at 0.75, from screenshots:

- **The river** smeared at first: with the camera moving, its glitter turned into diagonal streaks, as water wrote no motion and DLSS followed the river bed's. Now that it
  [does](../rendering/post-processing.md#dlss), the streaks are gone at 0.75, for no measurable GPU time. At 0.5 faint ones remain in one stretch. The motion needs the whole flow: with half of it, or the camera's alone, streaks stay.
- **The pond is better:** calmer, with finer glints. TAAU's are blocky and sparkle more.
- **Leaves and ferns** have smoother edges and are a little softer, 0.667 more so. **Far trees** hardly differ.
- **At 0.5** the picture is clearly softer than TAAU's at 0.75: less detail inside leaves and on the ground. It is a performance setting, not a replacement.
- **Moving water from a still camera**, consecutive frames: TAAU at 0.75 flickers with many bright specks on the river; DLSS at 0.75 is much calmer, without streaks or trails. At 0.5 it is softer, with dotted patches in
  the rapids. The waterfall is clean with both, and the pool under it glitters less with DLSS.
- **Not judged:** the river after the fix as a video with the camera moving, particles, the ocean, and the river at 0.667 and with DLAA after the fix.

So TAAU stays the default, and DLSS is a choice.

## Risks

- **The gain is small on this card.** At the same scale DLSS is slower than TAAU ([measurements](#measurements)). What it buys is mostly picture, which only the owner's eye settles.
- **Particles and spray may smear**: they write no motion. The waterfall writes none either, and looked clean from a still camera.
- **A closed library.** A driver or SDK update can change the picture or break it. The version is pinned, TAAU stays first-class, and no other code may depend on DLSS.
- **No Windows machine** with an RTX card is among the owner's, and D3 needs one.

## Ruled out

- **A package of its own**, `MainframeEngine.Dlss`: the first plan. The owner wants it in the engine ([ADR 0445](../../memory/decisions/0445-dlss-is-in-the-engine-nvidias-files-are-not.md)).
- **Streamline:** no Linux.
- **Loading a DLSS library that the player supplies:** a mod's way, not a product's.
- **Only improving TAAU instead:** it goes on anyway, for the Mac, but it has no trained network.

## Decided by the owner (2026-12-26)

1. **2.0 waits for D0 to D2.** Windows (D3) may follow the release, if no machine is at hand by then.
2. **NVIDIA's files are fetched on the developer's machine.** The owner accepted the SDK's licence for the work on their Linux PC.
3. **DLSS is in the engine package**, and what the owner's cards support is what gets tested. DLSS 5 is on the feature list.
