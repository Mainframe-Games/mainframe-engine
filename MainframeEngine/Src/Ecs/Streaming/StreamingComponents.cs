namespace MainframeEngine.Ecs;

/// <summary>
/// On an entity of a level: the <see cref="StreamedCells"/> near every <see cref="StreamingSource"/> are in the world as long as it is
/// (docs/engine/world-streaming.md).
/// </summary>
/// <param name="cells">The cells.</param>
[Component]
public struct StreamedWorld(ResourceHandle<StreamedCells> cells)
{
    /// <summary>The cells.</summary>
    public ResourceHandle<StreamedCells> Cells = cells;
}

/// <summary>On the camera or the player: brings in the cells of <see cref="StreamedWorld"/>s around it.</summary>
[Component]
public struct StreamingSource()
{
    /// <summary>How far away a cell may be, in metres to its nearest edge, and must be there.</summary>
    public float Radius = 256f;

    /// <summary>
    /// How many metres before <see cref="Radius"/> a cell begins to load. Give a fast one more: at 50 m/s, 100 m are two seconds. Cells go again when they are twice as far beyond the radius, so that
    /// walking to and fro does not load them over and over.
    /// </summary>
    public float Ahead = 64f;

    /// <summary>How far away the stand-ins of cells that are not loaded are drawn, in metres (docs/engine/world-streaming.md#far-cells); 0 for none.</summary>
    public float Far = 2000f;
}

/// <summary>What happened to a cell, as an event: for a game that puts back what the player changed there, or saves it.</summary>
/// <param name="Cells">The world it is of.</param>
/// <param name="Cell">Which one.</param>
/// <param name="IsLoaded">True when all of its entities have come, false when they are about to go: at the next frame.</param>
public readonly record struct CellStreamed(ResourceHandle<StreamedCells> Cells, Vector2I Cell, bool IsLoaded);
