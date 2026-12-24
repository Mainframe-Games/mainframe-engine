---
name: verify-game
description: Use when fixing a bug in a Mainframe Engine game, or when a change to one has to be proven to work. Reproduces it with a recording, finds the cause in the running game, fixes it and leaves a scenario that would catch it again.
---

# Fix a bug in a game, and prove it

Do not start with the code. Make the bug happen on command first; then every later step has something to check against.

`mfe` below is `.mainframe/mfe` in a game's folder (written by `dotnet build`; `.mainframe\mfe` on Windows), or `just mfe … --project <game>` in the engine repository.

## 1. Make it happen

Write the shortest input that shows it, as `Tests/Scenarios/<bug>.mfinput`. The first line names the scene; each other line is an action of `project.mfproj` at a tick (60 a second):

```
{"format":1,"project":"MyGame","scene":"Assets/Scenes/Main.mfscene","fixedFps":60,"seed":1}
{"tick":10,"action":"drop","hold":2}
```

A person who can show it records it instead: `dotnet run --project <game>.Desktop -- --record-input <bug>.mfinput`.

```bash
mfe run --replay-input Tests/Scenarios/<bug>.mfinput --frames 300 --screenshot-at 60,300
```

Look at the pictures and the errors. The same file and seed give the same game each time. If it does not happen, change the input or the seed; do not guess at a fix.

## 2. Find the cause

Hold the game just before it goes wrong, and step:

```bash
mfe run --replay-input Tests/Scenarios/<bug>.mfinput --debug-port 0 --frames 0 &
mfe debug --wait 60 run.pause
mfe debug run.step 100
mfe debug inspect.get <entity>                    # is the data wrong already?
mfe debug ecs.systems component=<Component>       # who writes it, and in what order
mfe debug run.quit
```

- Data that is right at one tick and wrong at the next was written by one of the systems that `ecs.systems` names.
- An entity a system should visit and does not: compare its components (`inspect.get`) with what the system reads, `with` and `without`.
- `inspect.set` tries a fix before there is one: does the game go on right with the right value?
- It worked before: `mfe replay bisect <bug>.mfinput --against <checkout of the version that worked>` names the first tick, entity and field that differ.

## 3. Leave a test

Before the fix, make it fail. Put `RunReport.Check("<what must be true>", …)` where the game knows it, and add `Tests/Scenarios/<bug>.mfscenario.json`:

```json
{
  "format": 1,
  "description": "<what went wrong, in a sentence>",
  "replayInput": "<bug>.mfinput",
  "frames": 300,
  "checks": ["<what must be true>"],
  "headless": true
}
```

`mfe test <bug>` must fail now, for the reason you found. For something that can only be seen, leave `headless` out and name `screenshots`.

## 4. Fix it, and prove it

1. Fix the cause, not the place where it shows.
2. `mfe test`: the new scenario passes, and so do all others.
3. `mfe run --replay-input … --screenshot-at …` as in step 1, and look at the pictures again.
4. Code that runs each frame: `mfe run --configuration Release --fail-on alloc`.

In the pull request: the cause in a sentence, the scenario, and the output of `mfe test` before and after. If a step could not be run (no GPU, no display), say which.
