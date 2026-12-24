# Upgrading to 2.0

Mainframe Engine 2.0 replaces the node tree with an entity component system (ECS). This guide takes a 1.x game to
2.0. It is written for a person or a coding agent who did not follow the 2.0 design: every entry says what changes, why,
and how to keep the game behaving the same.

2.0 is not released. Until it is, this guide holds what a game can do on 1.3 to get ready, and it grows with each 2.0
pull request.

## The path, in order

1. **Update to 1.3.** It is the last 1.x release and changes no game behaviour.
2. **Bring the files current:** run `mfe upgrade` in the project folder ([Files and formats](files.md)). It rewrites
   old `project.mfproj`, `.mfscene`, `.mfres` and `.mfmeta` files in the current format and renames the legacy file
   names. `mfe upgrade --check` lists what it would do and writes nothing.
3. **Fix the warnings that have a replacement today:** [MF2001](patterns.md#MF2001) (random numbers without the run's
   seed), [MF2008](patterns.md#MF2008) (the legacy `Engine` hooks) and [MF2009](patterns.md#MF2009) (legacy file
   names in code).
4. **Read the readiness list.** `mfe upgrade --check` also lists the `MF2002`–`MF2007` diagnostics: node patterns whose
   replacement arrives with 2.0. They are information, never warnings, and nothing has to change on 1.3. The list is the
   size of the port.
5. **Record a baseline:** `mfe upgrade baseline` saves what each scene does on 1.3 (watched values per tick, events
   and screenshots) to `upgrade/baseline/`; commit it ([Keeping the game the same](sameness.md#recording-a-baseline)).
6. **Move to 2.0:** point the package references at 2.0 and run `mfe upgrade --to 2.0` ([Converting a game](converting.md)). It converts the scenes and turns each node class
   into a component with systems to fill, so the game builds again.
7. **Port the behaviour:** fill those systems with [Node patterns in 2.0](patterns.md), and run [`mfe upgrade verify`](sameness.md#comparing-on-20) until the game matches its baseline.

## Diagnostics

Every change a game has to make has an id, `MF2xxx`. The compiler message carries the id and a link to its entry in
[Node patterns in 2.0](patterns.md), so a build message leads straight to the entry.

| Ids | Severity in 1.3 | Meaning |
|---|---|---|
| `MF2001`, `MF2008`, `MF2009` | Warning | The replacement exists in 1.3: switch now. 2.0 has no `MF2008` and `MF2009`: what they named is gone, so it is a compile error there |
| `MF2002`–`MF2007` | Info | The replacement arrives with 2.0: nothing to do yet |

Info diagnostics never fail a build, with warnings as errors too, and a command-line build does not print them. An IDE
shows them as suggestions, and `mfe upgrade --check` lists them. When a 2.0 preview ships a replacement, its rule
becomes a warning in the same pull request.

A project that is not ready to act on a warning turns it down in its `.editorconfig`:

```ini
dotnet_diagnostic.MF2008.severity = suggestion
```

## Entry format

Each entry in this guide has the same five parts:

```markdown
<a id="MF2014"></a>

### MF2014: OnPhysicsProcess becomes a FixedUpdate system

**Why:** the reason for the change.

**Before:** the 1.x code.

**After:** the 2.0 code, or what to do on 1.3.

**Automated:** what `mfe upgrade` does, and what is ported by hand.

**Sameness:** what can make the game behave differently, and how to check it.
```

The anchor is the diagnostic id, so `patterns.md#MF2014` is stable when the heading's words change.

## The Upgrade impact check

The pull request template has an `## Upgrade impact` section. CI (`build/upgrade-impact.sh`, a step of the `workflow` job)
fails a pull request that changes the public API baseline (`CompatibilitySuppressions.xml`) or a `FileFormats` version
when that section is empty and `docs/upgrade/` is untouched. `None` is a valid answer, written by hand: it says the
author looked. A pull request that changes neither passes whatever its description says.

The check reads two things: a change to `MainframeEngine/CompatibilitySuppressions.xml`, which package validation makes
a breaking API change edit, and a change under `Tests/Assets/Formats/`, where a version bump has to add its fixture
([Files and formats](files.md#adding-a-version)). Editing a description does not start a CI run: re-run the
`workflow` job after filling the section in. `build/upgrade-impact.sh --self-test` runs its passing and failing cases.

## Pages

| Page | What it covers |
|---|---|
| [Converting a game](converting.md) | `mfe upgrade --to 2.0`: what it does with scenes and code, and the worklist |
| [Node patterns in 2.0](patterns.md) | Every `MF2xxx` diagnostic, and the node-to-ECS table |
| [Files and formats](files.md) | `mfe upgrade`, the `FileFormats` table and the legacy file names |
| [Keeping the game the same](sameness.md) | What makes a run differ between versions, and how to avoid it |

A page per subsystem is added when its ECS phase lands.
