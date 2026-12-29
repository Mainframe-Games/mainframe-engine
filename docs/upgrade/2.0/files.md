# Files and formats

How a project's files are brought to the current format, and what the engine knows about each kind of file. On 1.3 this
is one command, `mfe upgrade`. It changes files on disk only; it changes no game behaviour, because the engine already
reads every older format the same way when it loads one.

## mfe upgrade

Run it in the project folder (the one with `project.mfproj`), or pass `--project <dir>`:

```bash
mfe upgrade --check          # list what is old, write nothing; exit code 1 when something is
mfe upgrade --check --json   # the same list as JSON (the report below), for a script or an agent
mfe upgrade                  # rewrite old files in the current format, rename legacy file names
```

| Option | Meaning |
|---|---|
| `--check` | List the files that would change and the code diagnostics; write nothing |
| `--json` | Print the report as JSON instead of text |
| `--force` | Run when git has uncommitted changes in the project, or, with `--to 2.0`, when the project is in no git repository |
| `--no-code` | Skip the build that collects the `MF2xxx` code diagnostics |
| `--solution <file>` | The solution or project to build for the code diagnostics (default: the one in the project folder) |
| `--to 2.0` | Also turn the nodes of scenes and code into entities ([Converting a game](converting.md)) |
| `--project <dir>` | The project folder (default: the current one) |

The rules it keeps:

- **It refuses a dirty tree.** With uncommitted changes in the project it stops (exit code 2) unless `--force` is given,
  so the upgrade is one clean diff to review and `git checkout` undoes it. `--to 2.0`, which rewrites code, also stops when the project is
  in no git repository, or git is not installed.
- **It is idempotent.** A second run changes nothing and writes no report.
- **It never writes a newer format than this engine reads,** and it never touches a file that is newer than it knows:
  it reports the file and writes nothing at all (exit code 1). Update `mfe` with the engine.
- **It writes files the way the engine does:** scenes and resources in the scene layout, `project.mfproj` and
  `.mfmeta` indented, so the next save from the engine gives no second diff.
- **It writes `upgrade-report.json`** in the project folder when it changed something: every file with its kind, its
  old and new format, the type versions it upgraded, and its old name when it was renamed.

`--check` builds the game once to collect the code diagnostics, the 2.0 readiness list included
([Node patterns in 2.0](patterns.md)). The build raises the info-level ids to warnings for that one build only, and
changes no file of the project.

## Scenes of entities

Scenes of nodes do not load in 2.0. `mfe upgrade --to 2.0` converts them with the game's own node classes ([Converting a game](converting.md)). `mfe scene upgrade` converts single files that have only
the engine's nodes: [Scenes of entities](../../assets/entity-scenes.md#from-nodes).

## The FileFormats table

`FileFormats` (in `MainframeEngine/Src/Serialization/FileFormats.cs`) is the one list of the file kinds the engine
writes, with each kind's current version and the steps from every past version:

| Kind | File | Current | Upgraded by |
|---|---|---|---|
| `project` | `project.mfproj` | 9 | `mfe upgrade`, and the engine on load |
| `scene` | `.mfscene` | 2 | `mfe upgrade`, and the engine on load |
| `resource` | `.mfres` | 2 | `mfe upgrade`, and the engine on load |
| `meta` | `.mfmeta` | 2 | `mfe upgrade`, and the engine on load |
| `settings` | `settings.json` | 1 | The engine, on the player's machine |
| `save` | `.mfsave` | 1 | The game's `SaveSchema`, on the player's machine |

A file's version is its `"format"` number; a file without one is format 1. Scenes and resources also carry a version per
type (`"v"`, from `[SerializedVersion]`), which `mfe upgrade` brings current for the engine's types. A game's own types
are upgraded by the engine when the file loads, since `mfe` does not load the game's code.

What the steps do to 1.x files:

- **Scenes, 1 → 2:** the nested `"root"`/`"children"` tree becomes the flat `"nodes"` list with `"parent"` paths.
- **Resources, 1 → 2:** only the number changes.
- **Model sidecars (`.mfmeta`), 1 → 2:** a model without a `"shading"` value gets `"shading": "blinnPhong"`, the
  shading it was authored for, so it looks the same under the PBR default.
- **`project.mfproj`:** the settings' own migrations, one per version. 8 → 9 turns the 3D physics' `solverIterations` and `relaxationIterations` into
  Jolt's `velocitySteps` and `positionSteps`, and drops `multiThreaded` and `deterministic` ([MF2010](patterns.md#MF2010)).

### Adding a version

`FileFormatFixtureTests` holds a fixture of every past version of every kind in `Tests/Assets/Formats/<kind>/v<n>` and
fails when a version is raised without both a fixture and a step. To raise a version:

1. Add the step to the kind's list in `FileFormats`.
2. Add the fixture `v<n>` for the new version (the previous fixture, upgraded).
3. Describe the change here and fill in the pull request's `## Upgrade impact` section.

## Legacy file names

Projects made before the `.mf` prefix have `x.mscene`, `x.mres`, `x.png.meta` and the other names in the table below.
1.x reads both; 2.0 reads the `.mf` names only. `mfe upgrade` renames the files under `Assets/` and rewrites the paths
that name them in scenes, resources, `project.mfproj` and other text files. In `.cs` files it rewrites only a name
that ends a string literal (`"Assets/Scenes/main.mscene"`), so a member such as `volume.probes` stays as it is.

| Legacy | Current |
|---|---|
| `.mscene` | `.mfscene` |
| `.mres` | `.mfres` |
| `.mmusic` | `.mfmusic` |
| `.msong` | `.mfsong` |
| `.msave` | `.mfsave` |
| `.meta` | `.mfmeta` |
| `.probes` | `.mfprobes` |
| `.spvlock` | `.mfspvlock` |
| `.layout.json` | `.mflayout.json` |

A legacy file whose new name already exists is left alone and listed as a warning. Players' `.msave` files are not in
the project: the engine keeps reading them from the save folder.
