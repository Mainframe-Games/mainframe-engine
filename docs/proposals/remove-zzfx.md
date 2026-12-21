# Proposal: Remove ZzFX — recorded sounds in games, SoundFlow placeholders from `mfe`

**Status:** built (2026-12-20; both phases in one PR). Current state: [Audio → Sounds and generators](../audio/audio.md#sounds-and-generators); decision: [ADR 0304](../../memory/decisions/0304-remove-zzfx.md)
**Milestone:** none

## Problem

The engine's only sound generator is a port of ZzFX 1.4.0 (ADR 0143, `MainframeEngine/Src/Audio/Synthesis/Zzfx*.cs`,
about 1,100 lines). ZzFX builds every sound from one oscillator, noise and a simple envelope, so everything it makes
sounds retro and synthetic. In practice the owner replaces these sounds in every project, and the engine still
carries:

- `Zzfx`, `ZzfxParameters`, `ZzfxShape`, `ZzfxStream` (a serialized `AudioStream` resource type) and `ZzfxPresets`;
- its tests (`Tests/MainframeEngine.Tests/Audio/ZzfxTests.cs`, `Tests/Assets/Audio/zzfx-reference.json`,
  `build/zzfx-reference.mjs`) and its `THIRD_PARTY_NOTICES.md` entry;
- a Demo scene that exists to show it off (Sound FX) and two Demo sounds built from it;
- docs, README and landing-page text that present it as the way to make game sounds.

Games should bring recorded sounds: CC0 packs (Kenney, Freesound filtered to CC0) or the Sonniss GDC bundle
(royalty-free, no attribution). For the rare case where a project needs a stand-in before it has recordings, the
owner wants placeholders made with SoundFlow, the audio library the engine already uses, as one would make them with
a synth in a DAW.

## Goals

- The engine runtime (`MainframeEngine`) contains no sound synthesis: no ZzFX, no generated-sound resource type.
- The Demo's sounds are recordings, with their licences recorded next to them.
- `mfe sfx` renders placeholder sounds (blip, coin, hit, jump, laser, explosion, power-up) through SoundFlow's
  synthesis components into `.wav` files a game commits and plays like any recording.
- Scenes and resources that still name `ZzfxStream` load without throwing.

## Non-goals

- Shipping a sound library inside the engine package. Each game owns its sounds and their licences.
- Realistic synthesis (physical modelling, Nemisindo-style models). Placeholders are placeholders.
- Removing `AudioStream.PitchRandomness` or `AudioStreamGenerator`. Both are general: random pitch per play is how
  recordings avoid sounding repeated, and the generator pushes caller-made samples. Both stay; their docs stop
  describing them as ZzFX features.
- Changing the editor or the showcase in this proposal. They pin an engine version and change in their own repos
  (see [Follow-ups in other repos](#follow-ups-in-other-repos)).

## Design

### What goes from the engine

| Item | Change |
|---|---|
| `MainframeEngine/Src/Audio/Synthesis/Zzfx.cs`, `ZzfxParameters.cs`, `ZzfxPresets.cs`, `ZzfxStream.cs` | deleted |
| `AudioStream.CreateSource()` hook (`private protected virtual`, added for `ZzfxStream`) | kept: `AudioStreamGenerator` overrides it |
| `AudioStream.PitchRandomness` doc comment ("ZzFX's randomness") | reworded; behaviour unchanged |
| `ZzfxTests`, `Tests/Assets/Audio/zzfx-reference.json`, `build/zzfx-reference.mjs` | deleted |
| `THIRD_PARTY_NOTICES.md` ZzFX row and licence section | deleted |
| `docs/audio/audio.md` Synthesis (ZzFX) section, file table row | replaced by "Sounds: bring recordings; placeholders from `mfe sfx`" |
| `docs/getting-started.md` `ZzfxStream` paragraph | replaced by loading a `.wav`/`.ogg` and `mfe sfx` |
| `README.md` Sound FX screenshot and dependency row, `docs-site/.../Showcase.astro` Sound FX card | removed |
| ADR 0143 | superseded by a new ADR (this decision) |

### Loading old files

The resource table already keeps an unknown resource type as a `MissingResource` and logs
`[Scene] '<file>': unknown resource type '<type>'; kept as MissingResource.` (`ResourceTable.cs:45`). A scene that
names `MainframeEngine.Audio.ZzfxStream` therefore still loads; the player holding it has no stream and plays
nothing. No migration is written: the warning names the file, and the fix is to point the player at a recording.
The release notes call this out as a breaking change.

### The Demo

- **Sound FX scene:** deleted (`Examples/Demo/Demo/Src/SoundFx/`, `Assets/SoundFx/panel.rml`,
  `Assets/Scenes/sound_fx.mfscene`, `Assets/Audio/Sfx/*.mfres`, `Demo.Tests/SoundFxSceneTests.cs`, its nav entry in
  `DemoScenes.cs`, `SceneWriter`'s `WriteSounds` call, `docs/images/demo/sound_fx.png`, its `docs/tools/demo.md`
  section).
- **Audio 2D click blip** (`ClickToPlay2D.Blip`) and **Animation 3D chime** (`Animation3DScene`, the audio track's
  stream): each becomes a recorded file under `Examples/Demo/Assets/Audio/` (`.ogg`), played through `AudioStream`
  with `PitchRandomness` for variety. Source: Kenney (CC0). Sonniss files only if its licence allows committing them
  to a public repo (see [Open questions](#open-questions)).
- **Licences:** `Examples/Demo/Assets/Audio/SOURCES.md` lists every file: pack, author, licence, URL.
- **Adaptive music:** `Assets/Music/adaptive_theme.mfsong` was voiced with the editor's ZzFX instrument. Its committed
  stems are audio files and keep playing. Re-baking it needs it re-voiced (editor follow-up).

### `mfe sfx`: SoundFlow placeholders

A new `mfe` group in `Tools/MainframeEngine.Cli` (not the runtime engine):

```bash
just mfe sfx list                          # the recipes
just mfe sfx render coin -o Assets/Audio/placeholder/coin.wav --seed 7
just mfe sfx render --all -o Assets/Audio/placeholder/
```

- Each recipe chains SoundFlow 1.4.2 components already in the package: `Oscillator` (sine, square, sawtooth,
  triangle, noise, pulse), `EnvelopeGenerator` (ADSR), `Filter`/`BiquadFilter`, plus pitch and volume sweeps.
  Recipes: `blip`, `coin`, `hit`, `jump`, `laser`, `explosion`, `power-up` (the set the Demo's Sound FX scene has today).
- Rendering is offline: the samples are pulled from the component chain into a buffer and written with the engine's
  `WavWriter` (44.1 kHz, 16-bit mono). No audio device is opened.
- `--seed` makes a render repeatable: the same recipe and seed give the same file, byte for byte.
- The output is a plain `.wav`. A game plays it like any recording and replaces it later without code changes.
- AGENTS.md's rule that game code never calls SoundFlow still holds: only the CLI does, as a build-time tool.

## Scenarios

- Given a scene saved with a `ZzfxStream` on an `AudioPlayer`, when it is loaded after this change, then it loads, the
  log has the `unknown resource type 'MainframeEngine.Audio.ZzfxStream'` warning, and playing the player is silent and
  does not throw. Test: `ZzfxRemovalTests.OldSceneWithZzfxStreamLoadsAsMissingResource`.
- Given the engine source after this change, when `grep -ri zzfx MainframeEngine/ Examples/Demo/ Tests/` runs, then
  it finds nothing. Test: `ZzfxRemovalTests.NoZzfxReferencesRemain` (a repo text scan, like `ContentIoAuditTests`).
- Given the Demo, when the Audio 2D scene is clicked, then a recorded blip plays at the click position with a slightly
  different pitch each time. Test: `ClickToPlay2DTests.ClickPlaysRecordedBlipWithPitchRandomness` (null device,
  voice start checked).
- Given the Demo, when the Animation 3D clip reaches its audio key, then the recorded chime plays. Test:
  `Animation3DSceneTests.ChimeTrackPlaysRecordedStream`.
- Given `mfe sfx render coin --seed 7` run twice, when the two files are compared, then they are identical and are
  valid 44.1 kHz mono WAV files between 0.05 s and 2 s long. Test: `MfeSfxTests.RenderIsDeterministicForASeed`.
- Given `mfe sfx render --all -o <dir>`, when it finishes, then `<dir>` holds one `.wav` per recipe from
  `mfe sfx list` and the exit code is 0. Test: `MfeSfxTests.RenderAllWritesEveryRecipe`.
- Given `mfe sfx render nope`, when it runs, then it exits non-zero and names the unknown recipe and the list command.
  Test: `MfeSfxTests.UnknownRecipeFails`.
- Given every file under `Examples/Demo/Assets/Audio/` that is not generated by the engine, when `SOURCES.md` is read,
  then each has a row with its licence. Test: `DemoAudioSourcesTests.EveryRecordingHasALicenceRow`.

## Testing

- All gates in `.agents/workflow.md`. No shader or rendering change; `just test-render` must stay green (the Sound FX
  screenshot leaves `just demo-screenshots`).
- `just bench-allocations`: no change expected; it proves the audio path still allocates nothing per frame.
- `just template-smoke`: the template does not use ZzFX today; this proves it still builds.

## Human checklist

- [ ] The Demo's new blip and chime sound right and are not too loud next to the music.
- [ ] Each `mfe sfx` recipe is a usable placeholder (owner listens to all seven).
- [ ] Every Demo recording's licence allows a public repo and the Demo zip.

## Task list

- [x] Phase 1 (engine PR): delete ZzFX and its tests, notices and docs; Demo Sound FX scene removed; blip and chime
  become recordings with `SOURCES.md`; `ZzfxRemovalTests`; new ADR superseding 0143; README, landing page,
  `AGENTS.md` and `docs/audio/audio.md` updated.
- [x] Phase 2 (engine PR): `mfe sfx` with the seven recipes, `MfeSfxTests`, `docs/animation/animation.md`-style CLI
  section in `docs/audio/audio.md`, a `just` recipe if `just mfe sfx` is not enough.

### Follow-ups in other repos

Each starts when that repo bumps to the engine release without ZzFX.

- **Showcase (Forest):** `BirdSynth`/`BirdSongs` build birds with `Zzfx.Generate`; replace them with CC0 bird
  recordings (owner's choice), update `Examples/Forest/NOTICE.md` and `docs/tools/forest.md`.
- **Editor (Music mode):** delete the built-in ZzFX instrument (`ZzfxInstrument`, `ZzfxVoiceBank`), the sound designer
  and `ZzfxStreamInspector`; songs use the wavetable synth and VST3. Re-voice the engine Demo's `adaptive_theme.mfsong`
  before it is re-baked.

## Open questions

- Does the Sonniss GDC bundle licence allow committing its files to a public repo and shipping them in the Demo zip?
  If not, the Demo uses Kenney only. Owner reads the licence (the page blocks scripts).
- Can SoundFlow 1.4.2 components render offline without an `AudioEngine` device, or does `mfe sfx` need the miniaudio
  null device? Answered in phase 2 by a spike; if neither works, the recipes use the same maths without SoundFlow.
- Should the Demo show `mfe sfx` output anywhere (for example the Audio 2D panel), or keep recordings only? Owner.

## Changes from the proposal

- **Loading old files needed a loader change.** The resource table kept `ZzfxStream` as a `MissingResource`, but a typed
  member referencing it (`AudioPlayer.Stream`) failed the whole load ("Resource '…' is a MissingResource, not a
  AudioStream"). `Codecs.ResourceCodec` now leaves such a member empty; the table's warning still names the file. This
  applies to every unknown resource type, not only `ZzfxStream`.
- **`demo_loop.mfsong` and `demo_loop.ogg` stay.** The Sound FX scene was their only Demo user, but the editor's README
  QA script opens the song.
- **`mfe sfx` reuses the engine's `NullAudioEngine`** (`InternalsVisibleTo` `mfe`) and makes its noise with a seeded
  `SoundComponent`: SoundFlow's noise oscillator cannot be seeded, so its output would differ on every render. The
  offline-render open question is answered: SoundFlow components render without a device.
- **Both phases shipped in one PR**, at the owner's request.
- **Answered open question:** the Demo uses Kenney only (Interface Sounds 1.0, CC0); the Sonniss licence was not
  checked, so no Sonniss files are committed.

## Related

- [ADR 0143](../../memory/decisions/0143-zzfx-sound-generator.md) — ZzFX as the engine's sound generator (to be
  superseded)
- [ADR 0162](../../memory/decisions/0162-procedural-forest-audio.md) — procedural Forest audio (birds from ZzFX)
- [ADR 0290](../../memory/decisions/0290-game-pulled-engine-scope.md) — engine scope
- [Audio](../audio/audio.md), [Demo](../tools/demo.md), [Adaptive music](../audio/adaptive-music.md)
- [Editor phase-out](editor-phase-out.md) — Music mode moves to its own app
