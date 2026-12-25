# 2D

2D games draw through a canvas that follows Godot 4's rules for draw order, modulation and blending, so a game ported
from Godot draws the same pixels. Sprites, tile maps, 2D particles and text are canvas items batched into few draw
calls. 2D uses pixels with Y down; 2D physics and navigation have their own pages under [Physics](../physics/README.md)
and [Navigation](../navigation/README.md).

## Pages

| Page | What it covers |
|---|---|
| [2D canvas](canvas.md) | `Node2D`, `Sprite2D`, custom `OnDraw`, canvas layers, draw order, batching, 2D lights and text |
| [Sprites of entities](sprites-of-entities.md) | 2D without nodes: `Sprite`, `DrawOrder`, animations, drawings, text, lights and `CameraView2D` |
| [Animated sprites](animated-sprites.md) | `SpriteFrames` and `AnimatedSprite2D`: frame animations from sprite sheets |
| [Tile maps](tile-maps.md) | `TileSet` and `TileMap`, shown by `TileMapLayer` nodes or `TileLayer` entities: atlases, chunks, y-sorting and collision |
| [Spine](spine.md) | `SpineNode`: Spine skeletons, their animations and shadows |
| [Spine characters of entities](spine-of-entities.md) | `SpineFigure` and `SpineModel`: Spine without nodes, on all cores |

## Planned

Proposals for work that is not built yet, or that records how a shipped feature was designed.

- [2D skeletal animation](../proposals/skeleton-2d.md): engine-owned rigs and clips (`SkeletonSprite2D`), with Spine JSON import
