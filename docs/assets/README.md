# Assets

Source files (images, models, audio) become engine resources through importers, with a `.mfmeta` file beside each
source for its stable ID and import settings. Scenes and resources are JSON files (`.mfscene`, `.mfres`) that diff
well in Git. Games read all content through one content file system, so the same code runs on loose files during
development and on a packed, encrypted `Assets.mfpak` in an export.

## Pages

| Page | What it covers |
|---|---|
| [Asset pipeline](asset-pipeline.md) | Paths, `.mfmeta` files, importers, the import cache, file extensions, the content file system and packs |
| [Scene and resource serialization](scene-serialization.md) | `.mfres`, `[Export]` members, UIDs, loading and versions, for scenes and resources |
| [Scenes of entities](entity-scenes.md) | `.mfscene` format 3: levels and prefabs as lists of entities, `[Component]`, nested scenes, saving from a world |
| [Hot reload](hot-reload.md) | Saved files in the running game: scenes as a difference, models, shaders, textures, translations |
| [Texture compression](texture-compression.md) | BC7, BC5 and BC4 block compression and KTX2 files |

## Planned

Proposals for work that is not built yet, or that records how a shipped feature was designed.

- [Save games and settings](../proposals/save-and-settings.md): save slots, schemas with migrations, and the settings menu

## Related

- [Texture streaming](../rendering/texture-streaming.md): loading texture detail under a memory budget
- [Game export](../export/game-export.md): how content is cooked and packed for players
