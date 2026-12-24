# ADR 0434 — A running game answers questions

- **Date:** 2026-12-25
- **Status:** accepted
- **Docs:** docs/tools/debug-link.md, docs/proposals/agent-tooling.md

## Context

Step A3 (#423). A run report says that something went wrong at frame 312. To find out why, an agent had to add log lines, build and run again. The editor's link to Play streams a scene to a window; it cannot
hold a game or change it.

## Decision

- **JSON-RPC 2.0, one message a line, on a loopback port.** `nc` and five lines of any language can speak it. The editor link's binary frames are made for pictures and stay the editor's; the two share nothing but the
  world they read.
- **One request per call of `mfe debug`.** An agent works with shell commands. The connection is made again each time, so a held game stays held without one.
- **An assembly of its own, `MainframeEngine.DevTools`, in Debug builds only.** The engine finds it by name, so an export has no code that opens a port, whatever its command line says. The in-game editor will live
  there too.
- **A token for each run, beside its report.** A web page can send bytes to a local port, so listening on loopback is not enough.
- **Holding is not pausing.** `SceneTree.Paused` belongs to the game: menus run in it. A held game runs nothing, and a replay that was held has the hashes of one that was not.
- **Answers come from the main thread, between frames.** No lock is needed in the world, and an answer is never half of a tick.
- **Fields are named and written as in scene files.** What `inspect.set` takes can be pasted into the scene.

## Consequences

- A field that is not saved can be read but not set.
- A game that hangs in a frame does not answer; `--timeout` ends it.
- `inspect.set` is not recorded, so a session that used it does not replay.
