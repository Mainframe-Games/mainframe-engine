using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine;

/// <summary>
/// Makes the ground of entities from the walls and floors of entities (docs/navigation/navigation.md#baking-from-entities). It reads components and their resources, not the physics world, so it works before the first step and in tools. On the world's thread; it allocates, so
/// it is for when a level loads or changes. The ground is on the map from the next fixed step.
/// </summary>
public static class GroundBaker
{
    // A wall that only touches the edge of a cell leaves it walkable.
    private const float Inset2D = 0.1f;
    private const float Inset3D = 0.001f;

    /// <summary>Bakes the resource of <paramref name="ground"/>, whichever kind of ground it is. Everything that shares the resource gets the result.</summary>
    /// <param name="world">The world.</param>
    /// <param name="ground">
    /// An entity with a <see cref="WalkableArea2D"/>, <see cref="WalkableArea3D"/>, <see cref="WalkableGrid2D"/> or <see cref="WalkableGrid3D"/> that has its resource. The
    /// settings of an area are in the resource, those of a grid in a <see cref="GridBake"/>.
    /// </param>
    /// <param name="error">Why there was no bake. The resource is as it was then.</param>
    /// <param name="from">
    /// What to read, with everything that is attached to it. Without a query, an area reads what is attached to its entity, and a grid every static body of the world.
    /// </param>
    /// <returns>Whether it was baked.</returns>
    public static bool Bake(World world, Entity ground, out string? error, Query? from = null)
    {
        ArgumentNullException.ThrowIfNull(world);
        using var scope = NavigationMarkers.Bake.Auto();
        if (!world.IsAlive(ground))
            error = "the entity is gone";
        else if (world.Has<WalkableArea2D>(ground))
            error = BakeArea2D(world, ground, from);
        else if (world.Has<WalkableArea3D>(ground))
            error = BakeArea3D(world, ground, from);
        else if (world.Has<WalkableGrid2D>(ground))
            error = BakeGrid2D(world, ground, from);
        else if (world.Has<WalkableGrid3D>(ground))
            error = BakeGrid3D(world, ground, from);
        else
            error = "the entity has no WalkableArea2D, WalkableArea3D, WalkableGrid2D or WalkableGrid3D";
        return error is null;
    }

    private static string? BakeArea2D(World world, Entity ground, Query? from)
    {
        if (world.Read<WalkableArea2D>(ground).Mesh.Value is not { } mesh)
            return "the area has no mesh; give it one with outlines or a baking rectangle";
        if (from is null && mesh.SourceGeometryMode != NavigationSourceGeometryMode.RootNodeChildren)
            return "the mesh asks for a group of nodes (SourceGeometryMode); pass a query of the entities instead";

        var outlines = new List<Vector2[]>();
        var output = new ObstructionOutlines(outlines);
        var toGround = Place2D(world, ground).AffineInverse();
        var shapes = mesh.ParsedGeometryType != NavigationParsedGeometryType.MeshInstances;
        var drawings = mesh.ParsedGeometryType != NavigationParsedGeometryType.StaticColliders;
        foreach (var entity in Sources(world, ground, from, mesh.SourceGeometryMode))
        {
            if (!world.Has<LocalTransform2D>(entity))
                continue;
            var place = toGround * Place2D(world, entity);
            if (shapes && ShapeOf2D(world, entity, mesh.ParsedCollisionMask, ref place, out var moved) is { } shape)
                output.AddShape(shape, moved);
            if (shapes && TilesOf(world, entity) is { } map)
                output.AddTiles(map, place, mesh.ParsedCollisionMask);
            if (drawings && world.Has<Drawing>(entity) && world.Read<Drawing>(entity).Picture.Value is PolygonDrawing drawn)
                output.AddPolygon(drawn.Polygon, drawn.Polygons, drawn.InternalVertexCount, drawn.Offset, place);
            if (world.Has<AvoidanceObstacle2D>(entity) && world.Read<AvoidanceObstacle2D>(entity) is { CutsGround: true, Outline.Value: { } walls })
            {
                foreach (var outline in walls.Outlines)
                {
                    if (outline.Length >= 3)
                        output.Add(outline, place);
                }
            }
        }

        if (NavigationPolygonBaker2D.Build(mesh, outlines, out var error) is not { } baked)
            return error;
        mesh.SetMesh(baked.Vertices, baked.Polygons);
        return null;
    }

    private static string? BakeArea3D(World world, Entity ground, Query? from)
    {
        if (world.Read<WalkableArea3D>(ground).Mesh.Value is not { } mesh)
            return "the area has no mesh; give it one with the settings of the bake";
        if (from is null && mesh.SourceGeometryMode != NavigationSourceGeometryMode.RootNodeChildren)
            return "the mesh asks for a group of nodes (SourceGeometryMode); pass a query of the entities instead";

        var (place, cell) = Place3D(world, ground);
        var soup = Read(world, Sources(world, ground, from, mesh.SourceGeometryMode), mesh, place.AffineInverse(), cell);
        if (!RecastBaker.Build(mesh, soup, out var vertices, out var polygons, out var detour, out var error))
            return error;
        mesh.SetBaked(vertices, polygons, detour);
        return null;
    }

    /// <summary>
    /// Covers everything in <paramref name="from"/> with ground in tiles (docs/navigation/navigation.md#ground-in-tiles): one entity for each square that has something walkable, with a
    /// <see cref="WalkableArea3D"/> and a mesh of its own. Paths cross from tile to tile. The middles are multiples of the tile size, as those of
    /// <see cref="StreamedCells"/> are: with the size of a cell, <see cref="StreamedCells.Split(World, string, float, Func{World, Entity, bool}?, float)"/> puts one into each. The tiles are baked side by side on all processors.
    /// </summary>
    /// <param name="world">The world.</param>
    /// <param name="settings">The settings of the bake, with the <see cref="NavigationMesh.TileSize"/>. Each tile has a copy.</param>
    /// <param name="from">What to read, with everything that is attached to it.</param>
    /// <param name="error">Why there is none.</param>
    /// <returns>The entities; empty when nothing was baked.</returns>
    public static IReadOnlyList<Entity> SpawnTiles(World world, NavigationMesh settings, Query from, out string? error)
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(from);
        using var scope = NavigationMarkers.Bake.Auto();
        if (!(settings.TileSize > 0f))
        {
            error = "the settings have no TileSize";
            return [];
        }

        var soup = Read(world, Sources(world, default, from, settings.SourceGeometryMode), settings, Transform3D.Identity, default);
        if (!RecastBaker.Read(settings, soup, out var geometry, out error))
            return [];
        var (min, max) = (geometry!.GetMeshBoundsMin(), geometry.GetMeshBoundsMax());
        var (firstX, firstZ) = (TileOf(min.X), TileOf(min.Z));
        var (wide, deep) = (TileOf(max.X) - firstX + 1, TileOf(max.Z) - firstZ + 1);
        var meshes = new NavigationMesh?[wide * deep];
        var problem = default(string);
        Parallel.For(0, meshes.Length, i =>
        {
            var mesh = (NavigationMesh)settings.Duplicate();
            mesh.Clear();
            if (RecastBaker.Build(mesh, geometry, MiddleOf(i), out var vertices, out var polygons, out var detour, out var why))
            {
                mesh.SetBaked(vertices, polygons, detour);
                meshes[i] = mesh;
            }
            else
            {
                Volatile.Write(ref problem, why);
            }
        });

        var tiles = new List<Entity>();
        for (var i = 0; i < meshes.Length; i++)
        {
            if (meshes[i] is not { } mesh)
                continue;
            var middle = MiddleOf(i);
            tiles.Add(world.Spawn(new LocalTransform(new Vector3(middle.X, 0f, middle.Y)), new WalkableArea3D(ResourceHandle.Of(mesh))));
        }

        error = tiles.Count > 0 ? null : problem;
        return tiles;

        int TileOf(float at) => (int)MathF.Floor(at / settings.TileSize + 0.5f);
        Vector2 MiddleOf(int tile) => new Vector2(firstX + tile % wide, firstZ + tile / wide) * settings.TileSize;
    }

    private static TriangleSoup Read(World world, List<Entity> sources, NavigationMesh mesh, in Transform3D toGround, WorldCell cell)
    {
        var soup = new TriangleSoup();
        var shapes = mesh.ParsedGeometryType != NavigationParsedGeometryType.MeshInstances;
        var meshes = mesh.ParsedGeometryType != NavigationParsedGeometryType.StaticColliders;
        foreach (var entity in sources)
        {
            if (!world.Has<LocalTransform>(entity))
                continue;
            if (meshes && world.Has<MeshInstance>(entity) && world.Read<MeshInstance>(entity).Mesh.Value is { } seen)
                soup.AddMesh(seen, toGround * Place3D(world, entity, cell));
            if (shapes && ShapeOf3D(world, entity, mesh.CollisionMask, out var inBody) is { } shape)
                soup.AddShape(shape, toGround * Place3D(world, entity, cell) * inBody);
        }

        return soup;
    }

    private static string? BakeGrid2D(World world, Entity ground, Query? from)
    {
        var grid = world.Read<WalkableGrid2D>(ground);
        if (!WalkableEntities.IsUsable(grid.Cells.Value, grid.CellSize))
            return "the grid has no cells; give it a NavigationGridData with a Region";
        var settings = SettingsOf(world, ground);
        var origin = Place2D(world, ground).Origin; // a grid does not turn
        var outlines = new List<Vector2[]>();
        var output = new ObstructionOutlines(outlines);
        foreach (var entity in from is null ? Bodies<Body2D, TileLayer>(world) : Sources(world, ground, from, default))
        {
            if (!world.Has<LocalTransform2D>(entity))
                continue;
            var place = Place2D(world, entity);
            place.Origin -= origin;
            if (TilesOf(world, entity) is { } map)
                output.AddTiles(map, place, settings.Mask);
            if (ShapeOf2D(world, entity, settings.Mask, ref place, out var moved) is { } shape)
                AddWalls(output, shape, moved);
        }

        var cells = Lay(grid.Cells.Value!, grid.CellSize);
        var half = Vector2.Max(grid.CellSize * 0.5f + new Vector2(settings.AgentRadius - Inset2D), new Vector2(0.005f));
        foreach (var outline in outlines)
        {
            var (min, max) = (outline[0], outline[0]);
            foreach (var point in outline)
                (min, max) = (Vector2.Min(min, point), Vector2.Max(max, point));
            foreach (var cell in CellsIn(cells, min - half, max + half))
            {
                var index = cells.Index(cell.X, cell.Y);
                if (!cells.IsSolid(index) && Overlaps(outline, cells.GetPointPosition(cell), half))
                    cells.SetSolid(index, true);
            }
        }

        Finish(grid.Cells.Value!, cells);
        return null;
    }

    // As AddShape, but lines are lines and not the outline of something.
    private static void AddWalls(ObstructionOutlines output, Shape2D? shape, in Transform2D place)
    {
        switch (shape)
        {
            case SegmentShape2D segment:
                output.Add([segment.A, segment.B], place);
                break;
            case ConcavePolygonShape2D lines:
                for (var i = 0; i + 1 < lines.Segments.Length; i += 2)
                    output.Add(lines.Segments.AsSpan(i, 2), place);
                break;
            case CompoundShape2D compound:
                for (var i = 0; i < compound.Shapes.Length; i++)
                    AddWalls(output, compound.Shapes[i], place * compound.PlaceOf(i));
                break;
            case { }:
                output.AddShape(shape, place);
                break;
        }
    }

    private static string? BakeGrid3D(World world, Entity ground, Query? from)
    {
        var grid = world.Read<WalkableGrid3D>(ground);
        if (!WalkableEntities.IsUsable(grid.Cells.Value, grid.CellSize))
            return "the grid has no cells; give it a NavigationGridData with a Region";
        var settings = SettingsOf(world, ground);
        var (place, home) = Place3D(world, ground);
        var toGround = new Transform3D(Basis.Identity, -place.Origin);
        var soup = new TriangleSoup();
        foreach (var entity in from is null ? Bodies<Body3D, Body3D>(world) : Sources(world, ground, from, default))
        {
            if (world.Has<LocalTransform>(entity) && ShapeOf3D(world, entity, settings.Mask, out var inBody) is { } shape)
                soup.AddShape(shape, toGround * Place3D(world, entity, home) * inBody);
        }

        var cells = Lay(grid.Cells.Value!, grid.CellSize);
        var (bottom, top) = (settings.AgentMaxClimb, MathF.Max(settings.AgentHeight, settings.AgentMaxClimb + 0.01f));
        var flat = Vector2.Max(grid.CellSize * 0.5f + new Vector2(settings.AgentRadius - Inset3D), new Vector2(0.0005f));
        var half = new Vector3(flat.X, (top - bottom) * 0.5f, flat.Y);
        foreach (var (shape, min, max) in soup.Shapes())
        {
            if (min.Y > top || max.Y < bottom)
                continue;
            foreach (var cell in CellsIn(cells, new Vector2(min.X, min.Z) - flat, new Vector2(max.X, max.Z) + flat))
            {
                var index = cells.Index(cell.X, cell.Y);
                var centre = cells.GetPointPosition(cell);
                if (!cells.IsSolid(index) && soup.Overlaps(shape, new Vector3(centre.X, (bottom + top) * 0.5f, centre.Y), half))
                    cells.SetSolid(index, true);
            }
        }

        Finish(grid.Cells.Value!, cells);
        return null;
    }

    private static GridBake SettingsOf(World world, Entity ground) => world.Has<GridBake>(ground) ? world.Read<GridBake>(ground) : new GridBake();

    private static AStarGrid2D Lay(NavigationGridData data, Vector2 cellSize)
    {
        var cells = new AStarGrid2D { Region = data.Region, CellSize = cellSize };
        cells.Update();
        return cells;
    }

    private static void Finish(NavigationGridData data, AStarGrid2D cells)
    {
        cells.BumpVersion();
        data.Encode(cells);
        data.BakedFrom = NavigationGridSource.Physics;
        data.SourceHash = ""; // which was for the bakes of 1.x
    }

    private static IEnumerable<Vector2I> CellsIn(AStarGrid2D cells, Vector2 min, Vector2 max)
    {
        var region = cells.Region;
        var first = WalkableEntities.CellAt(Vector2.Zero, Vector2.Max(min, Corner(region.Position)), cells.CellSize);
        var last = WalkableEntities.CellAt(Vector2.Zero, Vector2.Min(max, Corner(region.End)), cells.CellSize);
        for (var y = Math.Max(first.Y, region.Position.Y); y <= last.Y && y < region.End.Y; y++)
        {
            for (var x = Math.Max(first.X, region.Position.X); x <= last.X && x < region.End.X; x++)
                yield return new Vector2I(x, y);
        }

        Vector2 Corner(Vector2I cell) => new Vector2(cell.X, cell.Y) * cells.CellSize;
    }

    // A box meets an outline when an edge goes through it, or when it is inside.
    private static bool Overlaps(Vector2[] outline, Vector2 centre, Vector2 half)
    {
        var inside = false;
        for (int i = 0, j = outline.Length - 1; i < outline.Length; j = i++)
        {
            var (a, b) = (outline[j] - centre, outline[i] - centre);
            var along = b - a;
            var (enter, leave) = (0f, 1f);
            if (Clip(a.X, along.X, half.X, ref enter, ref leave) && Clip(a.Y, along.Y, half.Y, ref enter, ref leave))
                return true;
            if (a.Y > 0f != b.Y > 0f && a.X - a.Y * along.X / along.Y > 0f)
                inside = !inside;
        }

        return inside;

        static bool Clip(float from, float along, float half, ref float enter, ref float leave)
        {
            if (along == 0f)
                return MathF.Abs(from) <= half;
            var (near, far) = ((-half - from) / along, (half - from) / along);
            enter = MathF.Max(enter, MathF.Min(near, far));
            leave = MathF.Min(leave, MathF.Max(near, far));
            return enter <= leave;
        }
    }

    // ------------------------------------------------------------------------------------------------------------
    // What is read
    // ------------------------------------------------------------------------------------------------------------

    private static List<Entity> Sources(World world, Entity ground, Query? from, NavigationSourceGeometryMode mode)
    {
        var found = new List<Entity>();
        var met = new HashSet<Entity>();
        world.Hierarchy.Update();
        if (from is null)
        {
            foreach (var child in world.Hierarchy.ChildrenOf(ground))
                Add(child);
            return found;
        }

        foreach (var chunk in from)
        {
            foreach (var entity in chunk.Entities)
                Add(entity);
        }

        return found;

        void Add(Entity entity)
        {
            if (!met.Add(entity))
                return;
            found.Add(entity);
            if (mode == NavigationSourceGeometryMode.GroupsExplicit)
                return;
            foreach (var child in world.Hierarchy.ChildrenOf(entity))
                Add(child);
        }
    }

    private static List<Entity> Bodies<T1, T2>(World world)
        where T1 : unmanaged
        where T2 : unmanaged
    {
        var found = new List<Entity>();
        foreach (var chunk in world.Query<T1>())
            found.AddRange(chunk.Entities);
        if (typeof(T1) == typeof(T2))
            return found;
        foreach (var chunk in world.Query<T2>())
        {
            if (!chunk.Has<T1>())
                found.AddRange(chunk.Entities);
        }

        return found;
    }

    // The shape of a body that stays where it is.
    private static Shape2D? ShapeOf2D(World world, Entity entity, uint mask, ref Transform2D place, out Transform2D moved)
    {
        moved = place;
        if (!world.Has<Body2D>(entity) || !world.Has<Collider2D>(entity) || world.Read<Body2D>(entity) is not { Mode: BodyMode.Static } body || (body.Layer & mask) == 0)
            return null;
        var collider = world.Read<Collider2D>(entity);
        moved = place * new Transform2D(collider.Rotation, collider.Offset);
        return collider.Shape.Value;
    }

    private static Shape3D? ShapeOf3D(World world, Entity entity, uint mask, out Transform3D inBody)
    {
        inBody = Transform3D.Identity;
        if (!world.Has<Body3D>(entity) || !world.Has<Collider3D>(entity) || world.Read<Body3D>(entity) is not { Mode: BodyMode.Static } body || (body.Layer & mask) == 0)
            return null;
        var collider = world.Read<Collider3D>(entity);
        inBody = GlobalTransform.From(new LocalTransform(collider.Offset, collider.Rotation)).ToTransform3D();
        return collider.Shape.Value;
    }

    private static TileMap? TilesOf(World world, Entity entity) =>
        world.Has<TileLayer>(entity) && world.Read<TileLayer>(entity) is { Collides: true, Map.Value: { } map } ? map : null;

    // ------------------------------------------------------------------------------------------------------------
    // Where it is: from the local transforms, as the global ones of new entities are not worked out yet
    // ------------------------------------------------------------------------------------------------------------

    private static Transform2D Place2D(World world, Entity entity)
    {
        var place = GlobalTransform2D.From(world.Read<LocalTransform2D>(entity)).Value;
        while (Above<LocalTransform2D>(world, ref entity))
            place = GlobalTransform2D.From(world.Read<LocalTransform2D>(entity)).Value * place;
        return place;
    }

    private static (Transform3D Place, WorldCell Cell) Place3D(World world, Entity entity)
    {
        var place = GlobalTransform.From(world.Read<LocalTransform>(entity));
        while (Above<LocalTransform>(world, ref entity))
            place = GlobalTransform.From(world.Read<LocalTransform>(entity)) * place;
        return (place.ToTransform3D(), world.Has<WorldCell>(entity) ? world.Read<WorldCell>(entity) : default);
    }

    private static Transform3D Place3D(World world, Entity entity, WorldCell origin)
    {
        var (place, cell) = Place3D(world, entity);
        place.Origin += cell.RelativeTo(origin);
        return place;
    }

    private static bool Above<T>(World world, ref Entity entity)
        where T : unmanaged
    {
        if (!world.Has<Parent>(entity))
            return false;
        entity = world.Read<Parent>(entity).Value;
        return world.IsAlive(entity) && world.Has<T>(entity);
    }
}
