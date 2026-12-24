# 2D

2D games draw through a canvas that follows Godot 4's rules for draw order, modulation and blending, so a game ported
from Godot draws the same pixels. Sprites, tile maps, 2D particles and text are components, batched into few draw
calls. 2D uses pixels with Y down; 2D physics and navigation have their own pages under [Physics](../physics/README.md)
and [Navigation](../navigation/README.md).

## Pages

| Page | What it covers |
|---|---|
| [Sprites of entities](sprites-of-entities.md) | `Sprite`, `DrawOrder`, animations, drawings, text, lights and `CameraView2D` |
| [2D canvas](canvas.md) | What is below them: the frame, canvas shaders, stretch, lights, post-processing, text and polygons |
| [Animated sprites](animated-sprites.md) | `SpriteFrames` and `SpriteAnimator`: frame animations from sprite sheets |
| [Tile maps](tile-maps.md) | `TileSet` and `TileMap`, shown by a `TileLayer`: atlases, chunks, y-sorting and collision |
| [Spine](spine.md) | `SpineFigure` and `SpineModel`: Spine skeletons, their animations and shadows, on all cores |

## Planned

Proposals for work that is not built yet, or that records how a shipped feature was designed.

- [2D skeletal animation](../proposals/skeleton-2d.md): engine-owned rigs and clips (`SkeletonSprite2D`), with Spine JSON import
