---
summary: >-
  Console and file log lines put the source before the level, pad both tags into columns, and the console shows
  `⚙ Engine` / `◆ Game`; the crash uploader reads the new file lines and the old ones.
---

# 2026-12-09: Log line columns

Branch `feature/log-columns`. No plan (small change).

## What changed

- Console (`ConsoleLogSink`): `[08:48:19.944] ⚙ Engine [Debug] Vulkan: …` / `◆ Game   [INFO]  Net: …`. The source
  tag (purple engine, green game) comes before the level; both are padded so messages start in one column. Redirected
  output, or a console whose encoding is not UTF-8, prints `[Engine] ` / `[Game]   ` instead of the symbols.
- File and crash-bundle lines (`LogEntry.AppendTo`): `[2026-12-08T19:48:19.944Z] [Engine] [Debug] Vulkan: …`, same
  order and padding, UTC timestamp in brackets. New `LogEntry.SourceLabel` and `LogEntry.LevelLabel` hold the padded
  tags; `LogEntryFormat.AppendSourceAndCategory` is gone (no other caller).
- `SentryEnvelope.Breadcrumbs` parses both the new line and the old `2026-…Z [WARN] engine Audio: …` one, so crash
  bundles written before the change still give breadcrumbs. Breadcrumb categories stay lowercase (`engine.Audio`).
- `docs/design/project-and-gamehost.md` shows both formats.

## Decisions

- `Log.SourceTag` stays lowercase (`engine`/`game`): the editor's Output panel uses it for categories.
- The file keeps text tags and the full UTC date; symbols are a terminal-only nicety.
- Emoji and Nerd Font glyphs were previewed and rejected: emoji ignore the tag colour and vary in width, Nerd Font
  glyphs are boxes without that font.

## Dead ends

- None.

## Verified

- `just build`, the Release `-warnaserror` build, `just test` (3965 passed), `just format-check`, `just shaders-check`.
- `CrashUploadTests` parses a log with one new-format line and one old-format line.
- `just demo --max-frames 120 --hidden` in a terminal: aligned `⚙ Engine` lines; `MainframeDemo.log` shows the
  bracketed text layout.

## Not verified

- `just test-render`: no rendering code changed.
- A Windows console (the UTF-8 check that falls back to text tags).
- The `◆ Game` line in a real game run (the Demo logs nothing from game code at startup); unit tests cover the text.

## State changes

- None.

## Next

- None.
