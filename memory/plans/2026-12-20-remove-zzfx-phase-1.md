# Plan: Remove ZzFX, phase 1 — the engine without synthesis, the Demo on recordings

**Status:** done (one PR with phase 2, [plan](2026-12-20-remove-zzfx-phase-2.md))
**Docs:** [Remove ZzFX proposal](../../docs/design/future/remove-zzfx.md) (accepted 2026-12-20; phase 1 of its task
list, the "What goes from the engine", "Loading old files" and "The Demo" sections, the phase 1 scenarios),
[Audio](../../docs/design/audio.md), [Demo](../../docs/design/demo.md),
[ADR 0143](../decisions/0143-zzfx-sound-generator.md) (superseded by this work)
**Started:** 2026-12-20

## Goal

`MainframeEngine` has no ZzFX code and no generated-sound resource type. Old files that name `ZzfxStream` still load,
as a `MissingResource` with a warning. The Demo's click blip and animation chime are Kenney CC0 recordings, every Demo
recording has a licence row, and the Sound FX scene is gone. Docs, README, landing page and notices no longer
mention ZzFX as an engine feature.

## Not in scope

- `mfe sfx` (phase 2, its own plan).
- `AudioStream.PitchRandomness`, `AudioStreamGenerator` and the `AudioStream.CreateSource()` hook: kept unchanged
  (the generator overrides the hook).
- The showcase (Forest birds) and the editor (Music ZzFX instrument, sound designer, `ZzfxStreamInspector`, the Demo
  song's re-voicing): follow-ups in those repos, listed in the proposal.
- Sonniss files: only if the owner confirms its licence allows a public repo. Until then, Kenney only.
- Historical text: ADRs, old plans and logs keep their ZzFX mentions.

## Steps

- [x] 1. Write the scenario tests first, failing: `ZzfxRemovalTests.OldSceneWithZzfxStreamLoadsAsMissingResource`
  (an inline `.mfscene` JSON with an `AudioPlayer` holding a `MainframeEngine.Audio.ZzfxStream`) and
  `ZzfxRemovalTests.NoZzfxReferencesRemain` (a text scan of `MainframeEngine/`, `Examples/Demo/` and `Tests/`,
  skipping `bin/`, `obj/` and the test file itself, as `ContentIoAuditTests` scans). Verified by: both fail on this
  branch before step 2 (the first because the type still resolves, the second on the existing files).
- [x] 2. Delete `MainframeEngine/Src/Audio/Synthesis/Zzfx.cs`, `ZzfxParameters.cs`, `ZzfxPresets.cs`, `ZzfxStream.cs`,
  `Tests/MainframeEngine.Tests/Audio/ZzfxTests.cs`, `Tests/Assets/Audio/zzfx-reference.json`,
  `build/zzfx-reference.mjs`; reword the ZzFX mentions in `AudioStream.cs` (lines 84 and 158) to describe the
  behaviour without ZzFX. Verified by: `just build` with 0 warnings; `OldSceneWithZzfxStreamLoadsAsMissingResource`
  passes (warning logged, playing the player is silent and does not throw).
- [x] 3. Get the Demo sounds: from Kenney's "Interface Sounds" pack (CC0, kenney.nl), one short click for the blip
  and one bright confirmation tone for the chime, as `.ogg` in `Examples/Demo/Assets/Audio/` (`click_blip.ogg`,
  `chime.ogg`, with `.mfmeta` from the importer). Write `Examples/Demo/Assets/Audio/SOURCES.md` with one row per
  recording (file, pack, author, licence, URL), `ambient_hum.ogg` included. Verified by: the owner listens to both
  (Human checklist); `DemoAudioSourcesTests.EveryRecordingHasALicenceRow` passes.
- [x] 4. Switch the Demo to the recordings: `ClickToPlay2D.Blip` becomes an `AudioStream` on `click_blip.ogg` with
  `PitchRandomness = 0.1f`; `Animation3DScene`'s audio track stream becomes an `AudioStream` on `chime.ogg` named
  `Chime`. Verified by: `ClickToPlay2DTests.ClickPlaysRecordedBlipWithPitchRandomness` and
  `Animation3DSceneTests.ChimeTrackPlaysRecordedStream` pass (null device, voice start checked).
- [x] 5. Delete the Sound FX scene: `Examples/Demo/Demo/Src/SoundFx/`, `Examples/Demo/Assets/SoundFx/`,
  `Assets/Scenes/sound_fx.mfscene`, `Assets/Audio/Sfx/`, `Demo.Tests/SoundFxSceneTests.cs`, its `DemoScenes.cs` entry,
  `SceneWriter`'s `WriteSounds` call, `sound_fx` in `build/demo-screenshots.sh`, `docs/images/demo/sound_fx.png`.
  Regenerate the Demo scenes (`dotnet run --project Examples/Demo/Demo.Desktop -- --write-scenes
  Examples/Demo/Assets/Scenes`). Verified by: `dotnet test Examples/Demo/Demo.Tests` passes, `DemoNavTests` included;
  `animation_3d.mfscene` no longer names `ZzfxStream`.
- [x] 6. Docs and notices: `docs/design/audio.md` (the file-table row and the Synthesis section become "Sounds:
  bring recordings"; `PitchRandomness` and the generator described on their own), `docs/getting-started.md`
  (load a `.wav`/`.ogg` instead of `ZzfxStream`), `docs/design/demo.md` (Sound FX section removed, Audio 2D and
  Animation 3D sounds named), `docs/design/adaptive-music.md` line 1293 (the Demo song's stems stay; re-voicing is an
  editor follow-up), `README.md` (Sound FX screenshot and the ZzFX dependency row), `docs-site/src/components/landing/Showcase.astro`
  (Sound FX card), `THIRD_PARTY_NOTICES.md` (ZzFX row and section), `AGENTS.md` if it names ZzFX. Verified by:
  `NoZzfxReferencesRemain` passes; `grep -rni zzfx docs/design/audio.md docs/getting-started.md docs/design/demo.md
  README.md THIRD_PARTY_NOTICES.md docs-site/src/components` finds only the supersession note in `audio.md`; `just
  docs-build` succeeds.
- [x] 7. Record the decision: a new ADR (next free number at merge time, 0304 today) "ZzFX removed; games bring
  recordings", superseding ADR 0143; mark 0143 superseded. Verified by: `just workflow-check` passes.
- [x] 8. Gates (`just test-render` skipped: audio-only change, owner decision): `just build`, Release `dotnet build MainframeEngine.slnx -c Release -warnaserror
  -p:CompileShaders=false`, `just test`, `just test-render`, `just format-check`, `just shaders-check`,
  `just workflow-check`, `just template-smoke`, `just bench-allocations`. Verified by: each exits 0.

## Done when

- `grep -rnil zzfx MainframeEngine/ Examples/Demo/ Tests/ --exclude-dir=bin --exclude-dir=obj` prints only
  `ZzfxRemovalTests.cs`.
- A scene naming `ZzfxStream` loads and logs `unknown resource type 'MainframeEngine.Audio.ZzfxStream'`
  (`OldSceneWithZzfxStreamLoadsAsMissingResource` passes).
- The Demo's Audio 2D click and Animation 3D chime play `.ogg` recordings, and `SOURCES.md` has a licence row for each
  file in `Examples/Demo/Assets/Audio/`.
- The Demo has no Sound FX scene in its nav bar or in `build/demo-screenshots.sh`.
- Every gate in step 8 exits 0.
- The new ADR exists and ADR 0143 says it is superseded.
- The PR's State changes name the removal for `memory/context/current-state.md` and the M7 rows of
  `docs/milestones.md` that mention ZzFX (feature PRs do not edit those files).

## Open questions

- Does the Sonniss GDC bundle licence allow its files in a public repo and the Demo zip? Owner. Until answered, Kenney
  only.
- Should the release notes list the `ZzfxStream` removal as breaking, with the one-line fix ("point the player at a
  recording")? Recommended yes; owner confirms at release.
