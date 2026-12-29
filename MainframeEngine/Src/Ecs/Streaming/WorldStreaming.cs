namespace MainframeEngine.Ecs;

/// <summary>
/// Brings the cells of <see cref="StreamedWorld"/>s into the world and out of it (#445, docs/engine/world-streaming.md): a world resource, for systems that ask whether a place is there. The scene tree
/// runs it at the start of every frame. Workers read the files; the entities come in slices, so that no frame has to make a whole cell.
/// </summary>
public sealed class WorldStreaming : IDisposable
{
    private const int LoadsAtOnce = 2;
    private const int FarLoadsAtOnce = 8; // a stand-in is small, and a large land has a thousand

    private static readonly Comparison<StreamedCell> s_byDistance = static (a, b) => (a.IsFar, a.Distance, a.Place.X, a.Place.Y).CompareTo((b.IsFar, b.Distance, b.Place.X, b.Place.Y));

    private static readonly Comparison<(Key Key, double Distance)> s_wantedByDistance =
        static (a, b) => (a.Key.IsFar, a.Distance, a.Key.Place.X, a.Key.Place.Y).CompareTo((b.Key.IsFar, b.Distance, b.Key.Place.X, b.Key.Place.Y));

    private readonly record struct Key(ResourceHandle<StreamedCells> Handle, Vector2I Place, bool IsFar);

    private readonly struct Source((double X, double Z) place, float radius, float ahead, float far)
    {
        public readonly (double X, double Z) Place = place;
        public readonly float Radius = radius;
        public readonly float Ahead = ahead;
        public readonly float Far = far;

        public float RadiusOf(bool isFar) => isFar ? Far : Radius;
    }

    private readonly World _world;
    private readonly Query _sourcesQuery;
    private readonly Query _worlds;
    private readonly List<Source> _sources = [];
    private readonly List<ResourceHandle<StreamedCells>> _streamed = [];
    private readonly List<StreamedCell> _cells = []; // nearest first, and their stand-ins after them
    private readonly List<(Key Key, double Distance)> _wanted = [];
    private readonly Dictionary<Key, int> _wantedAt = []; // the index in it, with several sources
    private readonly Dictionary<Key, StreamedCell> _byPlace = [];
    private bool _paces;

    internal WorldStreaming(World world)
    {
        _world = world;
        _sourcesQuery = world.Query<StreamingSource, LocalTransform>();
        _worlds = world.Query<StreamedWorld>();
    }

    /// <summary>How many entities may come, and how many may go, in a frame (default 1,000). A slice of 256 is the least that comes.</summary>
    public int EntitiesPerFrame
    {
        get;
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
            field = value;
        }
    } = 1000;

    /// <summary>Cells whose entities are all there.</summary>
    public int LoadedCells { get; private set; }

    /// <summary>Cells that are being read, or whose entities are coming.</summary>
    public int LoadingCells { get; private set; }

    /// <summary>
    /// Whether every cell within the <see cref="StreamingSource.Radius"/> of a source is there. False for a moment after a source jumped: a game that teleports the player waits for it. A loading
    /// screen does by itself.
    /// </summary>
    public bool IsSettled { get; private set; } = true;

    /// <summary><see cref="IsSettled"/>, and the stand-ins of the cells farther away are there too: for the end of a loading screen.</summary>
    internal bool IsComplete { get; private set; } = true;

    /// <summary>Whether what is at a place is there: also where no cell has a file.</summary>
    public bool IsLoaded(WorldPosition position)
    {
        foreach (var handle in _streamed)
        {
            if (handle.Value is { } cells && cells.CellAt(position) is var place && cells.Has(place)
                && !(_byPlace.TryGetValue(new Key(handle, place, false), out var cell) && cell.State == StreamedCellState.Loaded))
                return false;
        }

        return true;
    }

    /// <summary>Read the cells where they are asked for, and not on workers, so that they come in the same frame of every run (<c>--sync-load</c>, recorded input).</summary>
    internal bool LoadsHere { get; set; }

    /// <summary>One frame's part of the work, before anything else runs.</summary>
    internal void Advance()
    {
        if (_cells.Count == 0 && _worlds.IsEmpty)
        {
            (LoadedCells, LoadingCells, IsSettled, IsComplete) = (0, 0, true, true);
            return;
        }

        using var scope = EngineMarkers.Streaming.Auto();
        FindSources();
        Leave(); // those of the last frame's judgement: systems have seen the event by now
        Judge();
        Want();
        Enter();
        Count();
    }

    private void FindSources()
    {
        _sources.Clear();
        foreach (var chunk in _sourcesQuery)
        {
            var sources = chunk.ReadColumn<StreamingSource>();
            for (var row = 0; row < sources.Length; row++)
            {
                var cell = chunk.Has<WorldCell>() ? chunk.ReadColumn<WorldCell>()[row] : default;
                var position = new WorldPosition(cell, EntityPlace.In3D(chunk, row, cell));
                _sources.Add(new Source(StreamedCells.Metres(position), Math.Max(sources[row].Radius, 0f), Math.Max(sources[row].Ahead, 0f), sources[row].Far));
            }
        }

        _streamed.Clear();
        foreach (var chunk in _worlds)
        {
            foreach (ref readonly var it in chunk.ReadColumn<StreamedWorld>())
            {
                if (it.Cells.Value is not null && !_streamed.Contains(it.Cells))
                    _streamed.Add(it.Cells);
            }
        }
    }

    // How far the cells are now, and which of them have to go.
    private void Judge()
    {
        foreach (var cell in _cells)
        {
            var keeps = false;
            cell.Distance = double.MaxValue;
            if (_streamed.Contains(cell.Handle))
            {
                foreach (var source in _sources)
                {
                    if (cell.IsFar && !(source.Far > 0f))
                        continue;
                    var beyond = cell.Cells.Distance(cell.Place, source.Place) - source.RadiusOf(cell.IsFar);
                    cell.Distance = Math.Min(cell.Distance, beyond);
                    keeps |= beyond <= source.Ahead * 2f;
                }
            }

            cell.IsWanted = keeps;
            if (keeps)
                continue;
            if (cell.State == StreamedCellState.Loading)
                cell.Cancel();
            else if (cell.State is StreamedCellState.Entering or StreamedCellState.Loaded)
                BeginToLeave(cell);
        }
    }

    private void BeginToLeave(StreamedCell cell)
    {
        if (cell is { State: StreamedCellState.Loaded, IsFar: false })
        {
            _world.SendEvent(new CellStreamed(cell.Handle, cell.Place, IsLoaded: false));
            if (_byPlace.TryGetValue(new Key(cell.Handle, cell.Place, true), out var far))
                far.Show(_world, true);
        }

        cell.BeginToLeave();
    }

    // Starts to read the nearest of those that are close enough and not there.
    private void Want()
    {
        _wanted.Clear();
        _wantedAt.Clear();
        foreach (var handle in _streamed)
        {
            foreach (var source in _sources)
            {
                Want(handle, handle.Value!, source, isFar: false);
                if (source.Far > 0f)
                    Want(handle, handle.Value!, source, isFar: true);
            }
        }

        if (_wanted.Count == 0)
            return;
        _wanted.Sort(s_wantedByDistance);
        var (loading, loadingFar) = (0, 0);
        foreach (var cell in _cells)
        {
            if (cell.State == StreamedCellState.Loading)
                (loading, loadingFar) = cell.IsFar ? (loading, loadingFar + 1) : (loading + 1, loadingFar);
        }

        for (var i = 0; i < _wanted.Count; i++)
        {
            ref var busy = ref _wanted[i].Key.IsFar ? ref loadingFar : ref loading;
            if (!LoadsHere && busy >= (_wanted[i].Key.IsFar ? FarLoadsAtOnce : LoadsAtOnce))
                continue;
            busy++;
            var (key, distance) = _wanted[i];
            var cell = new StreamedCell(key.Handle.Value!, key.Handle, key.Place, key.IsFar) { Distance = distance, IsWanted = true };
            _byPlace.Add(key, cell);
            _cells.Add(cell);
            cell.Load(LoadsHere);
        }

        _cells.Sort(s_byDistance);
    }

    private void Want(ResourceHandle<StreamedCells> handle, StreamedCells cells, in Source source, bool isFar)
    {
        var reach = (double)source.RadiusOf(isFar) + source.Ahead;
        var first = cells.CellAt(source.Place.X - reach, source.Place.Z - reach);
        var last = cells.CellAt(source.Place.X + reach, source.Place.Z + reach);
        for (var x = first.X; x <= last.X; x++)
        {
            for (var z = first.Y; z <= last.Y; z++)
            {
                var place = new Vector2I(x, z);
                var distance = cells.Distance(place, source.Place);
                var key = new Key(handle, place, isFar);
                if (distance > reach || !(isFar ? cells.HasFar(place) : cells.Has(place)) || _byPlace.ContainsKey(key))
                    continue;
                AddWanted(key, distance - source.RadiusOf(isFar));
            }
        }
    }

    // Once, however many sources are near it.
    private void AddWanted(in Key key, double distance)
    {
        if (_sources.Count > 1)
        {
            if (_wantedAt.TryGetValue(key, out var at))
            {
                if (distance < _wanted[at].Distance)
                    _wanted[at] = (key, distance);
                return;
            }

            _wantedAt.Add(key, _wanted.Count);
        }

        _wanted.Add((key, distance));
    }

    // What is missing where it must be there comes at once: there is nothing to look at yet, or it is late.
    private void Enter()
    {
        var room = EntitiesPerFrame;
        foreach (var cell in _cells)
        {
            if (cell.State == StreamedCellState.Loading && cell.IsReady)
                cell.Finish();
            if (cell.State != StreamedCellState.Entering)
                continue;
            while (cell.State == StreamedCellState.Entering && (room > 0 || cell.Distance <= 0.0))
                room -= cell.Enter(_world);
            if (cell.State != StreamedCellState.Loaded)
                continue;
            if (cell.IsFar) // the cell itself may have been faster
                cell.Show(_world, !(_byPlace.TryGetValue(new Key(cell.Handle, cell.Place, false), out var near) && near.State == StreamedCellState.Loaded));
            else if (_byPlace.TryGetValue(new Key(cell.Handle, cell.Place, true), out var far))
                far.Show(_world, false);
            if (!cell.IsFar)
                _world.SendEvent(new CellStreamed(cell.Handle, cell.Place, IsLoaded: true));
        }
    }

    private void Leave()
    {
        var room = EntitiesPerFrame;
        for (var i = _cells.Count - 1; i >= 0; i--)
        {
            var cell = _cells[i];
            if (cell.State == StreamedCellState.Gone || (cell.State == StreamedCellState.Failed && !cell.IsWanted))
            {
                cell.Dispose(); // what was gone in the last frame already: nothing shows its meshes any more
                _byPlace.Remove(new Key(cell.Handle, cell.Place, cell.IsFar));
                _cells.RemoveAt(i);
            }
            else if (cell.State == StreamedCellState.Leaving && room > 0)
            {
                room -= cell.Leave(_world, room);
            }
        }
    }

    private void Count()
    {
        (LoadedCells, LoadingCells, IsSettled, IsComplete) = (0, 0, true, true);
        var showing = false; // the renderer still makes what it needs for some
        foreach (var cell in _cells)
        {
            if (cell.State == StreamedCellState.Loaded)
            {
                LoadedCells += cell.IsFar ? 0 : 1;
                showing |= cell.HasImages;
            }
            else if (cell.State is StreamedCellState.Loading or StreamedCellState.Entering)
            {
                LoadingCells += cell.IsFar ? 0 : 1;
                Miss(cell.IsFar, cell.Distance);
                showing |= cell.State == StreamedCellState.Entering;
            }
        }

        foreach (var (key, distance) in _wanted) // some wait for others to be read
        {
            if (!(_byPlace.TryGetValue(key, out var cell) && cell.State == StreamedCellState.Loaded))
                Miss(key.IsFar, distance);
        }

        foreach (var cell in _cells) // told to go, and wanted again before it had: it is read once it is gone
        {
            if (cell.State is (StreamedCellState.Gone or StreamedCellState.Leaving) && cell.IsWanted)
                Miss(cell.IsFar, cell.Distance);
        }

        // The renderer spreads the buffers and textures of new meshes over frames meanwhile.
        if (showing && !_paces)
            SceneLoadPacing.BeginStreaming();
        else if (!showing && _paces)
            SceneLoadPacing.EndStreaming();
        _paces = showing;
        foreach (var cell in _cells)
            cell.AgeImages(SceneLoadPacing.DeferredLastFrame > 0);

        void Miss(bool isFar, double distance)
        {
            if (distance > 0.0)
                return;
            IsComplete = false;
            IsSettled &= isFar;
        }
    }

    /// <summary>Takes the cells out whose <see cref="StreamedWorld"/> is gone, at once: another level comes.</summary>
    internal void DespawnOrphans()
    {
        if (_cells.Count == 0)
            return;
        FindSources();
        foreach (var cell in _cells)
        {
            if (_streamed.Contains(cell.Handle))
                continue;
            cell.IsWanted = false;
            if (cell.State == StreamedCellState.Loading)
                cell.Cancel();
            else if (cell.State is StreamedCellState.Entering or StreamedCellState.Loaded)
                BeginToLeave(cell);
            while (cell.State == StreamedCellState.Leaving)
                cell.Leave(_world, int.MaxValue);
        }
    }

    /// <summary>Waits for the cells that are being read, so that no worker makes components meanwhile (code reload).</summary>
    internal void WaitForWorkers()
    {
        foreach (var cell in _cells)
            cell.Wait();
    }

    /// <summary>Stops the workers and lets go of the files. The entities go with the world.</summary>
    public void Dispose()
    {
        foreach (var cell in _cells)
            cell.Dispose();
        _cells.Clear();
        _byPlace.Clear();
        if (_paces)
            SceneLoadPacing.EndStreaming();
        _paces = false;
    }
}
