using System.Numerics;
using MainframeEngine.Audio;
using MainframeEngine.Ecs;

namespace MainframeEngine;

// The reverb of the place where the listener is (docs/audio/audio.md#the-reverb-of-a-place).
public sealed partial class AudioServer
{
    private const double SecondsBetweenLooks = 0.25;
    private const double PathsAfterLast = 30; // seconds after the last sound behind a wall

    private readonly RoomMix _room;
    private readonly List<AudioAcoustics> _allAcoustics = [];
    private readonly List<Entity> _around = [];
    private readonly SphereShape3D _reach = new();
    private AcousticsWorker? _worker;
    private WorldCell _roomCell;
    private Vector3 _roomCentre; // as the physics has it
    private double _lookAt;
    private int _roomHash;
    private int _surfacesHash; // of the static ones, for the reverb
    private double _pathsUntil = -1;
    private bool _seeksPaths;

    /// <summary>
    /// Makes the reverb that sounds in 3D have where the listener is. Null, as at first, is none. The server keeps it, so that a game can go back and forth, and disposes it as it ends.
    /// </summary>
    public AudioAcoustics? Acoustics
    {
        get => _room.Acoustics;
        set
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (value == _room.Acoustics)
                return;
            if (value is not null && !_allAcoustics.Contains(value))
            {
                value.Prepare(SampleRate);
                _allAcoustics.Add(value);
            }

            _room.Acoustics = value;
            WantAcoustics();
        }
    }

    /// <summary>The layers of the static bodies that the <see cref="Acoustics"/> hear, as in <see cref="Body3D.Layer"/>. All of them at first.</summary>
    public uint AcousticsLayers { get; set; } = CollisionLayers.All;

    /// <summary>
    /// Whether sounds behind a wall are heard from the doorway that they come through, where that is louder than through the wall (docs/audio/audio.md#sounds-around-corners). On at first; it
    /// needs <see cref="OccluderLayers"/>.
    /// </summary>
    public bool AroundCorners { get; set; } = true;

    private void WantAcoustics()
    {
        if (_worker is null && _room.Acoustics is null && !_seeksPaths)
            return;
        _worker ??= new AcousticsWorker(ownThread: _options.Device != AudioDeviceMode.NullManual);
        _worker.Want(_room.Acoustics, _seeksPaths);
        (_lookAt, _roomHash, _surfacesHash) = (0, 0, 0); // everything is told again
    }

    private void UpdateAcoustics()
    {
        var seeksPaths = _clock <= _pathsUntil && HasOccluders && AroundCorners;
        if (seeksPaths != _seeksPaths)
        {
            _seeksPaths = seeksPaths;
            WantAcoustics();
        }

        if (_worker is not { } worker || (_room.Acoustics is null && !seeksPaths))
            return;
        _listener3D.Decompose(out _, out var turned, out _);
        _room.Turn(turned);
        if (Tree?.Root.World3D is not { PhysicsSpace: { } space } world)
        {
            worker.Tell(_listener3D.Origin);
            return;
        }

        var listener = _listener3D.Origin + space.FromWorld;
        if (_clock >= _lookAt)
        {
            _lookAt = _clock + SecondsBetweenLooks;
            LookAround(world, space, listener, worker);
        }

        worker.Tell(listener - _roomCentre);
    }

    // Around the same middle until the listener is well away from it, so that a walk through a level that stays as it is does not ask for a new one all the time.
    private void LookAround(World3D world, PhysicsSpace3D space, Vector3 listener, AcousticsWorker worker)
    {
        var reach = Math.Max(_room.Acoustics?.Reach ?? 0f, AcousticsWorker.LeastReach);
        if (_roomHash == 0 || space.Origin != _roomCell || !(Vector3.DistanceSquared(listener, _roomCentre) < reach * reach / 16f))
            (_roomHash, _surfacesHash, _roomCell, _roomCentre) = (0, 0, space.Origin, listener);
        _reach.Radius = reach;
        _around.Clear();
        world.DirectSpaceState.IntersectShape(_reach, new Transform3D(Basis.Identity, _roomCentre - space.FromWorld), _around, (_room.Acoustics is null ? 0 : AcousticsLayers) | (_seeksPaths ? OccluderLayers : 0));
        var (hash, surfaces) = (1, 1);
        foreach (var entity in _around)
        {
            var wall = space.Entities.HashOfWall(entity, out var isStatic);
            hash += wall; // in any order
            surfaces += isStatic ? wall : 0;
        }

        (hash, surfaces) = (hash != 0 ? hash : 1, surfaces != 0 ? surfaces : 1);
        var newSurfaces = surfaces != _surfacesHash;
        if (!newSurfaces && (hash == _roomHash || !_seeksPaths))
            return;
        (_roomHash, _surfacesHash) = (hash, surfaces);
        var walls = new List<AcousticsWall>(_around.Count);
        foreach (var entity in _around)
        {
            if (space.Entities.TryGetWall(entity, out var shape, out var place, out var reflection, out var layer, out var isStatic))
                walls.Add(new AcousticsWall(shape, new Transform3D(place.Basis, place.Origin - _roomCentre), reflection, isStatic && (layer & AcousticsLayers) != 0, (layer & OccluderLayers) != 0));
        }

        worker.Tell(walls, newSurfaces);
    }

    /// <summary>The way of a sound around what is between it and the listener: the first corner as the listener sees it, how long it is in metres, and how far it turns in radians.</summary>
    private bool FindWay(Vector3 place, out Vector3 corner, out float length, out float turn)
    {
        (corner, length, turn) = (place, 0f, 0f);
        if (!AroundCorners || !HasOccluders)
            return false;
        _pathsUntil = _clock + PathsAfterLast;
        if (!_seeksPaths || _worker is not { } worker || Tree!.Root.World3D.PhysicsSpace is not { } space || space.Origin != _roomCell)
            return false;
        var toRoom = space.FromWorld - _roomCentre;
        if (!worker.FindWay(place + toRoom, out corner, out length, out turn))
        {
            // What lies on a floor, or hangs from a ceiling, may be in a cell whose middle is on the other side.
            var beside = place + Vector3.UnitY * SoundPaths.Cell;
            if (!IsClear(beside, place) || !worker.FindWay(beside + toRoom, out corner, out length, out turn))
            {
                beside = place - Vector3.UnitY * SoundPaths.Cell;
                if (!IsClear(beside, place) || !worker.FindWay(beside + toRoom, out corner, out length, out turn))
                    return false;
            }
        }

        corner -= toRoom;
        return true;
    }

    private bool IsClear(Vector3 from, Vector3 to)
    {
        _rays++;
        return !Tree!.Root.World3D.DirectSpaceState.RayCast(from, from + (to - from) * 0.9f, out _, OccluderLayers);
    }

    // After the audio thread and the voices are gone.
    private void DisposeAcoustics()
    {
        _worker?.Dispose();
        _worker = null;
        foreach (var acoustics in _allAcoustics)
            DisposeQuietly(acoustics);
        _allAcoustics.Clear();
    }
}
