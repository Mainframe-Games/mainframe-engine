# Studio: the synth

`WavetableSynth` is the instrument of [Studio](studio.md)'s songs: two wavetable oscillators with unison and warps, a sub and
noise, two filters, four envelopes, four LFOs, a modulation matrix and a chain of effects. Code:
`MainframeEngine.Studio/Src/Synth/`.

The editing thread does all that allocates. It reads the patch, builds wavetables on a worker, compiles the matrix into flat
arrays and publishes an immutable `SynthProgram`, or only new values when only a knob moved. The render thread picks them up
at its next block and allocates nothing.

## The patch

The sound is in the track's `instrument`:

```json
{
  "id": "t2", "name": "Pad", "kind": "instrument",
  "instrument": {
    "builtin": "wavetable",
    "preset": "res_9c1…",
    "patch": {
      "version": 1,
      "params": {
        "a.on": 1, "a.level": 0.72, "a.wt_pos": 0.31, "a.warp_mode": 2, "a.warp": 0.4,
        "a.unison": 7, "a.detune": 0.22, "a.blend": 0.65, "a.width": 0.9, "a.random": 1,
        "b.on": 1, "b.octave": -1, "b.level": 0.5,
        "f1.type": 1, "f1.cutoff": 1800, "f1.reso": 0.25, "f1.keytrack": 0.5,
        "env1.attack": 0.02, "env1.release": 1.4, "env2.decay": 0.6, "env2.sustain": 0,
        "lfo1.sync": 1, "lfo1.division": 7,
        "voice.polyphony": 8, "voice.glide": 0
      },
      "tables": {
        "a": { "source": "factory:analog/saw-pwm" },
        "b": { "source": "aud_51e…", "frameSize": 2048 }
      },
      "lfoShapes": [ { "points": [[0, 0, 0], [0.25, 1, 0.4], [1, 0, -0.3]] }, null, null, null ],
      "macros": ["Brightness", "Motion", "Space", "Width"],
      "matrix": [
        { "source": "env2", "target": "f1.cutoff", "amount": 0.45 },
        { "source": "lfo1", "target": "a.wt_pos", "amount": 0.2, "bipolar": true },
        { "source": "velocity", "target": "env1.level", "amount": 0.3, "aux": "macro1" }
      ],
      "fx": [
        { "builtin": "chorus", "params": { "mix": 0.3 } },
        { "builtin": "reverb", "params": { "size": 0.7, "mix": 0.25 }, "bypass": false }
      ]
    }
  },
  "clips": []
}
```

- **`params`** follows the rule of the [effects](studio-effects.md): one float per parameter id, defaults for missing ids,
  out-of-range values clamped, unknown ids kept. Choices and toggles are stored as their index, so choice lists are
  append-only (a new filter type goes at the end).
- **`tables`** names each oscillator's wavetable: `factory:<set>/<name>` (generated, never stored) or a project `.wav`
  by UID. `frameSize` overrides the frame
  size for files without a `clm ` chunk. A missing file plays the default table and sets the track status
  ("missing wavetable: …").
- **`lfoShapes`** holds only drawn shapes (`[x, y, curve]` points, x and y in 0–1, curve in −1…1 bends the segment
  that ends at the point); built-in shapes are a parameter.
- **`matrix`** entries are `source`, `target` (a parameter id), `amount` (−1…1, in the target's *normalized* range),
  optional `bipolar` (maps the source 0…1 to −1…1), optional `aux` source that scales the route. Up to 32 routes.
- **`fx`** is a chain of the built-in effects, written as on a track.
- **`preset`** remembers which preset the patch came from.
- **Undo:** each edit is a method of `SongDocument`: `SetSynthParam`, `SetSynthParams`, `SetSynthTable`, `AddModRoute`,
  `SetLfoShape`, `SetSynthFx` and so on.

### Parameters

All ids, ranges and curves are `BuiltinParam`s in one registry (`SynthParams`). `X` stands for `a` or `b`; `n` for 1–4.

| Section | Parameters (id: range, default) |
|---|---|
| Oscillator A/B | `X.on` · `X.level` 0–1 (0.75) · `X.pan` −1…1 · `X.octave` −4…4 · `X.semi` −12…12 · `X.fine` −100…100 ct · `X.coarse` −48…48 st (continuous, a mod target) · `X.wt_pos` 0–1 · `X.frame_mode` smooth/step · `X.warp_mode` off, sync, bend+, bend−, PWM, mirror, FM, AM, RM · `X.warp` 0–1 · `X.unison` 1–16 · `X.detune` 0–1 (0.25) · `X.range` 0–48 st (2) · `X.blend` 0–1 (0.75) · `X.width` 0–1 (1) · `X.phase` 0–360° · `X.random` 0–1 · `X.retrigger` · `X.to_f1`, `X.to_f2` (both off = straight to the amp) · `X.hq` (2× oversampling) |
| Sub | `sub.on` · `sub.shape` sine/triangle/saw/square · `sub.octave` −2…0 relative to osc A · `sub.level` · `sub.pan` · `sub.to_f1`, `sub.to_f2` |
| Noise | `noise.on` · `noise.type` white, pink, brown, crackle, sample-and-hold · `noise.color` −1…1 (tilt) · `noise.rate` (S&H, key-tracked) · `noise.level` · `noise.pan` · `noise.to_f1`, `noise.to_f2` |
| Filter 1/2 | `fN.on` · `fN.type` LP12, LP24, HP12, HP24, BP12, BP24, notch, peak, ladder LP24, comb+, comb−, formant · `fN.cutoff` 20 Hz–20 kHz (log) · `fN.reso` 0–1 · `fN.drive` 0–24 dB · `fN.keytrack` 0–1 · `fN.mix` 0–1 · `filter.routing` serial/parallel |
| Envelope 1–4 | `envn.delay` · `envn.attack` · `envn.hold` · `envn.decay` (0–30 s, log) · `envn.sustain` 0–1 · `envn.release` 0–30 s · `envn.attack_curve`, `envn.decay_curve`, `envn.release_curve` −1…1 · `env1.level` (amp, 0–1) |
| LFO 1–4 | `lfon.shape` sine, triangle, saw up, saw down, square, sample-and-hold, smooth random, drawn · `lfon.rate` 0.01–100 Hz (log) · `lfon.sync` · `lfon.division` (`NoteDivision`: 8 bars … 1/64, dotted, triplet) · `lfon.mode` free, retrigger, envelope (one-shot) · `lfon.global` · `lfon.delay` · `lfon.rise` · `lfon.phase` · `lfon.smooth` |
| Voicing | `voice.polyphony` 1–32 (8) · `voice.mode` poly, mono, legato · `voice.glide` 0–5 s · `voice.glide_mode` always/legato · `voice.bend_range` 0–24 st (2) |
| Macros, master | `macro1`…`macro4` 0–1 · `master.volume` −60…+6 dB · `master.pan` |

**Mod sources:** `env1`–`env4`, `lfo1`–`lfo4`, `velocity`, `note` (key 0–127 → 0–1), `random` (per note-on),
`macro1`–`macro4`, `modwheel`, `aftertouch`, `pitchbend`. Every source outputs 0…1 (pitch bend −1…1); a route's `bipolar` maps 0…1 to −1…1. **Targets** are the
continuous parameters above (not choices or toggles), including `env1.level` (velocity → amp) and LFO rates.

## Voice architecture and DSP

```mermaid
flowchart LR
    A["Osc A<br/>unison ×1–16"] --> R{"routing<br/>F1 · F2 · both · direct"}
    B["Osc B<br/>unison ×1–16"] --> R
    S["Sub"] --> R
    N["Noise"] --> R
    B -. "FM / AM / RM" .-> A
    R --> F1["Filter 1"] --> F2["Filter 2"]
    R --> F2
    F1 -. "parallel" .-> Amp
    F2 --> Amp["Amp<br/>Env 1 × velocity × level"]
    R -- "direct" --> Amp
    Amp --> Sum(("Σ voices")) --> FX["FX rack"] --> M["master volume / pan"]
```

Per voice: oscillator A and B (each a unison stack), sub and noise → each source to filter 1, filter 2, both or
straight to the amp → filters (serial: F1 into F2; parallel: summed) → amp (envelope 1 × velocity route × level) →
stereo sum. All voices sum into the instrument bus → FX rack → master volume/pan → the track buffer (added, as
`IInstrument.Process` requires).

### Wavetables: band-limited mip-maps

A **wavetable** is 1–256 frames of 2048 samples, one cycle each. The cache turns it into a **mip-mapped** table on a
worker thread when first used (`WavetableCache`, keyed by source + frame size, shared by every track and both
oscillators; release by reference count when no program uses it):

1. Per frame: remove DC, real FFT (2048 points: a small radix-2 `Fft` in `Synth/Dsp/`, no package), keep bins 1…1024.
2. **Level L = 0…10** keeps harmonics `1 … H_L` with `H_L = 1024 >> L`, inverse-FFT into `N_L = clamp(8·H_L, 128,
   4096)` samples. A 256-frame table is about 13 MB. With 4 samples per top harmonic instead of 8, the read below folded
   images back at about −50 dB.
3. Each level keeps a 3-sample guard at both ends so the 4-point read never wraps.

**Choosing the level.** Aliases that fold back above 20 kHz are inaudible, so a harmonic may go up to
`F_max = max(fs − 20 kHz, fs / 2)` (28 kHz at 48 kHz, 24.1 kHz at 44.1 kHz) instead of Nyquist. For a playback
frequency `f` the level is the smallest `L` with `H_L · f ≤ F_max`:

```
L = clamp(ceil(log2(1024 · f / F_max)), 0, 10)
```

So nothing audible ever aliases, and the worst case (just above a level boundary) still keeps harmonics up to
`F_max / 2` (14 kHz at 48 kHz). `f` is the oscillator's highest effective frequency in the block: the note with pitch
modulation and glide, times the unison voice's detune, times the sync ratio for sync warp. The level is chosen **once
per voice per control step** (below); when it changes, the oscillator reads both levels and crossfades over that step,
so sweeping a note across a boundary does not click.

**Reading.** Each unison voice has a 32-bit unsigned phase accumulator (wraps for free, identical on every CPU; the
increment is `round(f / fs · 2³²)`). The index into a level of length `N_L = 2^k` is `phase >> (32 − k)`, the fraction
the remaining bits. Samples are read with a 4-point, 3rd-order Hermite interpolator (two frames → 8 reads), which at
8 samples per period of the highest harmonic keeps interpolation images under −70 dB for every note from A0 to C8.

**Frame position.** `wt_pos` (0–1, modulated) selects a fractional frame `p = wt_pos · (frames − 1)`. *Smooth* mode
crossfades frames ⌊p⌋ and ⌊p⌋+1 linearly; *step* plays ⌊p + 0.5⌋ (a stepped, digital sound).

### Warp modes

One warp per oscillator, with amount `a` in 0–1. Warps reshape the phase `φ` (0…1) before the table read, or combine
the output with the other oscillator. `φ_w` is the phase actually read; `y_A`, `y_B` are the oscillators' outputs.

| Mode | Math | Notes |
|---|---|---|
| Sync (windowed) | `r = 2^(4a)` (1–16×); `φ_w = frac(φ · r)`; output × `w(φ) = sin(π·φ)^0.5` blended in by `a` | the window hides the reset discontinuity; the level is chosen for `f · r` |
| Bend+ / Bend− | `φ_w = φ^γ`, `γ = 2^(−3a)` (bend+) or `2^(3a)` (bend−) | squeezes the cycle toward its start or end; `a = 0` is the identity |
| PWM | `w = 1 − 0.98a`; `φ_w = φ / w` for `φ < w`, else the output is 0 | the cycle plays in the first `w` of the period |
| Mirror | `m = 2φ` for `φ < ½`, else `2 − 2φ`; output `(1 − a)·y(φ) + a·y(m)` | forward then backward in each period |
| FM (from the other osc) | `φ_w = frac(φ + I · y_other)`, `I = 4a` (cycles) | phase modulation: through-zero, pitch-stable; `hq` 2× oversamples it |
| AM | `y = y_A · ((1 − a) + a · (0.5 + 0.5 y_B))` | |
| RM | `y = y_A · ((1 − a) + a · y_B)` | |

FM, AM and RM read the other oscillator's sample for the same unison voice index (`i mod unisonOther`). When A and B
modulate each other, B uses A's previous sample (a one-sample feedback path; no cycle). FM and hard sync create
partials the mip level cannot remove; `X.hq` runs that oscillator at 2× and is off by
default.

### Unison

For `N` voices, voice `i` has a position `u_i = −1 + 2i/(N − 1)` (0 when `N = 1`):

- **Detune:** `cents_i = u_i · detune · range · 100`; `range` is `X.range` semitones (2 by default, so detune 1.0 is
  ±2 semitones at the outer voices).
- **Blend:** the centre voice (the two centre voices when `N` is even) has gain `1 − blend`, the others `blend`; the
  stack is then scaled by `1 / sqrt(Σ g_i²)` over both channels, so loudness stays steady as `N` or blend change (detuned voices are
  uncorrelated, so their power adds).
- **Width:** voice `i` pans to `u_i · width` with the equal-power law (`AudioMath.PanGains`), so pitch spreads across
  the stereo field and `width = 0` is mono.
- **Phase:** at note-on each voice starts at `phase + random · ρ_i` (ρ uniform in 0–1, from the voice's RNG); with
  `retrigger` off the oscillator is free-running (phase continues from the voice slot's last note).
- **Determinism:** each voice's RNG (xorshift32) is seeded from the note's start frame, pitch and unison index, so an
  offline render of the same song is bit-identical every time and on every machine with the same floating-point mode.

### Sub and noise

- **Sub:** sine, triangle, saw or square, one or two octaves below oscillator A (or at its pitch), band-limited with a
  small built-in factory table through the same mip-map reader. No unison.
- **Noise:** white (xorshift), pink (Paul Kellet's 7-pole filter), brown (leaky integrator), crackle (sparse random
  impulses) and sample-and-hold (rate key-tracked), with a tilt `color` (a one-pole shelf). Stereo: two independent
  generators panned by `noise.pan`.

### Filters

Two filters per voice, stereo (unison width makes the voice stereo before the filter):

| Type | Implementation |
|---|---|
| LP/HP/BP 12, notch, peak | `Svf` (TPT, Zavalishin), one stage; Butterworth at zero resonance |
| LP/HP/BP 24 | two cascaded `Svf` stages; resonance on the second |
| Ladder LP24 | a TPT 4-pole ladder with a `tanh` stage per pole (drive and resonance interact like the analog circuit); self-oscillates at `reso` 1, bounded by the nonlinearity |
| Comb+ / Comb− | a delay of `1 / cutoff` seconds (`DelayLine`, Hermite), feedback `±0.98·reso`, damping in the loop |
| Formant | three parallel band-passes at vowel formants (A–E–I–O–U table), `cutoff` morphs along the vowels, `reso` is the bandwidth |

- **Drive** is `tanh(g·x)/tanh(g)` before the filter, `g` from 0–24 dB.
- **Key tracking:** `cutoff · 2^(keytrack · (note − 60) / 12)`.
- **Coefficients** (`g = tan(π·fc/fs)`) change once per control step; `fc` is clamped to `0.49·fs`.
- **Routing:** serial (F1 → F2; sources routed only to F2 skip F1) or parallel (F1 + F2). `mix` crossfades dry/wet per
  filter.

### Envelopes

Delay → attack → hold → decay → sustain → release; times 0–30 s on a log curve (the knob's middle is ~0.3 s). Each
curved segment maps its progress `x` (0…1) through `s(x) = (e^{kx} − 1)/(e^k − 1)` with `k = 6c` for curve `c ∈ [−1,
1]` (`c = 0`: linear). Attack defaults to slightly convex, decay and release to exponential-like (`c = −0.6`).
A note-off during attack or decay releases from the *current* level (no jump); a retriggered voice restarts the attack
from its current level, not from zero. Envelope 1 drives the amp; a voice is freed when envelope 1 finishes its
release (below −96 dB).

### LFOs

Built-in shapes or a **drawn** shape (up to 64 points with curved segments) baked by the editing thread into a 1024-entry
table. Rate in Hz or tempo-synced through `NoteDivision`; *free* LFOs (per voice, phase continues),
*retrigger* (restart at `phase` on each note-on) and *envelope* (one cycle, then hold the last value). A **global**
LFO runs once per instrument; when synced and the song is playing, its phase is derived from the song position
(`EffectContext.PositionFrames`), so it lands on the same beat in every playback and in renders. `delay` and `rise`
fade it in; `smooth` low-passes the output (useful on S&H).

### Mod matrix: control rate and smoothing

Modulation is evaluated at a **control rate of one step per 16 frames** (3 kHz at 48 kHz), the usual split between
cost and accuracy:

1. At each control step, per voice: advance envelopes and per-voice LFOs to the step's end, read the global sources
   (global LFOs, macros, controllers), and evaluate the compiled routes.
2. For each modulated target: `v_norm = clamp(base_norm + Σ amount_r · s_r · aux_r, 0, 1)`, then `BuiltinParam`
   denormalizes it. Working in normalized space means a cutoff route moves in octaves (the log curve) and a level route
   in linear gain, with the same amount semantics everywhere.
3. Audio-rate consumers (pitch → phase increment, level, pan, wavetable position, warp amount, filter coefficients)
   ramp **linearly across the 16 frames** from the previous step's value, so a 0 ms attack is a 0.33 ms ramp and
   nothing zippers.

The routes are compiled on the editing thread into flat arrays (`ModRoute { short Source, Target, Aux; float Amount;
bool Bipolar }`, sorted by target) with per-voice source values in a `float[voices, sources]` block, so evaluation is a
tight loop with no lookups. A per-voice source routed to a global target (`master.volume`)
uses the most recently started voice. Pitch modulation is summed in semitones before one `exp2` per voice per step.

**Base-value smoothing.** Knob changes, preset loads and undo arrive as new base values; each continuous parameter
glides to its new base with a 20 ms `LinearRamp`, so a knob drag on a playing note is click-free. Choices
and toggles switch at the next note-on for voice structure (`unison`, `warp_mode`); a new filter type
resets that filter.

### Voice management

- **Poly:** up to `voice.polyphony` voices (1–32). Stealing order: the oldest released voice, then the oldest held
  voice; a stolen voice fades out over 3 ms in a reserved *tail* slot (polyphony + 4 slots are allocated) while the
  new note starts at once.
- **Mono / legato:** one voice, last-note priority with a held-note stack (returning to a still-held note on
  release). Legato does not retrigger envelopes or LFOs on overlapping notes.
- **Glide:** constant-time portamento in pitch (semitones), `always` or only between overlapping notes.
- `AllNotesOff` (stop, seek) releases every voice over 5 ms.

## Wavetables

`FactoryWavetables` makes 16 tables from code at first use, in five sets: basic, analog, harmonic, formant and digital. None is
stored in the repository or in a song.

### `.wav` import

A project's `.wav` can be a wavetable. The patch names it by its UID. `WavetableWav.Import` copies a file from outside
into `Assets/Wavetables/` and gives it one.

- **Frame size** comes from the `clm ` chunk when present: its text starts with `<!>` followed by the frame size in
  decimal (`<!>2048 …`); the flags after it are ignored. Without the chunk: the `frameSize` stored in the patch
  reference, else 2048 when the sample count is a multiple of 2048, else the whole file is **one** single-cycle frame.
- Frames of another size are resampled to 2048 in the frequency domain (FFT, pad or truncate the spectrum, inverse
  FFT), so they stay band-limited.
- Channels are mixed to mono; 8/16/24/32-bit PCM and 32-bit float are read.
- At most 256 frames (the rest is dropped with a warning); each frame has its DC removed; the
  table is peak-normalized as a whole (not per frame, so a quiet frame stays quiet).
- Malformed files (no `fmt `/`data`, zero frames) are refused with a message; the oscillator keeps its table.

## Presets

- `FactoryPresets` has 39: basses, leads, pads, plucks, keys and effects.
- A project's own are `.mfres` files of the engine's type `WavetablePreset` in `Assets/Presets/Wavetable/`, listed by
  `SynthPresets`. Loading one is one undo step.

## Cost

One block of 256 frames (5.33 ms at 48 kHz) on Apple silicon, Release, before the move:

| Sound | Time | Share of a core |
|---|---|---|
| Init: one oscillator | 11.5 µs | 0.2 % |
| Lead: two oscillators, four unison voices, two filters | 24.7 µs | 0.5 % |
| Supersaw pad: 8 voices of 2 × 7 | 216 µs | 4.0 % |
| Worst case: 16 voices of 2 × 16, ladder filter, four effects | 1.04 ms | 19.5 % |
