# Math

The engine uses `System.Numerics` vectors, matrices and quaternions, with Godot's helper members added as extensions
and Godot's 2D value types (`Vector2I`, `Rect2I`, `Color`, `Mathf`), so formulas and edge cases match Godot. 3D is
right-handed with Y up; 2D is in pixels with Y down.

## Pages

| Page | What it covers |
|---|---|
| [Math and 2D helpers](math.md) | Vectors, rectangles, `Transform2D`, `Color`, `Mathf` and geometry helpers |
| [Double precision](../engine/double-precision.md) | `Vector2D` and `Vector3D`, and which numbers of the engine are doubles |
| [Coordinate, depth and colour conventions](coordinate-conventions.md) | Axes, handedness, matrix order, depth range and colour spaces |
