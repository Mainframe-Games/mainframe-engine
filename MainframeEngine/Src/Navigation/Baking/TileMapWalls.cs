namespace MainframeEngine;

/// <summary>Reads what is solid and what is slow in the tiles of a map, for a <see cref="Ecs.WalkableTiles2D"/>. Square tiles only.</summary>
internal static class TileMapWalls
{
    /// <summary>Reads the walls and weights of a map's tiles into <paramref name="cells"/>, all walkable before. Allocates nothing once <paramref name="scratch"/> has grown.</summary>
    /// <param name="map">The tiles.</param>
    /// <param name="physics">The physics layer whose collision is a wall.</param>
    /// <param name="solidData">The bool custom data that makes a wall; empty for none.</param>
    /// <param name="weightData">The float custom data with the weights; empty for none.</param>
    /// <param name="cells">Laid out already.</param>
    /// <param name="scratch">Holds the used cells.</param>
    /// <param name="failure">Why it was not read.</param>
    public static bool Read(TileMap map, int physics, string solidData, string weightData, AStarGrid2D cells, List<Vector2I> scratch, out string? failure)
    {
        failure = null;
        var used = map.GetUsedRect();
        if ((long)used.Size.X * used.Size.Y > AStarGrid2D.MaxCells)
        {
            failure = $"the layer's used cells span {used.Size.X} × {used.Size.Y}, more than {AStarGrid2D.MaxCells} cells";
            return false;
        }

        if (map.TileSet is not { } set)
            return true; // no tiles have data: all walkable
        if (set.TileShape != TileShape.Square)
        {
            failure = $"its tile shape is {set.TileShape}; navigation reads square tiles only";
            return false;
        }

        if (physics < 0 || (set.PhysicsLayers.Count > 0 && physics >= set.PhysicsLayers.Count))
        {
            failure = $"the tile set has no physics layer {physics}";
            return false;
        }

        var solid = -1;
        if (solidData.Length > 0)
        {
            solid = set.GetCustomDataLayerByName(solidData);
            if (solid >= 0 && set.CustomDataLayers[solid].Type != CustomDataType.Bool)
            {
                failure = $"custom data layer '{solidData}' is {set.CustomDataLayers[solid].Type}, not Bool";
                return false;
            }
        }

        var weight = -1;
        if (weightData.Length > 0)
        {
            weight = set.GetCustomDataLayerByName(weightData);
            if (weight < 0)
            {
                failure = $"the tile set has no custom data layer named '{weightData}'";
                return false;
            }

            if (set.CustomDataLayers[weight].Type != CustomDataType.Float)
            {
                failure = $"custom data layer '{weightData}' is {set.CustomDataLayers[weight].Type}, not Float";
                return false;
            }
        }

        scratch.Clear();
        map.GetUsedCells(scratch);
        foreach (var cell in scratch)
        {
            if (!cells.IsInBounds(cell) || map.GetCellTileData(cell) is not { } data)
                continue;
            var index = cells.Index(cell.X, cell.Y);
            if (data.GetCollisionPolygonsCount(physics) > 0 || (solid >= 0 && data.GetCustomBool(solid)))
            {
                cells.SetSolid(index, true);
                continue;
            }

            if (weight >= 0 && data.GetCustomString(weight).Length > 0)
            {
                var scale = (float)data.GetCustomFloat(weight);
                if (scale >= 0f && float.IsFinite(scale))
                    cells.SetWeight(index, scale);
            }
        }

        scratch.Clear();
        cells.BumpVersion();
        return true;
    }
}
