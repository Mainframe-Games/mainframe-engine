using System.Numerics;
using MainframeEngine.Audio;
using MainframeEngine.Ecs;

namespace MainframeEngine;

// The reverb of the place where the listener is (docs/audio/audio.md#the-reverb-of-a-place).
public sealed partial class AudioServer
{
    private const double SecondsBetweenLooks = 0.25;

    private readonly RoomMix _room;
    private readonly List<(AudioAcoustics Acoustics, AcousticsWorker Worker)> _rooms = [];
    private readonly List<Entity> _around = [];
    private readonly SphereShape3D _reach = new();
    private AcousticsWorker? _worker;
    private WorldCell _roomCell;
    private Vector3 _roomCentre; // as the physics has it
    private double _lookAt;
    private int _roomHash;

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
            _worker?.Pause();
            _worker = null;
            if (value is not null)
            {
                foreach (var (known, worker) in _rooms)
                {
                    if (known == value)
                        _worker = worker;
                }

                if (_worker is null)
                {
                    value.Prepare(SampleRate);
                    _worker = new AcousticsWorker(value, ownThread: _options.Device != AudioDeviceMode.NullManual);
                    _rooms.Add((value, _worker));
                }

                (_lookAt, _roomHash) = (0, 0);
            }

            _room.Acoustics = value;
        }
    }

    /// <summary>The layers of the static bodies that the <see cref="Acoustics"/> hear, as in <see cref="Body3D.Layer"/>. All of them at first.</summary>
    public uint AcousticsLayers { get; set; } = CollisionLayers.All;

    private void UpdateAcoustics()
    {
        if (_worker is not { } worker)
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
        var reach = Math.Max(_room.Acoustics!.Reach, 1f);
        if (_roomHash == 0 || space.Origin != _roomCell || !(Vector3.DistanceSquared(listener, _roomCentre) < reach * reach / 16f))
            (_roomHash, _roomCell, _roomCentre) = (0, space.Origin, listener);
        _reach.Radius = reach;
        _around.Clear();
        world.DirectSpaceState.IntersectShape(_reach, new Transform3D(Basis.Identity, _roomCentre - space.FromWorld), _around, AcousticsLayers);
        var hash = 1;
        foreach (var entity in _around)
            hash += space.Entities.HashOfStatic(entity); // in any order
        hash = hash != 0 ? hash : 1;
        if (hash == _roomHash)
            return;
        _roomHash = hash;
        var walls = new List<AcousticsWall>(_around.Count);
        foreach (var entity in _around)
        {
            if (space.Entities.TryGetStatic(entity, out var shape, out var place, out var reflection))
                walls.Add(new AcousticsWall(shape, new Transform3D(place.Basis, place.Origin - _roomCentre), reflection));
        }

        worker.Tell(walls);
    }

    // After the audio thread and the voices are gone.
    private void DisposeAcoustics()
    {
        foreach (var (acoustics, worker) in _rooms)
        {
            worker.Dispose();
            DisposeQuietly(acoustics);
        }

        _rooms.Clear();
        _worker = null;
    }
}
