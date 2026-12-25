# ADR 0442 — New code takes over the running world

- **Date:** 2026-12-25
- **Status:** accepted
- **Docs:** docs/tools/code-reload.md, docs/proposals/upgrade-path.md

## Context

Step U6 (#435). The plan was .NET Hot Reload for edits of method bodies, and for the rest a reload that saves the world with the component codecs, swaps the game's assembly and loads the world again.

.NET Hot Reload attaches to a game and works with the generators. But it needs `dotnet watch` or an IDE around the game, which an agent that drives `mfe debug` does not have, and it refuses changes to a struct.

## Decision

- **Components are converted in place, not saved and loaded.** A saved world leaves out what has no codec: private fields, non-serialized components, the order of entities, change ticks, physics bodies and whatever the game's objects
  refer to. Everything that is not the game's own type now simply stays. The state hash is the proof: a reload with the same code must not change how a scene goes on.
- **Everything the game made is followed, by reflection.** Its objects, handlers and lambdas refer to old types. The alternative, running the game's setup again, would set up a second time in a world that has been played in.
- **Setup does not run again.** Only its author knows what of it can be repeated.
- **For static fields the new code wins, and what it leaves empty takes the old value.** Otherwise either a changed constant would have no effect or every cache would be lost.
- **Plan first, then commit.** All conversions are prepared before the first change to the world, so a reload that cannot work leaves the game as it was.
- **Fields go by name.** So does the serializer. A component with a higher `SerializedVersion` goes through its migrations.
- **The game is built with `dotnet build`,** without the projects it refers to, and read from `obj/`. Hosting the compiler would be faster, but would be a second build that can differ from the real one, and a new package.
- **On demand by default, on save with `--watch-code`.** Assets reload in every Debug build, but a build at each save takes the machine from whoever is editing, and code is often saved in the middle of a change.
- **It is in `MainframeEngine.DevTools`**, as asset reload is (ADR 0441).

The generated systems name their fields after the parameter, its kind and its type, not after its place. .NET Hot Reload can add a field, but cannot change the type of one. With names by place it refused every new parameter
that was not the last.

## Consequences

- `GameAssemblyLoader` is not used for this: it loads one assembly for a tool, while a reload has two versions side by side for a moment.
- The swap knows the insides of `World`, `Query`, `Schedules` and the event queues. A new place in the engine that keeps values of game types by `Type` has to be made known to it, or it goes on with the old ones.
- Code in flight (an `async` method) finishes in the old version.
- After a swap, .NET Hot Reload no longer reaches what runs. The log says so.
- Tried on Linux x64 with the Demo. `dotnet watch` and the swap on macOS arm64 are not tried yet.
