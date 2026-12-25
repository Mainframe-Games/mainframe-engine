using System.Numerics;
using MainframeEngine.Audio;
using MainframeEngine.Ecs;

namespace MainframeEngine;

// The sounds of what scrapes and rolls (docs/audio/impacts.md#scraping-and-rolling). The audio thread makes them: see SlideSource.
public sealed partial class AudioServer
{
    private const float Creep = 0.1f; // m/s: what lies on a slope has as much, from the gravity of one step
    private const double SlideHold = 0.12; // seconds without contact, such as over a gap between two tiles
    private const float SlideFade = 0.08f;
    private const double SlideRetry = 0.25; // after its voice was taken
    private const double SlideWall = 0.2; // how often it is looked at what is before it

    private readonly List<Slide> _slides = []; // a few: those that can be heard

    /// <summary>
    /// Plays <paramref name="sound"/> as something that scrapes or rolls, until it is stopped (<see cref="Stop"/>). Tell how it moves on with <see cref="SetSlide"/>.
    /// Returns an invalid handle when every voice of the bus is busy with sounds of higher priority.
    /// </summary>
    /// <param name="sound">How it sounds when it is hit.</param>
    /// <param name="motion">How it moves, and how large it is.</param>
    /// <param name="bus">The bus it plays on.</param>
    /// <param name="volumeDb">On top of what the motion gives.</param>
    /// <param name="position">Where, in the world.</param>
    /// <param name="priority">When the bus has no voice left, the lowest goes first.</param>
    /// <param name="whilePaused">It goes on while the tree is paused.</param>
    public AudioVoiceHandle PlaySlide(ImpactSound sound, in SlideMotion motion, string bus = "SFX", float volumeDb = 0f, Vector3? position = null, int priority = 0, bool whilePaused = false)
    {
        ArgumentNullException.ThrowIfNull(sound);
        return PlaySlide(sound, motion, bus, volumeDb, position, priority, whilePaused, from: default);
    }

    private AudioVoiceHandle PlaySlide(ImpactSound sound, in SlideMotion motion, string bus, float volumeDb, Vector3? position, int priority, bool whilePaused, Entity from)
    {
        if (sound.GetSource() is not ImpactProgram program)
            return default;
        var handle = PlayOneShot(sound, program.Slide, bus, volumeDb, 1f, position, priority, whilePaused, new ImpactHit(0f) { Size = motion.Size }, from);
        SetSlide(handle, motion);
        return handle;
    }

    /// <summary>What <see cref="PlaySlide"/> started moves differently now; at rest it is silent. False when the voice has ended or plays something else.</summary>
    /// <param name="handle">The voice, from <see cref="PlaySlide"/>.</param>
    /// <param name="motion">How it moves.</param>
    /// <param name="position">Where it is now, for one that was started at a place.</param>
    public bool SetSlide(AudioVoiceHandle handle, in SlideMotion motion, Vector3? position = null)
    {
        if (!IsCurrent(handle) || _slots[handle.Index].Source is not SlideProgram)
            return false;
        ref var slot = ref _slots[handle.Index];
        if (position is { } place)
            slot.OneShotPosition = place;
        SetParameter(ref slot, 0, SlideProgram.Limit(motion.Scrape, 100f));
        SetParameter(ref slot, 1, SlideProgram.Limit(motion.Roll, 100f));
        SetParameter(ref slot, 2, SlideProgram.Limit(motion.Load, 1e9f));
        return true;
    }

    // Before the play command, as PrepareImpact.
    private uint PrepareSlide(int index, ref VoiceSlot slot, SlideProgram program)
    {
        _graph.Voices[index].Slide ??= new SlideSource(SampleRate);
        slot.Parameters ??= new float[GranularSound.MaxParameters];
        slot.Parameters.AsSpan(0, SlideSource.Parameters).Clear();
        slot.ParametersToSend = 0;
        slot.ParametersSentAt = -1;
        return program.Of.Seed != 0 ? program.Of.Seed : _random = AudioRandom.Next(_random);
    }

    // What the bodies of the world move over. Each has one voice, for the loudest of what it touches.
    private void PlaySlides(World world)
    {
        var space = Tree!.Servers.Get<PhysicsServer3D>()?.Space;
        if (space is not null)
        {
            foreach (ref readonly var pair in space.Entities.Touching)
            {
                var (body, other) = (Entity.FromBits(pair.Of), Entity.FromBits(pair.Other));
                if (pair.Hit.Velocity.LengthSquared() == 0f || !world.TryGet<Body3D>(body, out var one) || !world.TryGet<Body3D>(other, out var two))
                    continue;
                var (first, second) = (world.Has<ImpactSounds>(body), !two.ReportsContacts && world.Has<ImpactSounds>(other)); // else it has a pair of its own
                if (!(first || second))
                    continue;

                var slip = Across(pair.Hit.Velocity, pair.Hit.Normal);
                var roll = Math.Max(RollOf(world, body, slip, pair.Hit), RollOf(world, other, -slip, pair.Hit));
                var motion = new SlideMotion(Math.Max(0f, slip.Length() - Creep), 0f) { Roll = Math.Max(0f, roll - Creep) };
                if (motion.Scrape == 0f && motion.Roll == 0f)
                    continue;
                var weight = space.Gravity.Length() * Math.Min(MassOf(one), MassOf(two)); // the lighter one lies on the other, most of the time
                if (first)
                    AddSlide(world, body, pair.Hit.Position, motion, weight);
                if (second)
                    AddSlide(world, other, pair.Hit.Position, motion, weight);
            }
        }

        for (var i = _slides.Count - 1; i >= 0; i--)
        {
            var slide = _slides[i];
            if (UpdateSlide(world, ref slide))
            {
                _slides[i] = slide;
                continue;
            }

            if (IsCurrent(slide.Voice))
                Release(slide.Voice.Index, sendStop: true, SlideFade);
            _slides[i] = _slides[^1];
            _slides.RemoveAt(_slides.Count - 1);
            if (i < _slides.Count && world.IsAlive(_slides[i].Entity) && world.Has<ImpactSounds>(_slides[i].Entity))
                world.Get<ImpactSounds>(_slides[i].Entity).Slide = i + 1;
        }
    }

    private void AddSlide(World world, Entity entity, Vector3 position, SlideMotion motion, float weight)
    {
        ref readonly var sounds = ref world.Read<ImpactSounds>(entity);
        if (sounds.SlideVolumeDb <= AudioMath.SilenceDb || sounds.Sound.Value is not { } sound || sound.GetSource() is not ImpactProgram program)
            return;
        var (size, _) = SizeOf(world, entity, sounds, position);
        if (float.IsPositiveInfinity(weight)) // nobody said how heavy it is
            weight = 9.81f * 1000f * MathF.Pow(size > 0f ? size : program.Size, 3f);
        var gain = Math.Max(program.SlideGainOf(weight, motion.Scrape), program.SlideGainOf(weight, motion.Roll)) * AudioMath.DbToLinear(sounds.VolumeDb + sounds.SlideVolumeDb)
            * AudioMath.Attenuation(AttenuationModel.Inverse, Vector3.Distance(_listener3D.Origin, position), 1f, 0f);
        if (!(gain > Audible))
            return;

        var index = sounds.Slide - 1;
        var known = (uint)index < (uint)_slides.Count && _slides[index].Entity == entity;
        var slide = known ? _slides[index] : new Slide { Entity = entity };
        if (known && slide.SeenAt == _clock && slide.Gain >= gain)
            return;
        (slide.SeenAt, slide.Gain, slide.Position) = (_clock, gain, position);
        slide.Motion = motion with { Load = weight, Size = size };
        if (known)
        {
            _slides[index] = slide;
            return;
        }

        _slides.Add(slide);
        world.Get<ImpactSounds>(entity).Slide = _slides.Count;
    }

    // False when it is over.
    private bool UpdateSlide(World world, ref Slide slide)
    {
        if (_clock - slide.SeenAt > SlideHold || !world.TryGet<ImpactSounds>(slide.Entity, out var sounds) || sounds.Sound.Value is not { } sound)
            return false;
        if (slide.SeenAt != _clock)
            return true;
        if (IsCurrent(slide.Voice))
        {
            SetSlide(slide.Voice, slide.Motion, slide.Position);
            if (HasOccluders && _clock - slide.WallAt >= SlideWall)
            {
                slide.WallAt = _clock;
                _slots[slide.Voice.Index].OneShotWall = WallBefore(slide.Position, slide.Entity);
            }
        }
        else if (_clock >= slide.RetryAt)
        {
            (slide.RetryAt, slide.WallAt) = (_clock + SlideRetry, _clock);
            slide.Voice = PlaySlide(sound, slide.Motion, sounds.Bus.Value, sounds.VolumeDb + sounds.SlideVolumeDb, slide.Position, sounds.Priority, whilePaused: false, slide.Entity);
        }

        return true;
    }

    private static Vector3 Across(Vector3 velocity, Vector3 normal) => velocity - Vector3.Dot(velocity, normal) * normal;

    // How fast a body that spins goes over the other one: as fast as its middle and its surface both do. slip is its surface's way over the other's.
    private float RollOf(World world, Entity entity, Vector3 slip, in EntityPairs.Hit hit)
    {
        if (!world.TryGet<BodyVelocity3D>(entity, out var velocity) || velocity.Angular == Vector3.Zero
            || !EntityPlace.TryPlace(world, entity, Tree!.Root.World3D.OriginCell, out var place))
            return 0f;
        var spin = Across(Vector3.Cross(velocity.Angular, hit.Position - place.Origin), hit.Normal);
        return Math.Min(spin.Length(), (slip - spin).Length());
    }

    private static float MassOf(in Body3D body) => body.Mode == BodyMode.Dynamic && body.Mass > 0f ? body.Mass : float.PositiveInfinity;

    private struct Slide
    {
        public Entity Entity;
        public AudioVoiceHandle Voice;
        public SlideMotion Motion;
        public Vector3 Position;
        public float Gain;
        public double SeenAt;
        public double RetryAt;
        public double WallAt;
    }
}
