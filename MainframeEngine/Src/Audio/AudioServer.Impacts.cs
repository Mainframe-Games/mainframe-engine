using System.Numerics;
using MainframeEngine.Audio;
using MainframeEngine.Ecs;

namespace MainframeEngine;

// The sounds of hits (docs/audio/impacts.md). The audio thread makes them: see ModalSource.
public sealed partial class AudioServer
{
    private const double RestAfterHit = 0.05; // a crate that lands on its edge touches more than once
    private const float LargestSize = 3f; // of what a collider is taken for: only a part of the ground rings

    private EventCursor<ContactBegan>? _contacts;
    private World? _contactsWorld;

    /// <summary>
    /// Plays <paramref name="sound"/> as something that is hit, once. With a <paramref name="position"/> it is heard from there, as with
    /// <see cref="PlayOneShot(AudioStream, string, float, float, Vector3?, int, bool)"/>. Returns an invalid handle when it cannot be heard, or every voice of the bus is busy with sounds of higher priority.
    /// </summary>
    /// <param name="sound">How it sounds.</param>
    /// <param name="hit">How hard it is hit, how large it is and where it is hit.</param>
    /// <param name="bus">The bus it plays on.</param>
    /// <param name="volumeDb">On top of what the hit gives.</param>
    /// <param name="position">Where, in the world.</param>
    /// <param name="priority">When the bus has no voice left, the lowest goes first.</param>
    /// <param name="whilePaused">It goes on while the tree is paused.</param>
    public AudioVoiceHandle PlayImpact(ImpactSound sound, in ImpactHit hit, string bus = "SFX", float volumeDb = 0f, Vector3? position = null, int priority = 0, bool whilePaused = false)
    {
        ArgumentNullException.ThrowIfNull(sound);
        return PlayImpact(sound, hit, bus, volumeDb, position, priority, whilePaused, from: default);
    }

    private AudioVoiceHandle PlayImpact(ImpactSound sound, in ImpactHit hit, string bus, float volumeDb, Vector3? position, int priority, bool whilePaused, Entity from)
    {
        if (sound.GetSource() is not ImpactProgram program)
            return default;
        var gain = program.GainOf(hit.Impulse) * AudioMath.DbToLinear(volumeDb);
        if (position is { } place)
            gain *= AudioMath.Attenuation(AttenuationModel.Inverse, Vector3.Distance(_listener3D.Origin, place), 1f, 0f);
        return gain > Audible ? PlayOneShot(sound, bus, volumeDb, 1f, position, priority, whilePaused, hit, from) : default; // most are too faint to take a voice from another
    }

    // Before the play command, which publishes the voice's ModalSource to the audio thread. Returns the seed of this hit.
    private uint PrepareImpact(int index, ImpactProgram program, ref ImpactHit? hit)
    {
        _graph.Voices[index].Modal ??= new ModalSource(SampleRate); // kept: later hits on this voice allocate nothing
        hit ??= new ImpactHit(program.FullImpulse);
        return program.Seed != 0 ? program.Seed : _random = AudioRandom.Next(_random);
    }

    // What the bodies of the world have hit since the last frame, and the steps of walkers.
    private void PlayImpacts()
    {
        var world = Tree?.WorldOrNull;
        if (!ReferenceEquals(world, _contactsWorld))
        {
            _contacts?.Dispose();
            _contactsWorld = world;
            _contacts = world?.ReadEvents<ContactBegan>();
            _steps?.Dispose();
            _steps = world?.ReadEvents<FootPlanted>();
            foreach (var slide in _slides)
                Stop(slide.Voice);
            _slides.Clear();
        }

        if (_contacts is null)
            return;
        PlaySteps(world!);
        foreach (ref readonly var contact in _contacts.Read())
        {
            PlayImpact(world!, contact.Body, contact);
            if (world!.TryGet<Body3D>(contact.Other, out var other) && !other.ReportsContacts) // else it has an event of its own
                PlayImpact(world, contact.Other, contact);
        }

        PlaySlides(world!);
    }

    private void PlayImpact(World world, Entity entity, in ContactBegan contact)
    {
        if (!world.TryGet<ImpactSounds>(entity, out var sounds) || sounds.QuietUntil > _clock || sounds.Sound.Value is not { } sound
            || !(-Vector3.Dot(contact.Velocity, contact.Normal) >= sounds.MinSpeed))
            return;
        var (size, edge) = SizeOf(world, entity, sounds, contact.Position);
        var hit = new ImpactHit(contact.Impulse) { Size = size, Edge = edge };
        if (PlayImpact(sound, hit, sounds.Bus.Value, sounds.VolumeDb, contact.Position, sounds.Priority, whilePaused: false, entity).IsValid)
            world.Get<ImpactSounds>(entity).QuietUntil = _clock + RestAfterHit;
    }

    // Its largest side, 0 when that is not known, and how far from its middle a place on it is.
    private (float Size, float Edge) SizeOf(World world, Entity entity, in ImpactSounds sounds, Vector3 at)
    {
        var size = sounds.Size > 0f ? sounds.Size : 0f;
        var edge = 0.7f;
        if (EntityPlace.TryPlace(world, entity, Tree!.Root.World3D.OriginCell, out var place) && world.TryGet<Collider3D>(entity, out var collider))
        {
            var scale = place.Basis.GetScale();
            var side = SideOf(collider.Shape.Value) * Math.Max(Math.Abs(scale.X), Math.Max(Math.Abs(scale.Y), Math.Abs(scale.Z)));
            if (size == 0f)
                size = Math.Min(side, LargestSize);
            if (side > 0f)
                edge = Math.Min(1f, Vector3.Distance(at, place.TransformPoint(collider.Offset)) / (side * 0.5f));
        }

        return (size, edge);
    }

    private static float SideOf(Shape3D? shape) => shape switch
    {
        BoxShape3D box => Math.Max(box.Size.X, Math.Max(box.Size.Y, box.Size.Z)),
        SphereShape3D sphere => sphere.Radius * 2f,
        CapsuleShape3D capsule => Math.Max(capsule.Height, capsule.Radius * 2f),
        CylinderShape3D cylinder => Math.Max(cylinder.Height, cylinder.Radius * 2f),
        _ => 0f,
    };
}
