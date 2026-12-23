using System.Numerics;
using Box2D.NET;
using MainframeEngine.Ecs;
using static Box2D.NET.B2Bodies;
using static Box2D.NET.B2MathFunction;
using static Box2D.NET.B2Shapes;
using static Box2D.NET.B2Types;

namespace MainframeEngine;

/// <content>
/// The static bodies of <see cref="TileLayer"/>s: one per chunk of the map and physics layer of its tile set, as <see cref="TileBodies2D"/> has for nodes.
/// They have slots as other bodies, so queries, contacts and characters know whose they are.
/// </content>
internal sealed unsafe partial class EntityBodies2D
{
    private readonly Query _tileLayers;
    private readonly EntitySlots<Tiles> _tiles = new();
    private readonly TileShapes _tileShapes = new();
    private int _tileBodies;

    private sealed class Tiles
    {
        public TileMap? Map; // null: nothing is built
        public int Version;
        public Place Place;
        public readonly Dictionary<Vector2I, ChunkBodies> Chunks = [];
    }

    private sealed class ChunkBodies
    {
        public int Version;
        public readonly List<int> Slots = []; // by physics layer; -1 for one without shapes
    }

    private static bool AnyTilesIn(World world)
    {
        foreach (var chunk in world.Query<TileLayer, LocalTransform2D>())
        {
            foreach (ref readonly var layer in chunk.ReadColumn<TileLayer>())
            {
                if (Collides(layer))
                    return true;
            }
        }

        return false;
    }

    private static bool Collides(in TileLayer layer) => layer.Collides && layer.Map.Value is { TileSet.PhysicsLayers.Count: > 0, ChunkCount: > 0 };

    private void PushTiles()
    {
        if (_tileLayers.IsEmpty && _tiles.InUse == 0)
            return;
        _tiles.Begin();
        foreach (var chunk in _tileLayers)
        {
            var layers = chunk.ReadColumn<TileLayer>();
            var attached = chunk.Has<Parent>() && chunk.Has<GlobalTransform2D>();
            for (var row = 0; row < layers.Length; row++)
            {
                if (!Collides(layers[row]) || (attached && chunk.ReadColumn<GlobalTransform2D>()[row].Value == default))
                    continue;
                var entity = chunk.Entities[row];
                var slot = layers[row].Slot;
                if (!_tiles.Meet(slot, entity))
                    chunk.Column<TileLayer>()[row].Slot = slot = _tiles.Give(entity, static () => new Tiles());
                Update(entity, _tiles[slot], layers[row].Map.Value!, PlaceOf(chunk, row, attached));
            }
        }

        _tiles.TakeBack(_removeTiles ??= RemoveTiles);
    }

    private Action<Tiles>? _removeTiles;

    private void Update(Entity entity, Tiles tiles, TileMap map, in Place place)
    {
        if (tiles.Map != map || Vector2.DistanceSquared(tiles.Place.Scale, place.Scale) > 1e-10f)
        {
            RemoveTiles(tiles);
            (tiles.Map, tiles.Version) = (map, map.Version - 1);
        }
        else if (tiles.Place != place)
        {
            foreach (var chunk in tiles.Chunks.Values)
            {
                foreach (var slot in chunk.Slots)
                {
                    if (slot < 0)
                        continue;
                    _space.WakeTouching(_given[slot].Id); // Box2D does not wake what rests on a static body that moves
                    Put(ref _given[slot], place.Position, place.Rotation);
                }
            }
        }

        tiles.Place = place;
        if (tiles.Version == map.Version)
            return;
        tiles.Version = map.Version;
        foreach (var (coords, chunk) in tiles.Chunks)
        {
            if (map.TryGetChunk(coords, out _))
                continue;
            RemoveChunk(chunk);
            tiles.Chunks.Remove(coords);
        }

        foreach (var chunk in map.Chunks)
        {
            if (!tiles.Chunks.TryGetValue(chunk.Coords, out var bodies))
                tiles.Chunks.Add(chunk.Coords, bodies = new ChunkBodies { Version = chunk.Version - 1 });
            if (bodies.Version == chunk.Version)
                continue;
            bodies.Version = chunk.Version;
            Rebuild(entity, map, chunk, bodies, place);
        }
    }

    private void Rebuild(Entity entity, TileMap map, TileChunk chunk, ChunkBodies bodies, in Place place)
    {
        var layers = map.TileSet!.PhysicsLayers;
        for (var layer = bodies.Slots.Count; layer < layers.Count; layer++)
            bodies.Slots.Add(-1);
        for (var layer = 0; layer < bodies.Slots.Count; layer++)
        {
            _geometry.Clear();
            var settings = layer < layers.Count ? layers[layer] : null;
            if (settings is not null)
                _tileShapes.Collect(map, chunk, layer, place.Scale, _pixelsPerMeter, _geometry);
            var slot = bodies.Slots[layer];
            if (_geometry.Count == 0)
            {
                if (slot >= 0)
                    RemoveTileBody(slot);
                bodies.Slots[layer] = -1;
                continue;
            }

            if (slot < 0)
                bodies.Slots[layer] = slot = CreateTileBody(entity, place);
            ref var given = ref _given[slot];
            (given.Body.Layer, given.Body.Mask) = (settings!.CollisionLayer, settings.CollisionMask);
            var count = ReadShapeIds(given.Id);
            if (count > 0)
                _space.WakeTouching(given.Id);
            for (var i = 0; i < count; i++)
                b2DestroyShape(_shapeIds[i], false);
            var def = TileShapes.Definition(given.Body.Layer, given.Body.Mask, settings.PhysicsMaterial);
            foreach (var geometry in _geometry)
                PhysicsSpace2D.CreateShape(given.Id, def, geometry);
            _space.WakeInBounds(given.Id);
        }
    }

    private int CreateTileBody(Entity entity, in Place place)
    {
        var slot = TakeSlot();
        var def = b2DefaultBodyDef();
        def.type = B2BodyType.b2_staticBody;
        def.position = ToBox(place.Position);
        def.rotation = b2MakeRot(place.Rotation);
        def.userData = B2UserData.Signed(slot);
        _given[slot] = new Given
        {
            Entity = entity,
            Id = b2CreateBody(_space.Box2D, def),
            Body = new Body2D(BodyMode.Static),
            Scale = place.Scale,
            Position = place.Position,
            Rotation = place.Rotation,
            DrivenAt = -1,
            Tiles = true,
        };
        _tileBodies++;
        return slot;
    }

    private void RemoveTiles(Tiles tiles)
    {
        foreach (var chunk in tiles.Chunks.Values)
            RemoveChunk(chunk);
        tiles.Chunks.Clear();
        tiles.Map = null;
    }

    private void RemoveChunk(ChunkBodies chunk)
    {
        foreach (var slot in chunk.Slots)
        {
            if (slot >= 0)
                RemoveTileBody(slot);
        }
    }

    private void RemoveTileBody(int slot)
    {
        Destroy(slot);
        _tileBodies--;
    }

    private void DrawTiles(DebugLines lines, Vector4 color)
    {
        if (_tileBodies == 0)
            return;
        Span<Vector2> points = stackalloc Vector2[TilePolygons.MaxVertices];
        for (var slot = 0; slot < _slots; slot++)
        {
            ref readonly var given = ref _given[slot];
            if (!given.Tiles)
                continue;
            var place = Transform2D.FromTrs(given.Position, given.Rotation, Vector2.One);
            var count = ReadShapeIds(given.Id);
            for (var i = 0; i < count; i++)
            {
                var polygon = b2Shape_GetPolygon(_shapeIds[i]);
                for (var k = 0; k < polygon.count; k++)
                    points[k] = PhysicsSpace2D.ToNumerics(polygon.vertices[k]) * _pixelsPerMeter;
                lines.AddPolygon2D(place, points[..polygon.count], color);
            }
        }
    }
}
