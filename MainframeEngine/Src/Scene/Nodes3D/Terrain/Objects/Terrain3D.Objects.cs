using System.Globalization;
using System.Numerics;

namespace MainframeEngine;

// G8a.9 (docs/worlds/terrain.md#objects): each scattered object is its scene, instanced under an unowned "Objects"
// container (never saved) on the ground at (X, HeightAt − SinkMeters × scale, Z). A scene root implementing
// ITerrainObject gets its id and terrain before it enters the tree. Height and water edits put the instances in the
// touched area back on the ground; a change to the type list or a type re-spawns them all.
public sealed partial class Terrain3D
{
    private readonly Dictionary<int, Node3D> _objectNodes = [];
    private Action<TerrainObjectChange>? _onObjectsChanged;
    private Node3D? _objectsRoot;
    private int _objectsVersion;
    private int _objectTypesStamp;

    /// <summary>The number of scattered objects (<see cref="TerrainData.Objects"/>).</summary>
    public int ObjectCount => Data?.Objects.Count ?? 0;

    /// <summary>The unowned container of the object nodes (null before the terrain is built).</summary>
    public Node3D? ObjectsRoot => _objectsRoot;

    /// <summary>Object <paramref name="id"/>'s node, or null (no such object, no scene for its type, or not built yet).</summary>
    public Node3D? GetObjectNode(int id) => _objectNodes.GetValueOrDefault(id);

    /// <summary>
    /// Removes object <paramref name="id"/> from the data; its node is freed at the end of the frame (safe from the
    /// object's own script). False when there is none.
    /// </summary>
    public bool RemoveObject(int id) => Data is { } data && data.RemoveObject(id);

    // From Build, after the foliage child.
    private void SpawnObjects()
    {
        var data = Data!;
        _objectsRoot = new Node3D { Name = "Objects" };
        AddChild(_objectsRoot); // unowned: generated, never saved
        foreach (var o in data.Objects)
            SpawnObject(o);
        _objectsVersion = data.ObjectsVersion;
        _objectTypesStamp = _ground!.ObjectTypesStamp();
    }

    // From FreeChunks.
    private void FreeObjects()
    {
        _objectNodes.Clear();
        _objectsRoot?.Free();
        _objectsRoot = null;
    }

    private void RespawnObjects()
    {
        FreeObjects();
        SpawnObjects();
    }

    private void SubscribeObjects(TerrainData data)
    {
        _onObjectsChanged ??= OnObjectsChanged;
        data.ObjectsChanged -= _onObjectsChanged;
        data.ObjectsChanged += _onObjectsChanged;
    }

    private void UnsubscribeObjects(TerrainData data)
    {
        if (_onObjectsChanged is not null)
            data.ObjectsChanged -= _onObjectsChanged;
    }

    // Entering the tree, and every frame: catches up with changes made while the terrain was out of the tree, and with
    // edits to the type list (an added scene variant, a new sink depth). Allocation-free when nothing changed.
    private void SyncObjects()
    {
        if (Data is not { } data || _objectsRoot is null)
            return;
        if (_objectsVersion != data.ObjectsVersion || _objectTypesStamp != _ground!.ObjectTypesStamp())
            RespawnObjects();
    }

    private void OnObjectsChanged(TerrainObjectChange change)
    {
        if (Data is not { } data || _objectsRoot is null)
            return;
        if (change.Added)
            SpawnObject(change.Instance);
        else if (_objectNodes.Remove(change.Instance.Id, out var node))
            node.QueueFree(); // the object's own script may be the caller
        _objectsVersion = data.ObjectsVersion;
    }

    private void SpawnObject(TerrainObject o)
    {
        if (_ground!.TypeOf(o) is not { Scenes.Length: > 0 } type)
            return;
        var scene = type.Scenes[(int)(VariantHash(o.Id) % (uint)type.Scenes.Length)];
        if (scene?.Instantiate() is not Node3D node)
            return;
        if (node is ITerrainObject terrainObject)
        {
            terrainObject.TerrainObjectId = o.Id;
            terrainObject.Terrain = this;
        }

        node.Name = "Object" + o.Id.ToString(CultureInfo.InvariantCulture);
        PlaceObject(type, o, node);
        _objectNodes[o.Id] = node;
        _objectsRoot!.AddChild(node);
    }

    private void PlaceObject(ScatterObjectType type, TerrainObject o, Node3D node)
    {
        var place = _ground!.PlaceOf(type, o);
        node.Position = place.Translation;
        node.RotationDegrees = new Vector3(0f, o.YawDegrees, 0f);
        node.Scale = place.Scale;
    }

    // After a height or water edit of vertex rectangle `rect`: instances over its triangles go back onto the ground.
    private void ReheightObjects(Rect2I rect)
    {
        if (_ground is not { } ground || _objectNodes.Count == 0)
            return;
        foreach (var o in ground.Data.Objects)
            if (ground.StandsOn(o, rect) && _objectNodes.TryGetValue(o.Id, out var node) && ground.TypeOf(o) is { } type)
                PlaceObject(type, o, node);
    }

    /// <inheritdoc cref="TerrainGround.VariantHash"/>
    public static uint VariantHash(int id) => TerrainGround.VariantHash(id);
}
