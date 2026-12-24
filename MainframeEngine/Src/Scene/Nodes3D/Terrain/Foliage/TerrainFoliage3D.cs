using System.Globalization;
using System.Numerics;

namespace MainframeEngine;

/// <summary>
/// Draws a <see cref="Terrain3D"/>'s <see cref="TerrainFoliage"/>: an internal, unsaved child with one <see cref="MultiMeshInstance3D"/> per (tile, type), which are
/// unsaved children too.
/// </summary>
[Tool]
[EditorIcon("stack-2")]
public sealed class TerrainFoliage3D : Node3D, IFoliageHost
{
    /// <summary>The terrain this foliage belongs to.</summary>
    public Terrain3D? Terrain { get; internal set; }

    private TerrainFoliage? Tiles => Terrain?.Ground?.Foliage;

    /// <inheritdoc cref="TerrainFoliage.TypeCount"/>
    public int TypeCount => Tiles?.TypeCount ?? 0;

    /// <inheritdoc cref="TerrainFoliage.GetTilesPerSide"/>
    public int GetTilesPerSide(int type) => Tiles!.GetTilesPerSide(type);

    /// <summary>The node drawing tile (<paramref name="tx"/>, <paramref name="tz"/>) of type <paramref name="type"/>, or null when it is empty.</summary>
    public MultiMeshInstance3D? GetTileNode(int type, int tx, int tz) => Tiles!.GetTile(type, tx, tz).Node;

    /// <inheritdoc cref="TerrainFoliage.GetTileInstanceCount"/>
    public int GetTileInstanceCount(int type, int tx, int tz) => Tiles!.GetTileInstanceCount(type, tx, tz);

    /// <summary>How many times tile (<paramref name="tx"/>, <paramref name="tz"/>) of <paramref name="type"/> was built (tests).</summary>
    internal int GetTileBuilds(int type, int tx, int tz) => Tiles!.GetTileBuilds(type, tx, tz);

    /// <inheritdoc cref="TerrainFoliage.TotalInstances"/>
    public int TotalInstances => Tiles?.TotalInstances ?? 0;

    /// <inheritdoc cref="TerrainFoliage.DrawnInstances"/>
    public int DrawnInstances => Tiles?.DrawnInstances ?? 0;

    /// <summary>Thins every tile for a camera at <paramref name="localCamera"/> (terrain-local).</summary>
    public void UpdateDistances(Vector3 localCamera) => Tiles?.UpdateDistances(localCamera);

    protected override void OnReady()
    {
        base.OnReady();
        Tiles?.Sync();
    }

    protected override void OnProcess(in GameTime gameTime)
    {
        if (Tiles is not { } tiles)
            return;
        tiles.Sync();
        if (tiles.TypeCount == 0 || GetViewport() is not { } viewport)
            return;
        if (viewport.CameraOverride is { } overrideCamera)
            tiles.UpdateDistances(overrideCamera.Position - GlobalPosition);
        else if (viewport.ViewCamera is { } active)
            tiles.UpdateDistances(active.Eye - GlobalPosition);
    }

    void IFoliageHost.OnTile(FoliageType type, TerrainFoliage.Tile tile)
    {
        if (tile.Multimesh is null)
        {
            tile.Node?.Free();
            tile.Node = null;
            return;
        }

        if (tile.Node is null)
        {
            tile.Node = new MultiMeshInstance3D
            {
                Name = string.Create(CultureInfo.InvariantCulture, $"Foliage{tile.TypeIndex}_{tile.X}_{tile.Z}"),
                Multimesh = tile.Multimesh,
                Position = tile.Origin,
            };
            AddChild(tile.Node);
        }

        tile.Node.MaterialOverride = type.Material;
        tile.Node.CastShadows = type.CastShadows;
        tile.Node.VisibilityRangeEnd = type.CullDistance;
    }

    void IFoliageHost.OnShown(TerrainFoliage.Tile tile, float cull)
    {
        var node = tile.Node!;
        node.Visible = tile.Drawn > 0;
        if (tile.Drawn > 0)
            node.VisibilityRangeEnd = cull;
    }
}
