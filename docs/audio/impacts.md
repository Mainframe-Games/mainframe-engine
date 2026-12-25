# Impact sounds

An `ImpactSound` is the sound of something that is hit, made while it plays: it rings with the tones of its material and clicks where it is touched. A harder hit is louder and brighter, a
larger object sounds lower and rings for longer, and no two hits are the same. One sound of wood does for every crate of a game, without a recording
([ADR 0315](../../memory/decisions/0315-procedural-sound-in-the-runtime.md), [ADR 0418](../../memory/decisions/0418-hits-ring-with-the-tones-of-their-material.md)).

## Bodies that sound

`ImpactSounds` beside a `Body3D` is all there is to add; there is no system. One of the two bodies has to report its contacts:

```csharp
var wood = ResourceHandle.Of(ImpactSound.Of(ImpactMaterial.Wood));

commands.Spawn(new LocalTransform(place), new Body3D(mass: 20f) { ReportsContacts = true }, new Collider3D(box), new BodyVelocity3D(),
    new ImpactSounds(wood));
```

- Each frame the `AudioServer` reads the [`ContactBegan`](../physics/physics.md#contacts-and-triggers-of-entities) events. Of the two bodies, each that has `ImpactSounds` sounds, where they touch: a barrel that
  falls on a metal floor gives two sounds.
- The force is the `Impulse` of the contact, the size comes from the collider (`Size` sets another), and where it is hit from the distance to its middle.
- Slower than `MinSpeed` (0.3 m/s) they touch without a sound. After a hit, a body is quiet for 50 ms.
- What nobody would hear takes no voice. When many crates fall at once, the bus drops the quietest as it does with [any other sound](audio.md#virtual-voices), and a [wall](audio.md#sounds-behind-walls) muffles them.
- It is for 3D. A 2D game reads the events itself and calls `PlayImpact`; the impulse there is in kg pixels/s.

## Scraping and rolling

A body with `ImpactSounds` is also heard while it slides or rolls over another, with the same tones ([ADR 0421](../../memory/decisions/0421-what-scrapes-keeps-its-tones-ringing.md)). There is nothing to add.

- **A scrape** is as fast as the two surfaces go past each other, **a roll** as fast as the body moves without scraping. Faster is louder and brighter, and a roll is quieter and duller than a scrape.
- The load is the weight of the lighter of the two. A crate of 20 kg that scrapes at 1 m/s is as loud as a hit of 0.5 kg m/s on it.
- Each body has one voice, for the loudest of what it touches. It fades when the body leaves the ground for more than 0.12 s or comes to rest: slower than 0.1 m/s nothing is heard.
- `SlideVolumeDb` makes it louder or quieter than the hits; −80 turns it off.

A game that knows better than the physics, or is in 2D, plays it itself:

```csharp
var sledge = audio.PlaySlide(wood, new SlideMotion(scrape: 0f, load: 800f), position: place);
audio.SetSlide(sledge, new SlideMotion(speed, load: 800f), place);   // each frame
audio.Stop(sledge);
```

## Any other hit

A sword or a bullet:

```csharp
audio.PlayImpact(metal, new ImpactHit(impulse: 6f) { Size = 0.9f, Edge = 1f }, position: tip);
```

`Edge` is where it is hit: 0 in the middle, where every other tone hardly rings, 1 at an edge, where all do. An `ImpactSound` is also an `AudioStream`; played as one, it is a hit of `FullImpulse`.

## Footsteps

A [`Walker`](../animation/entities.md#walking) with `Footsteps` is heard when a foot comes down, with the sound of what is under it ([ADR 0419](../../memory/decisions/0419-steps-sound-as-the-ground-does.md)):

```csharp
var boots = ResourceHandle.Of(new StepSounds
{
    Surfaces =
    [
        new StepSurface("dirt", dirt),                                          // also for ground that has no tag, or another
        new StepSurface("wood", ImpactSound.Of(ImpactMaterial.Wood, size: 1f)),
        new StepSurface("gravel", gravel) { VolumeDb = -6f },                   // a GranularSound with a Duration of 0.1 s
    ],
});

world.Add(hero, new Footsteps(boots) { Weight = 90f });
world.Add(bridge, new SurfaceTag("wood"));                                      // beside its Body3D
```

- **The ground** is a body with a `SurfaceTag`, on it or on a parent, or a terrain: there it is the `Tag` of the strongest layer (`TerrainLayer`, `TerrainSurface`), and `water` where it is under water. A ray of 0.6 m finds it, one for each step.
- **Hard ground** is an `ImpactSound`, struck harder the faster and the heavier the walker is. **Soft ground** is a short `GranularSound`; its parameters `speed` (m/s) and `weight` (kg) are set where it has them. Recordings work too, louder with the speed.
- What walks on animation clips calls `audio.PlayStep(entity, foot, speed)` when a foot comes down; it needs `Footsteps` as well.

## Making one

It is written in code or as a `.mfres`.

| `ImpactSound` | |
|---|---|
| `Material` | `Wood`, `Metal`, `Glass`, `Stone`, `Plastic`, `Ceramic` or `Flesh`: the tones, the click and the brightness |
| `Size` | The largest side in metres, for hits that do not say. Twice the size is an octave lower and rings twice as long |
| `FullImpulse` | The impulse in kg m/s of a hit at full volume. At a tenth it is 15 dB quieter; nothing is more than 6 dB louder, only brighter. A mass of 5 kg that falls from 20 cm has 10 |
| `Modes`, `ModesSize` | Its own tones (frequency, seconds to −60 dB, gain) instead of the material's, up to 32, and the size of the object they were measured on |
| `Click`, `BrightnessHz` | With `Modes`: how loud the click is, and above which frequency a hit of `FullImpulse` has less and less |
| `Seed` | Each hit is up to 2 % higher or lower, and each tone a little louder or quieter. With a seed all hits are alike |

After a change in code, call `Rebuild`.

## From a recording

`mfe sfx fit` finds the tones of an object in the recording of one hit and writes an `ImpactSound` with them:

```bash
mfe sfx fit pan.wav -o Assets/Audio/Impacts/Pan.mfres --size 0.3 --impulse 2
mfe sfx render Assets/Audio/Impacts/Pan.mfres -o /tmp/pan.wav --impulse 0.5 --size 0.6    # to listen to it
```

| Option | Meaning |
|---|---|
| `--size` | The largest side in metres of what was hit (1). The game's objects of other sizes sound lower or higher from there |
| `--impulse` | How hard the hit was, in kg m/s (10): it becomes `FullImpulse` |
| `--modes` | The most tones, up to 32. Fewer sound plainer |

[Studio](daw.md#sounds) does the same with **From a Recording…**, shows the tones, and lets you change and hit them.

It prints how much of the hit the tones have. Below 70 % there is more noise, room or a second hit in the recording than tones, or the object does not ring; the material presets do better then.
Record one hit, close and in a dead room, near an edge of an object that hangs free or lies on foam. What damps it in the game, damp in the recording. The file is not needed afterwards.

`ModeFit` (in `MainframeEngine.Studio`) takes the strongest peak of the spectrum, finds the frequency, decay and strength that explain most of the recording around it by least squares, subtracts that tone, and starts again with what is left until only noise is. Tones close to each other are matched anew after each one that is found.

## How it works

`ModalSource` runs on the audio thread, on the same voices as any other sound. A tone is a point that turns around a shrinking circle; four are worked out at once. Each ends when it is 70 dB below full volume, the
sound with the last one. The click is noise that dies away within milliseconds. For a scrape, `SlideSource` drives the same tones with noise, and they ring for a third as long because the ground damps them. A hit is short or long as it was light or heavy: its brightness goes with the square root of the impulse.

32 tones cost 12 µs of each 10 ms block in the cloud (`MixBlock480FramesImpact`), and 24 µs while they scrape (`MixBlock480FramesSlide`). Nothing allocates after the first hit on a voice.
