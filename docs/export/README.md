# Export and platforms

Games get the engine as the `MainframeEngine` NuGet package and start from the `dotnet new mfgame` template. Export
presets in `project.mfproj` build a game for Windows, macOS and Linux with `mf-export`: content packed into an
encrypted file, optional NativeAOT, macOS bundles and signing. The engine's own native libraries are built per
platform and shipped inside the package.

## Pages

| Page | What it covers |
|---|---|
| [Game export](game-export.md) | Export presets, `mf-export`, packed content, macOS bundles and archives |
| [Protected exports](protected-exports.md) | Encrypted packs and NativeAOT builds |
| [Build and platforms](build-and-platforms.md) | Building the engine, supported platforms and CI |
| [Distribution via NuGet](distribution-nuget.md) | The `MainframeEngine` package and how games consume it |
| [Native libraries](natives.md) | The native shims (RmlUi, ThorVG, meshoptimizer, bc7enc, ENet) and how they are built |
| [Release and versioning](release.md) | How engine releases are tagged, built and published |

## Planned

Proposals for work that is not built yet, or that records how a shipped feature was designed.

- [Mobile core](../proposals/mobile.md): Android and iOS
- [Mobile platform services](../proposals/mobile-services.md): purchases, achievements, cloud saves, ads and notifications
- [Consoles](../proposals/consoles.md): PlayStation 5 and Xbox Series
- [Download the Demo project](../proposals/demo-download.md): fetching the Demo from the Project Manager

## Related

- [Steamworks](../networking/steamworks.md): exporting a game for Steam
