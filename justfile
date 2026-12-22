# Mainframe Engine — local commands. `just` lists them. CI calls dotnet directly (see .github/workflows/ci.yml).
# Shader recipes need a POSIX sh (macOS/Linux, or Git Bash on Windows) plus slangc/spirv-val from the Vulkan SDK.

set windows-shell := ["powershell.exe", "-NoLogo", "-NoProfile", "-Command"]

solution := "MainframeEngine.slnx"
# Folders with committed surface-shader SPIR-V (.slang, ADR 0237; canvas-shaders, shaders-check)
surface_shader_folders := "Tests/MainframeEngine.RenderTests.Host/Assets Examples/Demo/Assets Templates/MainframeEngine.Templates/content/mfgame/Assets"
artifacts := justfile_directory() / "artifacts"
# The render suites hold one machine-wide lock, so worktrees queue for the GPU (build/render-lock.sh; none on Windows)
render_lock := if os_family() == "windows" { "" } else { "sh build/render-lock.sh" }

# List recipes
default:
    @just --list

# Build the solution (0 warnings enforced: warnings are errors)
build config="Debug":
    dotnet build {{solution}} -c {{config}}

# Unit tests (no GPU)
test:
    dotnet test Tests/MainframeEngine.Tests

# Unit tests with coverage (Cobertura XML under artifacts/coverage)
coverage:
    dotnet test Tests/MainframeEngine.Tests --collect:"XPlat Code Coverage" --results-directory {{artifacts / "coverage"}}

# Render tests: golden images, validation gate, allocation gate (needs a Vulkan device + display). The full suite: run it
# once before pushing; test-render-filter while developing
test-render:
    {{render_lock}} dotnet test Tests/MainframeEngine.RenderTests

# Only the render tests a filter matches, for the inner loop: a bare word is FullyQualifiedName~word (just
# test-render-filter Water), anything with = ~ ! is a dotnet test filter ("FullyQualifiedName~Taa|FullyQualifiedName~Ssr")
test-render-filter filter:
    {{render_lock}} dotnet test Tests/MainframeEngine.RenderTests --filter "{{ if filter =~ '[=~!]' { filter } else { 'FullyQualifiedName~' + filter } }}"

# CI's Linux tests in Docker (x86_64 ubuntu:24.04, lavapipe, Xvfb): engine unit tests and the l10n check (artifacts/linux)
test-linux *args:
    build/linux/run.sh unit {{args}}

# Render tests on lavapipe in Docker, like CI's render-tests job; frames without a lavapipe golden land in artifacts/linux/render-tests/new-goldens/lavapipe (extra args go to dotnet test, e.g. --filter FullyQualifiedName~SceneTests)
[positional-arguments]
render-tests-linux *args:
    {{render_lock}} build/linux/run.sh render "$@"

# Copy a CI run's lavapipe frames that have no golden (the render-tests-* artifacts' new-goldens/lavapipe) into
# Goldens/lavapipe for review: no local Docker run needed to record lavapipe goldens (testing.md#recording-goldens)
goldens-from-ci run:
    sh build/goldens-from-ci.sh {{run}}

# Unit + render tests
test-all: test test-render

# Re-record the golden images for this machine's driver (moltenvk, lavapipe, ...); review before committing
golden-update $UPDATE_GOLDENS="1":
    {{render_lock}} dotnet test Tests/MainframeEngine.RenderTests

# Compile every shader to SPIR-V 1.3 (Vulkan 1.1), spirv-val it, and refresh shaders.lock
shaders:
    sh build/shaders.sh compile
    sh build/shaders.sh lock

# Fail if a shader source or .spv no longer matches shaders.lock, or a committed surface shader's (.slang starting with
# `import mainframe.spatial|canvas;`, ADR 0237) SPIR-V or layout is stale (`just canvas-shaders` rebuilds those)
shaders-check:
    sh build/shaders.sh check
    dotnet run --project Tools/MainframeEngine.ShaderBuild -- check {{surface_shader_folders}}

# The Demo game (one scene per feature; F12 dev overlay)
demo *args:
    dotnet run --project Examples/Demo/Demo.Desktop -- {{args}}

# One screenshot per Demo scene into docs/images/demo (README Showcase); display awake (caffeinate -u)
demo-screenshots frames="240":
    build/demo-screenshots.sh {{frames}}

# Saves and settings QA (G4) on the real Demo: rebind + change settings, restart and check, recover a damaged save (artifacts/qa-settings)
qa-settings:
    build/qa-demo-settings.sh

# Capture the Demo scenes (alias of demo-screenshots)
qa frames="240": (demo-screenshots frames)

# Create a game from the mfgame template against this checkout, build it and run it for N frames (CI job "template")
template-smoke frames="30":
    build/template-smoke.sh "{{artifacts / "template-smoke"}}" {{frames}}

# The same with a NativeAOT export (G19 phase 4): one native executable, no managed assemblies, run headless. In Linux
# Docker: just template-smoke-aot-linux
template-smoke-aot frames="30":
    NATIVE_AOT=1 build/template-smoke.sh "{{artifacts / "template-smoke-aot"}}" {{frames}}

# The NativeAOT template smoke in Linux Docker (x86_64 ubuntu:24.04 with clang; artifacts/linux)
template-smoke-aot-linux *args:
    build/linux/run.sh aot {{args}}

# G19 packed export smoke: the Demo's scenes from its Release build vs its packed export (Assets.mfpak), compared with
# ImageMagick (artifacts/export-smoke; macOS needs the display awake)
export-smoke frames="120" threshold="0.01":
    build/export-smoke.sh {{frames}} {{threshold}}

# Template smoke test against this checkout packed as the NuGet packages (local feed: template + engine); also publishes for this RID
template-smoke-package frames="30":
    ENGINE_SOURCE=package build/template-smoke.sh "{{artifacts / "template-smoke-package"}}" {{frames}}

# Pack the NuGet packages (MainframeEngine: engine, generator, natives, content, mf-l10n, mf-export; MainframeEngine.Templates) into artifacts/nuget
pack version="0.0.0-dev":
    build/pack-nuget.sh {{version}} "{{artifacts / "nuget"}}"

# Pack the dotnet new templates (MainframeEngine.Templates) into artifacts/templates
template-pack:
    dotnet pack Templates/MainframeEngine.Templates -c Release -o {{artifacts / "templates"}}

# Run benchmarks and compare with baseline.json (fails on >10% slower or more allocation)
bench filter="*":
    dotnet run -c Release --project Tests/MainframeEngine.Benchmarks -- --filter '{{filter}}' --artifacts {{artifacts / "bench"}} --baseline-compare Tests/MainframeEngine.Benchmarks/baseline.json

# Benchmarks on a short run: fails when one that is 0 B in baseline.json allocates (any machine; CI runs it)
bench-allocations filter="*":
    dotnet run -c Release --project Tests/MainframeEngine.Benchmarks -- --filter '{{filter}}' --allocations-only --artifacts {{artifacts / "bench"}} --baseline-compare Tests/MainframeEngine.Benchmarks/baseline.json

# The ECS against Friflo.Engine.ECS and Arch, as a Markdown table (issue #359, docs/engine/ecs-comparison.md; quiet machine only)
bench-ecs rounds="200":
    dotnet run -c Release --project Tests/MainframeEngine.EcsComparison -- {{rounds}}

# The same comparison published as NativeAOT (needs the platform's linker)
bench-ecs-aot rounds="200":
    dotnet publish -c Release Tests/MainframeEngine.EcsComparison --use-current-runtime -p:ComparisonAot=true -o {{artifacts / "ecs-comparison"}}
    {{artifacts / "ecs-comparison" / "MainframeEngine.EcsComparison"}} {{rounds}}

# Re-record baseline.json on this machine (all benchmarks)
bench-baseline:
    dotnet run -c Release --project Tests/MainframeEngine.Benchmarks -- --filter '*' --artifacts {{artifacts / "bench"}} --baseline-write Tests/MainframeEngine.Benchmarks/baseline.json

# Package a GameHost game for players with mf-export, the old package-game.sh arguments (docs/export/game-export.md): just package-game path/to/Game.Desktop.csproj osx-arm64 out/
package-game csproj rid out *args:
    dotnet run --project Tools/MainframeEngine.Export.Cli -c Release -- {{csproj}} {{rid}} {{out}} {{args}}

# Export a game's project.mfproj presets (mf-export; File › Export in the editor): just export --project <dir> --preset "Windows" | --all | --list
export *args:
    dotnet run --project Tools/MainframeEngine.Export.Cli -c Release -- {{args}}

# Package the Demo zip and the NuGet packages like the release workflow (artifacts/release, artifacts/nuget)
publish-local version="0.0.0-local":
    build/package-example.sh Demo "{{version}}" "{{artifacts / "release"}}"
    build/pack-nuget.sh {{version}} "{{artifacts / "nuget"}}"

# Next release version the publish workflow would create (patch bump of the latest vX.Y.Z tag)
next-version bump="patch":
    git fetch -q --tags origin && build/next-version.sh {{bump}}

# Regenerate the logo PNGs, .ico and .icns from docs/images/brand/*.svg (needs inkscape; .icns needs macOS iconutil)
brand:
    #!/usr/bin/env bash
    set -euo pipefail
    cd docs/images/brand
    mkdir -p png
    # Full-bleed tile (Windows .ico, Linux, docs): the simplified artwork at 48 px and below.
    for n in 16 24 32 48; do inkscape logo-small.svg -w $n -h $n -o png/logo-$n.png; done
    for n in 64 128 256 512 1024; do inkscape logo.svg -w $n -h $n -o png/logo-$n.png; done
    python3 ../../../build/brand/make-ico.py logo.ico png/logo-{16,24,32,48,64,128,256}.png
    # macOS: Apple's icon grid (824 px tile on a 1024 canvas) for the .icns and the Dock icon at runtime.
    for n in 16 32 64 128 256 512 1024; do inkscape logo-macos.svg -w $n -h $n -o png/logo-macos-$n.png; done
    if command -v iconutil >/dev/null; then
      set_dir="$(mktemp -d)/Mainframe.iconset"; mkdir -p "$set_dir"
      for n in 16 32 128 256 512; do
        cp png/logo-macos-$n.png "$set_dir/icon_${n}x${n}.png"
        cp png/logo-macos-$((n * 2)).png "$set_dir/icon_${n}x${n}@2x.png"
      done
      iconutil -c icns "$set_dir" -o logo.icns
    else
      echo "iconutil not found (macOS only): logo.icns left unchanged"
    fi
    cp png/logo-{32,48,256,512}.png png/logo-macos-512.png ../../../MainframeEngine/Assets/Brand/

# Docs site (docs-site/, Astro Starlight): the landing page and docs/ (under /docs/) with live reload at
# http://localhost:4321/mainframe-engine/, opened in the browser (needs Node 22.12+; installs its npm packages on first run;
# just docs --no-open skips the browser, other arguments go to astro dev, e.g. just docs --host)
docs *args:
    npm --prefix docs-site run dev -- {{args}}

# Build the docs site into docs-site/dist exactly like the Pages workflow (`npm --prefix docs-site run preview` serves it)
docs-build:
    npm --prefix docs-site ci --no-audit --no-fund
    npm --prefix docs-site run build

# Apply dotnet format (the vendored Spine runtime is excluded)
format:
    dotnet format {{solution}} --exclude Plugins/Spine

# Verify formatting without changing files (what CI runs)
format-check:
    dotnet format {{solution}} --verify-no-changes --exclude Plugins/Spine

# --- mfe, the engine CLI (docs/animation/animation.md#the-mfe-cli) ---------------------------------------------
# mfe in the current directory (it finds the nearest project.mfproj, or takes --project <dir>): `just mfe anim poses`,
# `just mfe anim bake jump.json --project Examples/Demo`
[no-cd]
mfe *args:
    @dotnet run --project "{{justfile_directory()}}/Tools/MainframeEngine.Cli" -c Release -- {{args}}

# The upgrade sample (Examples/UpgradeSample/v1, issue #430): build it, record its baseline into artifacts/upgrade-sample
# and reproduce it (CI job "template (demo)"). Against the committed baseline: `just mfe upgrade baseline --check
# --project Examples/UpgradeSample/v1`
upgrade-sample:
    build/upgrade-sample-smoke.sh "{{justfile_directory()}}/artifacts/upgrade-sample"

# --- Localization (docs/localization/localization.md) -------------------------------------------------------------------
# The Demo's catalogs: Examples/Demo/Assets/locale/messages.pot and <locale>/LC_MESSAGES/messages.po|.mo.
# (Tests/Assets/locale is the render tests' own Spanish catalog; it is not managed by these recipes.)
l10n_dir := "Examples/Demo/Assets/locale"
l10n := "dotnet run --project Tools/MainframeEngine.L10n -c Release --"

# Extract strings (C# via GetText.Extractor; RML — the Demo panels and the engine widget library — and [Export(Translatable)] scene values via mf-l10n) into messages.pot, merge it into every .po and regenerate the qps pseudo-locale
l10n-extract:
    dotnet tool restore
    dotnet build Examples/Demo/Demo/Demo.csproj -p:CompileLocales=false
    dotnet tool run GetText.Extractor -s Examples/Demo/Demo/Src -t {{artifacts / "l10n" / "code.pot"}} -u -o -as _ -ad P -ap N -adp NP
    {{l10n}} extract -o {{l10n_dir}}/messages.pot --root . --project "Mainframe Engine Demo" --include {{artifacts / "l10n" / "code.pot"}} --include MainframeEngine/Assets/UI/settings/settings.pot --include MainframeEngine/Assets/UI/crash/crash.pot --rml Examples/Demo/Assets --rml MainframeEngine/Assets/UI --scenes Examples/Demo/Assets --mfproj Examples/Demo/project.mfproj --assembly Examples/Demo/Demo/bin/Debug/net11.0/Demo.dll
    {{l10n}} update --pot {{l10n_dir}}/messages.pot --dir {{l10n_dir}}
    {{l10n}} pseudo --pot {{l10n_dir}}/messages.pot --dir {{l10n_dir}} --charset latin1

# The engine's own player-facing strings (the settings menu, input binding names) into Assets/UI/settings/settings.pot,
# and the crash prompt's (G15) into Assets/UI/crash/crash.pot, which games merge into their catalog with
# `mf-l10n extract --include` (the Demo's l10n-extract does)
l10n-engine:
    dotnet tool restore
    dotnet tool run GetText.Extractor -s MainframeEngine/Src/UI/Settings -s MainframeEngine/Src/Scene/Input -t {{artifacts / "l10n" / "engine-code.pot"}} -u -o -as _ -ad P -ap N -adp NP
    {{l10n}} extract -o MainframeEngine/Assets/UI/settings/settings.pot --root . --project "Mainframe Engine" --include {{artifacts / "l10n" / "engine-code.pot"}} --rml MainframeEngine/Assets/UI/settings
    dotnet tool run GetText.Extractor -s MainframeEngine/Src/UI/Crash -t {{artifacts / "l10n" / "crash-code.pot"}} -u -o -as _ -ad P -ap N -adp NP
    {{l10n}} extract -o MainframeEngine/Assets/UI/crash/crash.pot --root . --project "Mainframe Engine" --include {{artifacts / "l10n" / "crash-code.pot"}} --rml MainframeEngine/Assets/UI/crash

# Compile every .po to the committed .mo next to it (the build compiles them into the output itself)
l10n-compile:
    {{l10n}} compile --dir {{l10n_dir}}

# Status changes merged since the last state sync: each new log's "## State changes" (ADR 0280)
state-pending:
    bash "${MAINFRAME_WORKFLOW:-$HOME/.claude/plugins/marketplaces/mainframe}/scripts/check.sh" --pending

# The workflow's check on this branch (the mainframe-workflow plugin's clone; MAINFRAME_WORKFLOW overrides it)
workflow-check:
    bash "${MAINFRAME_WORKFLOW:-$HOME/.claude/plugins/marketplaces/mainframe}/scripts/check.sh"

# Fail if a committed .mo is stale or a translation breaks its placeholders (and compare with GNU msgfmt when installed)
l10n-check:
    {{l10n}} check --dir {{l10n_dir}} --msgfmt

# Translation coverage per locale
l10n-stats:
    {{l10n}} stats --dir {{l10n_dir}} --pot {{l10n_dir}}/messages.pot

# Remove local worktrees and branches whose PR has merged (build/tidy.sh): `just tidy --dry-run`, `just tidy <branch>`
tidy *args:
    bash build/tidy.sh {{args}}

# Remove build outputs and artifacts
clean:
    dotnet clean {{solution}} -v q
    {{ if os_family() == "windows" { "if (Test-Path artifacts) { Remove-Item -Recurse -Force artifacts }" } else { "rm -rf artifacts" } }}

# Build the SPIR-V and layouts of the surface shaders (.slang, canvas and spatial, ADR 0237) under the given folders
# (default: the engine's committed ones; `mf-shaders translate <file> [pass]` prints the generated entries)
canvas-shaders *folders=surface_shader_folders:
    dotnet run --project Tools/MainframeEngine.ShaderBuild -- build {{folders}}

# Fail when any surface shader's committed SPIR-V or layout is stale (part of shaders-check)
canvas-shaders-check *folders=surface_shader_folders:
    dotnet run --project Tools/MainframeEngine.ShaderBuild -- check {{folders}}
