# Tools and debugging

The engine ships its own tools for looking inside a running game: the F12 developer overlay with its profiler,
gameplay recording to video, and crash reports that can be symbolicated. The engine itself is checked by unit tests,
render tests against golden images and allocation gates, and the Demo project has one scene for each feature.

## Pages

| Page | What it covers |
|---|---|
| [Developer overlay](dev-overlay.md) | The F12 overlay, its panels and screen gizmos |
| [Frame profiler](profiler.md) | CPU and GPU markers, counters, spikes and trace export |
| [Gameplay recording](recording.md) | `--record`, recording through ffmpeg and the capture sidecar file |
| [Crash reporting](crash-reporting.md) | Crash reports for games and how to symbolicate them |
| [Testing](testing.md) | Unit tests, render tests and goldens, allocation gates and benchmarks |
| [Demo](demo.md) | The Demo game: one scene per engine feature |
| [Forest](forest.md) | The Forest showcase, now in the showcase repository |
| [Neon](neon.md) | The Neon showcase, now in the showcase repository |
| [Docs site](docs-site.md) | How this website is built from the repository's Markdown |

## Planned

Proposals for work that is not built yet, or that records how a shipped feature was designed.

- [Demo project](../proposals/demo-project.md): the proposal the Demo was built from
- [Remove ImGui](../proposals/remove-imgui.md): how the overlay and gizmos moved to RmlUi and Vulkan
