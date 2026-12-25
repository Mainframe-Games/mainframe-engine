using System.Numerics;
using System.Runtime.InteropServices;
using MainframeEngine.Audio;
using MainframeEngine.Ecs;

namespace MainframeEngine;

// What is between the listener and a sound in 3D (docs/audio/audio.md#sounds-behind-walls).
public sealed partial class AudioServer
{
    private const int EmittersPerFrame = 32; // with up to three rays each
    private const double RestSeconds = 0.05; // before an emitter is looked at again
    private const double StaleSeconds = 0.5;
    private const float EaseSeconds = 0.05f; // which has done 95 % of a change after three of it
    private const float SideStep = 0.5f; // of the two rays beside the middle, in metres
    private const float OwnSpace = 0.2f; // around a sound, so that what it is mounted on is not in its way
    private const float OpenHz = 20000f;

    private readonly List<EmitterVoice> _behindWalls = []; // of this frame
    private int _nextBehindWalls;
    private int _rays;

    /// <summary>
    /// The layers of the bodies that sounds in 3D are muffled by, as in <see cref="Body3D.Layer"/>; 0, which is the default, is none. It is <c>audio.occluderLayers</c> in
    /// <c>project.mfproj</c>.
    /// </summary>
    public uint OccluderLayers { get; set; }

    private bool HasOccluders => OccluderLayers != 0 && Tree is not null;

    /// <summary>
    /// An emitter's <see cref="EmitterVoice.Params"/> are up to date but for what is in its way. It is offered a voice when that is known, if it has none.
    /// </summary>
    internal void Hear(EmitterVoice voice, Entity emitter, bool throughWalls)
    {
        if (HasOccluders && voice.Positional && !throughWalls)
        {
            voice.Emitter = emitter;
            _behindWalls.Add(voice);
        }
        else if (!voice.Handle.IsValid)
        {
            Offer(voice);
        }
    }

    // Once every emitter in 3D has been placed.
    private void HearThroughWalls()
    {
        _rays = 0;
        var voices = CollectionsMarshal.AsSpan(_behindWalls);
        var left = EmittersPerFrame;
        foreach (var voice in voices)
        {
            if (left > 0 && _clock - voice.WallAt > StaleSeconds)
            {
                Test(voice);
                left--;
            }
        }

        for (var i = 0; i < voices.Length && left > 0; i++)
        {
            _nextBehindWalls = _nextBehindWalls + 1 < voices.Length ? _nextBehindWalls + 1 : 0;
            var voice = voices[_nextBehindWalls];
            if (_clock - voice.WallAt > RestSeconds)
            {
                Test(voice);
                left--;
            }
        }

        var ease = 1f - MathF.Exp(-FrameDelta / EaseSeconds);
        foreach (var voice in voices)
        {
            voice.Wall += (voice.WallTo - voice.Wall) * ease;
            voice.Wall.Apply(ref voice.Params);
            voice.Loudness = LoudnessOf(voice, voice.Params.Gain);
            if (!voice.Handle.IsValid)
                Offer(voice);
        }

        voices.Clear();
        _behindWalls.Clear();
    }

    private void Test(EmitterVoice voice)
    {
        voice.WallTo = WallBefore(voice.Track.Position, voice.Emitter);
        if (!voice.Handle.IsValid && _clock - voice.WallAt > StaleSeconds)
            voice.Wall = voice.WallTo; // it is not heard yet
        voice.WallAt = _clock;
    }

    // A clear line is all that a sound needs. Where that is blocked, the rays to both sides tell a doorway from a wall.
    private Wall WallBefore(Vector3 place, Entity emitter)
    {
        var world = Tree!.WorldOrNull;
        if (world is not null)
        {
            while (!emitter.IsNull && !world.Has<Body3D>(emitter) && world.TryGet<Parent>(emitter, out var parent))
                emitter = parent.Value;
        }

        var ear = _listener3D.Origin;
        var way = place - ear;
        var length = way.Length();
        if (!(length > OwnSpace * 2f) || !Cast(ear, place, world, emitter, out var wall))
            return default;
        var side = Vector3.Cross(way, Vector3.UnitY);
        side = side.LengthSquared() > 1e-6f * length * length ? Vector3.Normalize(side) : Vector3.UnitX;
        Cast(ear, place + side * SideStep, world, emitter, out var left);
        Cast(ear, place - side * SideStep, world, emitter, out var right);
        return (wall + left + right) * (1f / 3f);
    }

    private bool Cast(Vector3 from, Vector3 to, World? world, Entity emitter, out Wall wall)
    {
        wall = default;
        _rays++;
        var way = to - from;
        if (!Tree!.Root.World3D.DirectSpaceState.RayCast(from, to - way * (OwnSpace / way.Length()), out var hit, OccluderLayers, emitter, hitFromInside: false))
            return false;
        var body = world is not null && world.TryGet<SoundTransmission>(hit.Entity, out var own) ? own : new SoundTransmission();
        wall = Wall.Of(body);
        return true;
    }

    /// <summary>What a wall does to a sound. Both add up and mix evenly, as they are on scales of hearing.</summary>
    /// <param name="Db">How much quieter.</param>
    /// <param name="Octaves">How far the cutoff is below <see cref="OpenHz"/>.</param>
    internal readonly record struct Wall(float Db, float Octaves)
    {
        public static Wall Of(in SoundTransmission body) =>
            new(Math.Clamp(body.TransmissionDb, AudioMath.SilenceDb, 0f), MathF.Log2(OpenHz / Math.Clamp(body.LowPassHz, 20f, OpenHz)));

        public static Wall operator +(Wall a, Wall b) => new(a.Db + b.Db, a.Octaves + b.Octaves);

        public static Wall operator -(Wall a, Wall b) => new(a.Db - b.Db, a.Octaves - b.Octaves);

        public static Wall operator *(Wall a, float by) => new(a.Db * by, a.Octaves * by);

        public void Apply(ref VoiceParams parameters)
        {
            if (Db < -0.01f)
                parameters.Gain *= AudioMath.DbToLinear(Db);
            if (Octaves > 0.01f)
            {
                var cutoff = OpenHz * MathF.Pow(2f, -Octaves);
                parameters.LowPassHz = parameters.LowPassHz > 0f ? Math.Min(parameters.LowPassHz, cutoff) : cutoff;
            }
        }
    }
}
