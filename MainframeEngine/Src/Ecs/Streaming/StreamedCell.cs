using System.Runtime.InteropServices;

namespace MainframeEngine.Ecs;

internal enum StreamedCellState
{
    /// <summary>A worker reads it.</summary>
    Loading,

    /// <summary>Some of its entities are in the world.</summary>
    Entering,

    /// <summary>All of them are.</summary>
    Loaded,

    /// <summary>Told that it goes, and going.</summary>
    Leaving,

    /// <summary>Its entities are gone: what it was made of goes in the next frame.</summary>
    Gone,

    /// <summary>It could not be read. It is tried again once it was out of reach.</summary>
    Failed,
}

/// <summary>A cell of a streamed world that is not only a file: on its way into the world, there, or on its way out.</summary>
internal sealed class StreamedCell(StreamedCells cells, ResourceHandle<StreamedCells> handle, Vector2I place, bool isFar) : IDisposable
{
    /// <summary>Entities of a slice, unless more belong together.</summary>
    private const int SliceSize = 256;

    private readonly CancellationTokenSource _cancel = new();
    private Task? _worker;
    private ImagePrefetch? _images;
    private EntityScene? _scene;
    private readonly List<Resource> _made = []; // for this cell alone, and not from a file
    private List<Prefab> _slices = [];
    private List<Entity> _entities = [];
    private int _next; // the slice to enter, or the entity to leave
    private int _shownFrames;

    public StreamedCells Cells => cells;

    public ResourceHandle<StreamedCells> Handle => handle;

    public Vector2I Place => place;

    /// <summary>Whether it is only the stand-in for the cell.</summary>
    public bool IsFar => isFar;

    public StreamedCellState State { get; private set; }

    /// <summary>To the nearest source, less the radius it has to be there in: what is not there at 0 is missing.</summary>
    public double Distance { get; set; }

    /// <summary>Whether a source is near enough for it to stay.</summary>
    public bool IsWanted { get; set; }

    public bool IsReady => _worker is { IsCompleted: true };

    private string Path => isFar ? cells.FarPathOf(place) : cells.PathOf(place);

    /// <summary>Shows or hides a stand-in.</summary>
    public void Show(World world, bool visible)
    {
        foreach (var entity in _entities)
        {
            if (world.TryGet<MeshInstance>(entity, out var instance) && instance.Visible != visible)
                world.Get<MeshInstance>(entity).Visible = visible;
            if (world.TryGet<MultiMeshInstance>(entity, out var many) && many.Visible != visible)
                world.Get<MultiMeshInstance>(entity).Visible = visible;
            if (world.TryGet<Forest>(entity, out var trees) && trees.Visible != visible)
                world.Get<Forest>(entity).Visible = visible;
        }
    }

    /// <summary>Reads the file on a worker, or here and now.</summary>
    public void Load(bool now)
    {
        _images = ImagePrefetch.Begin();
        if (!now)
        {
            _worker = Task.Run(Read);
            return;
        }

        _worker = new Task(Read);
        _worker.RunSynchronously();
    }

    private void Read()
    {
        using var scope = EngineMarkers.LoadScene.Auto();
        _images!.CollectOnCurrentFlow();
        var token = _cancel.Token;
        token.ThrowIfCancellationRequested();
        if (cells.Land is { } land && land.Has(place))
        {
            _slices = isFar ? land.MakeFarTile(place, _made, token) : land.MakeTile(place, _made, token);
            Terrains.Prepare(_slices[0], token);
            Rivers.Prepare(_slices[0], token);
        }

        if (isFar ? cells.HasFarFile(place) : cells.HasFile(place))
        {
            var scene = _scene = ResourceLoader.Load<EntityScene>(Path);
            token.ThrowIfCancellationRequested();
            Terrains.Prepare(scene.Prefab, token);
            token.ThrowIfCancellationRequested();
            WalkableEntities3D.Prepare(scene.Prefab, token);
            Rivers.Prepare(scene.Prefab, token);
            TreeInstances.Prepare(scene.Prefab, token);
            Forests.Prepare(scene.Prefab, token);
            _slices = [.. _slices, .. Slice(scene.Prefab)];
        }

        _entities = new List<Entity>(_slices.Sum(static slice => slice.Count));
        _images.WhenAll().Wait(token);
    }

    /// <summary>The prefab in parts that can come into a world one after the other: nothing in one is attached to or refers to something in another.</summary>
    internal static List<Prefab> Slice(Prefab prefab)
    {
        if (prefab.Count <= SliceSize)
            return [prefab];
        using var world = new World();
        world.Spawn(prefab);
        var slices = new List<Prefab>();
        var slice = new List<Entity>();
        foreach (var group in EntityGroups.Of(world))
        {
            if (slice.Count > 0 && slice.Count + group.Count > SliceSize)
                Cut();
            slice.AddRange(group);
        }

        Cut();
        return slices;

        void Cut()
        {
            slices.Add(Prefab.Capture(world, slice));
            slice.Clear();
        }
    }

    /// <summary>Waits until the worker is done, however it ended.</summary>
    public void Wait()
    {
        try
        {
            _worker?.Wait();
        }
        catch (AggregateException)
        {
            // Finish reports it.
        }
    }

    /// <summary>Takes up what the worker did.</summary>
    public void Finish()
    {
        if (_worker!.IsCompletedSuccessfully)
        {
            State = StreamedCellState.Entering;
            return;
        }

        var error = _worker.Exception?.GetBaseException();
        if (error is not (null or OperationCanceledException) && !_cancel.IsCancellationRequested)
            Log.Error($"[Streaming] The cell {place.X}, {place.Y} of '{cells.ResourcePath}' cannot be loaded: {error.Message}");
        Release();
        // One that was told to stop and is wanted again by now has nothing wrong with it: it is read again at once.
        State = _cancel.IsCancellationRequested ? StreamedCellState.Gone : StreamedCellState.Failed;
    }

    /// <summary>Spawns the next slice.</summary>
    /// <returns>How many entities.</returns>
    public int Enter(World world)
    {
        var slice = _slices[_next++];
        var first = _entities.Count;
        CollectionsMarshal.SetCount(_entities, first + slice.Count);
        world.Spawn(slice, CollectionsMarshal.AsSpan(_entities)[first..]);
        if (_next == _slices.Count)
        {
            State = StreamedCellState.Loaded;
            _slices = [];
        }

        return slice.Count;
    }

    /// <summary>Begins to leave, from the next call of <see cref="Leave"/> on.</summary>
    public void BeginToLeave()
    {
        State = StreamedCellState.Leaving;
        _next = 0;
    }

    /// <summary>Despawns up to <paramref name="most"/> of the entities, with everything attached to them.</summary>
    /// <returns>How many.</returns>
    public int Leave(World world, int most)
    {
        var count = Math.Min(most, _entities.Count - _next);
        world.Hierarchy.Despawn(CollectionsMarshal.AsSpan(_entities).Slice(_next, count));
        _next += count;
        if (_next == _entities.Count)
            State = StreamedCellState.Gone;
        return count;
    }

    /// <summary>Stops the worker as soon as it looks.</summary>
    public void Cancel() => _cancel.Cancel();

    /// <summary>Whether the renderer may still ask for the images its textures are made from.</summary>
    public bool HasImages => _images is not null;

    /// <summary>Lets go of the images once the renderer had some frames for them.</summary>
    /// <param name="waits">Whether it left some for later.</param>
    public void AgeImages(bool waits)
    {
        if (_images is null || State != StreamedCellState.Loaded || waits || ++_shownFrames < 4)
            return;
        _images.Dispose();
        _images = null;
    }

    /// <summary>Lets go of the file, and of the meshes, materials and textures that only this cell used. No entity may have them any more.</summary>
    public void Release()
    {
        _images?.Dispose();
        _images = null;
        if (_scene is not null)
            ResourceLoader.Release(_scene, withHandles: true);
        _scene = null;
        foreach (var resource in _made)
            ResourceLoader.Unload(resource, withHandles: true);
        _made.Clear();
        _slices = [];
    }

    public void Dispose()
    {
        Cancel();
        Wait();
        Release();
        _cancel.Dispose();
    }
}
