using System.Numerics;
using Box2D.NET;
using static Box2D.NET.B2Bodies;
using static Box2D.NET.B2Geometries;
using static Box2D.NET.B2Hulls;
using static Box2D.NET.B2MathFunction;
using static Box2D.NET.B2Shapes;
using static Box2D.NET.B2Types;
using static Box2D.NET.B2Worlds;

namespace MainframeEngine;

/// <summary>
/// A <see cref="TileMapLayer"/>'s static bodies in its <see cref="PhysicsSpace2D"/>: one Box2D static body per chunk
/// per tile set physics layer that has shapes (Godot's per-quadrant bodies, <see cref="TileShapes"/>). Bodies follow the layer's global transform (teleported). Rebuilds happen in the space's flush, never
/// inside a step; collisions report the layer (<see cref="BodyRecord2D.Owner"/>). All Box2D calls stay here and in
/// <see cref="PhysicsSpace2D"/>.
/// </summary>
internal sealed class TileBodies2D : IDisposable
{
    private readonly PhysicsSpace2D _space;
    private readonly TileMapLayer _layer;
    private readonly List<TileChunk> _dirty = [];
    private readonly List<ShapeGeometry2D> _geometry = [];
    private readonly TileShapes _shapes = new();
    private bool _transformDirty;
    private bool _disposed;
    private Vector2 _builtScale = Vector2.One;
    private int _bodyCount;

    internal TileBodies2D(PhysicsSpace2D space, TileMapLayer layer)
    {
        _space = space;
        _layer = layer;
        _builtScale = layer.GlobalTransform.Scale;
    }

    public TileMapLayer Layer => _layer;

    /// <summary>Static bodies alive (chunks × physics layers with shapes).</summary>
    public int BodyCount => _bodyCount;

    internal bool InDirtyList { get; set; }

    internal bool HasPendingWork => _dirty.Count > 0 || _transformDirty;

    public void MarkChunkDirty(TileChunk chunk)
    {
        if (_disposed)
            return;
        if (!chunk.PhysicsDirty)
        {
            chunk.PhysicsDirty = true;
            _dirty.Add(chunk);
        }

        _space.MarkTileLayerDirty(this);
    }

    public void MarkTransformDirty()
    {
        if (_disposed)
            return;
        _transformDirty = true;
        _space.MarkTileLayerDirty(this);
    }

    /// <summary>Destroys a removed chunk's bodies now.</summary>
    public void RemoveChunk(TileChunk chunk)
    {
        if (chunk.PhysicsDirty)
        {
            chunk.PhysicsDirty = false;
            _dirty.Remove(chunk);
        }

        DestroyBodies(chunk);
    }

    /// <summary>Applies the pending rebuilds now (<see cref="TileMapLayer.UpdateInternals"/>).</summary>
    public void FlushNow() => Flush();

    internal void Flush()
    {
        if (_disposed)
            return;
        if (_transformDirty)
        {
            _transformDirty = false;
            var global = _layer.GlobalTransform;
            if (Vector2.DistanceSquared(global.Scale, _builtScale) > 1e-10f)
            {
                _builtScale = global.Scale;
                foreach (var chunk in _layer.Chunks)
                    if (!chunk.PhysicsDirty)
                    {
                        chunk.PhysicsDirty = true;
                        _dirty.Add(chunk);
                    }
            }
            else
            {
                foreach (var chunk in _layer.Chunks)
                    if (chunk.Bodies is { } bodies)
                        foreach (var record in bodies)
                            if (record is not null)
                                _space.TeleportTileBody(record, global.Origin, global.Rotation);
            }
        }

        for (var i = 0; i < _dirty.Count; i++)
        {
            var chunk = _dirty[i];
            chunk.PhysicsDirty = false;
            Rebuild(chunk);
        }

        _dirty.Clear();
    }

    private void Rebuild(TileChunk chunk)
    {
        var set = _layer.TileSet;
        var layers = set is null || chunk.Used == 0 ? 0 : set.PhysicsLayers.Count;
        var bodies = chunk.Bodies;
        // Physics layers that no longer exist: no bodies.
        if (bodies is not null)
            for (var l = bodies.Count - 1; l >= layers; l--)
            {
                if (bodies[l] is { } stale)
                    DestroyBody(stale);
                bodies.RemoveAt(l);
            }

        for (var l = 0; l < layers; l++)
        {
            _geometry.Clear();
            _shapes.Collect(_layer.Map, chunk, l, _builtScale, _space.PixelsPerMeter, _geometry);
            var any = _geometry.Count > 0;
            bodies = chunk.Bodies;
            var record = bodies is not null && l < bodies.Count ? bodies[l] : null;
            if (!any)
            {
                if (record is not null)
                {
                    DestroyBody(record);
                    bodies![l] = null;
                }

                continue;
            }

            if (record is null)
            {
                var global = _layer.GlobalTransform;
                var physicsLayer = set!.PhysicsLayers[l];
                record = _space.CreateTileBody(_layer, physicsLayer?.CollisionLayer ?? CollisionLayers.Default,
                    physicsLayer?.CollisionMask ?? CollisionLayers.Default, global.Origin, global.Rotation);
                _bodyCount++;
                chunk.Bodies ??= [];
                while (chunk.Bodies.Count <= l)
                    chunk.Bodies.Add(null);
                chunk.Bodies[l] = record;
            }
            else if (set!.PhysicsLayers[l] is { } physicsLayer)
            {
                record.Layer = physicsLayer.CollisionLayer;
                record.Mask = physicsLayer.CollisionMask;
            }

            _space.SetTileBodyShapes(record, _geometry, set!.PhysicsLayers[l]?.PhysicsMaterial);
        }
    }

    private void DestroyBodies(TileChunk chunk)
    {
        if (chunk.Bodies is not { } bodies)
            return;
        foreach (var record in bodies)
            if (record is not null)
                DestroyBody(record);
        chunk.Bodies = null;
    }

    private void DestroyBody(BodyRecord2D record)
    {
        _space.DestroyTileBody(record);
        _bodyCount--;
    }

    /// <summary>Outlines of every shape (world pixels).</summary>
    internal void DrawDebug(DebugLines lines, Vector4 color)
    {
        foreach (var chunk in _layer.Chunks)
            if (chunk.Bodies is { } bodies)
                foreach (var record in bodies)
                    if (record is not null)
                        _space.DrawTileBodyDebug(lines, record, color);
    }

    internal void OnSpaceDisposed()
    {
        _disposed = true;
        foreach (var chunk in _layer.Chunks)
        {
            chunk.Bodies = null;
            chunk.PhysicsDirty = false;
        }

        _dirty.Clear();
        _bodyCount = 0;
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        foreach (var chunk in _layer.Chunks)
        {
            DestroyBodies(chunk);
            chunk.PhysicsDirty = false;
        }

        _dirty.Clear();
        _disposed = true;
        _space.RemoveTileLayer(this);
    }
}

public sealed partial class PhysicsSpace2D
{
    private static readonly Vector4 TileColor = new(0.35f, 0.85f, 0.55f, 1f);

    private readonly List<TileBodies2D> _tileLayers = [];
    private readonly List<TileBodies2D> _dirtyTileLayers = [];

    /// <summary>True when a tile layer draws its shapes whatever the debug setting (<see cref="DebugVisibilityMode.ForceShow"/>).</summary>
    internal bool HasForcedTileDebug
    {
        get
        {
            foreach (var tiles in _tileLayers)
                if (tiles.Layer.CollisionVisibilityMode == DebugVisibilityMode.ForceShow)
                    return true;
            return false;
        }
    }

    /// <summary>Static bodies of every tile layer in this space.</summary>
    internal int TileBodyCount
    {
        get
        {
            var count = 0;
            foreach (var tiles in _tileLayers)
                count += tiles.BodyCount;
            return count;
        }
    }

    internal TileBodies2D AddTileLayer(TileMapLayer layer)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var tiles = new TileBodies2D(this, layer);
        _tileLayers.Add(tiles);
        return tiles;
    }

    internal void RemoveTileLayer(TileBodies2D tiles)
    {
        _tileLayers.Remove(tiles);
        if (tiles.InDirtyList)
        {
            tiles.InDirtyList = false;
            _dirtyTileLayers.Remove(tiles);
        }
    }

    internal void MarkTileLayerDirty(TileBodies2D tiles)
    {
        if (tiles.InDirtyList)
            return;
        tiles.InDirtyList = true;
        _dirtyTileLayers.Add(tiles);
    }

    private void FlushTileLayers()
    {
        if (_dirtyTileLayers.Count == 0)
            return;
        for (var i = 0; i < _dirtyTileLayers.Count; i++)
        {
            _dirtyTileLayers[i].InDirtyList = false;
            _dirtyTileLayers[i].Flush();
        }

        _dirtyTileLayers.Clear();
    }

    internal BodyRecord2D CreateTileBody(TileMapLayer layer, uint collisionLayer, uint collisionMask, Vector2 position, float rotation)
    {
        var record = new BodyRecord2D(null, layer, this, ++_sequence)
        {
            Kind = PhysicsBodyKind.Static,
            Layer = collisionLayer,
            Mask = collisionMask,
        };
        record.PreviousPosition = record.CurrentPosition = position;
        record.PreviousRotation = record.CurrentRotation = rotation;
        var def = b2DefaultBodyDef();
        def.type = B2BodyType.b2_staticBody;
        def.position = ToB2(position / PixelsPerMeter);
        def.rotation = b2MakeRot(rotation);
        def.userData = B2UserData.Ref(record);
        record.Body = b2CreateBody(_world, def);
        record.HasBody = true;
        return record;
    }

    internal void TeleportTileBody(BodyRecord2D record, Vector2 position, float rotation)
    {
        if (!record.HasBody)
            return;
        WakeTouching(record); // bodies resting on the old pose
        b2Body_SetTransform(record.Body, ToB2(position / PixelsPerMeter), b2MakeRot(rotation));
        record.PreviousPosition = record.CurrentPosition = position;
        record.PreviousRotation = record.CurrentRotation = rotation;
        WakeTouching(record);
    }

    // Replaces the body's shapes.
    internal void SetTileBodyShapes(BodyRecord2D record, List<ShapeGeometry2D> shapes, PhysicsMaterial? material)
    {
        if (!record.HasBody)
            return;
        WakeTouching(record);
        foreach (var shape in record.Shapes)
        {
            _shapes.Remove(Key(shape.Id));
            b2DestroyShape(shape.Id, false);
        }

        record.ClearShapes();
        var def = TileShapes.Definition(record.Layer, record.Mask, material);
        def.enableSensorEvents = true;
        def.userData = B2UserData.Ref(record);
        foreach (var geometry in shapes)
        {
            var id = b2CreatePolygonShape(record.Body, def, geometry.Polygon);
            if (id.index1 == 0)
                continue;
            record.AddShape(id, geometry, owner: null);
            _shapes[Key(id)] = new ShapeRef(record, null, record.Shapes.Count - 1);
        }

        WakeInBounds(record.Body);
    }

    // New shapes do not wake sleeping bodies resting where they appear: wake every dynamic body in the chunk's bounds.
    internal void WakeInBounds(B2BodyId tiles)
    {
        if (b2Body_GetShapeCount(tiles) == 0)
            return;
        var aabb = b2Body_ComputeAABB(tiles);
        foreach (var id in SpaceQuery2D.Own.Overlap(_world, aabb, uint.MaxValue, tiles))
        {
            var body = b2Shape_GetBody(id);
            if (b2Body_GetType(body) == B2BodyType.b2_dynamicBody)
                b2Body_SetAwake(body, true);
        }
    }

    internal void DestroyTileBody(BodyRecord2D record)
    {
        if (record.Removed)
            return;
        record.Removed = true;
        foreach (var shape in record.Shapes)
            _shapes.Remove(Key(shape.Id));
        record.ClearShapes();
        if (record.HasBody && !_disposed)
        {
            WakeTouching(record);
            b2DestroyBody(record.Body);
        }

        record.HasBody = false;
        EmitExitsForRemoved(record);
    }

    private void DrawTileLayersDebug(DebugLines lines, bool forcedOnly)
    {
        if (_tileLayers.Count == 0)
            return;
        FlushTileLayers(); // the editor does not step: show the cells as they are now
        foreach (var tiles in _tileLayers)
        {
            var mode = tiles.Layer.CollisionVisibilityMode;
            if (mode == DebugVisibilityMode.ForceHide || (forcedOnly && mode != DebugVisibilityMode.ForceShow) || !tiles.Layer.IsVisibleInTree())
                continue;
            tiles.DrawDebug(lines, TileColor);
        }
    }

    internal void DrawTileBodyDebug(DebugLines lines, BodyRecord2D record, Vector4 color)
    {
        if (!record.HasBody)
            return;
        var transform = Transform2D.FromTrs(record.CurrentPosition, record.CurrentRotation, Vector2.One);
        Span<Vector2> points = stackalloc Vector2[TilePolygons.MaxVertices];
        foreach (var geometry in record.Geometry)
        {
            var polygon = geometry.Polygon;
            var n = polygon.count;
            for (var i = 0; i < n; i++)
                points[i] = ToNumerics(polygon.vertices[i]) * PixelsPerMeter;
            lines.AddPolygon2D(transform, points[..n], color);
        }
    }
}
