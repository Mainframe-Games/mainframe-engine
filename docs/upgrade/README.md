# Upgrading

How a game moves from one engine version to the next. Each major version has a guide here, written by the pull
requests that make the changes: a pull request that changes public API, a file format or behaviour adds its entry in the
same pull request, and CI checks it ([the Upgrade impact check](2.0/README.md#the-upgrade-impact-check)).

## Pages

| Page | What it covers |
|---|---|
| [Upgrading to 2.0](2.0/README.md) | The path from 1.x to 2.0, in order, and how the guide is kept |
| [Node patterns in 2.0](2.0/patterns.md) | Every `MF2xxx` diagnostic, and what each node pattern becomes |
| [Files and formats](2.0/files.md) | `mfe upgrade`, the `FileFormats` table and the legacy file names |
| [Converting a game](2.0/converting.md) | `mfe upgrade --to 2.0`: what it turns a game's scenes and node classes into |
| [Keeping the game the same](2.0/sameness.md) | What makes a run differ between versions, and how to avoid it |

## Planned

Proposals for work that is not built yet, or that records how a shipped feature was designed.

- [The 2.0 upgrade path](../proposals/upgrade-path.md): `mfe upgrade`, the sameness check, the migration guide and hot reload
