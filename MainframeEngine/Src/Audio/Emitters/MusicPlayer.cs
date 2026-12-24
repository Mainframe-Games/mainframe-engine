using MainframeEngine.Audio.Music;

namespace MainframeEngine.Ecs;

/// <summary>
/// Plays <see cref="AdaptiveMusic"/> (docs/audio/adaptive-music.md#music-as-an-entity). It needs no place.
/// Parameters, sections and stingers go to its <see cref="AdaptiveMusicInstance"/>, which <see cref="MusicPlayers.Of"/> has; what happens in the music is sent
/// as <see cref="MusicEvent"/>s.
/// </summary>
/// <param name="music">The music, from <see cref="ResourceHandle.Of{T}"/>.</param>
[Component]
public struct MusicPlayer(ResourceHandle<AdaptiveMusic> music)
{
    /// <summary>The music. Another one starts at once while <see cref="Playing"/>.</summary>
    public ResourceHandle<AdaptiveMusic> Music = music;

    /// <summary>The section it starts at; empty is where the music says.</summary>
    public StringName StartSection;

    /// <summary>The bus it plays on, as of its next start. The bus needs a free music voice (<see cref="AudioBusInfo.MusicVoices"/>).</summary>
    public AudioBusName Bus = "Music";

    /// <summary>
    /// It is to be heard. Setting it starts the music and clearing it stops it at once (<see cref="AdaptiveMusicInstance.Stop"/> ends it on a beat). It is
    /// cleared when the music has ended, or had no voice to play on.
    /// </summary>
    public bool Playing = true;

    /// <summary>Holds the music without stopping it. A paused game does too, unless <see cref="PlaysWhilePaused"/>.</summary>
    public bool Paused;

    /// <summary>Goes on while the game is paused.</summary>
    public bool PlaysWhilePaused;

    /// <summary>Volume in dB.</summary>
    public float VolumeDb;

    /// <summary>How far ahead transitions are scheduled, in seconds (a boundary closer than this moves to the next quantum).</summary>
    public float ScheduleAhead = 0.1f;

    internal int Slot; // in MusicPlayers, from 1

    /// <summary>No music yet.</summary>
    public MusicPlayer()
        : this(default)
    {
    }
}

/// <summary>What a <see cref="MusicEvent"/> says.</summary>
public enum MusicEventKind : byte
{
    /// <summary>The section <see cref="MusicEvent.Name"/> started.</summary>
    Section,

    /// <summary>A bar began.</summary>
    Bar,

    /// <summary>A beat.</summary>
    Beat,

    /// <summary>The music passed the marker <see cref="MusicEvent.Name"/>.</summary>
    Marker,

    /// <summary>It goes to the section <see cref="MusicEvent.Name"/> in <see cref="MusicEvent.Seconds"/>.</summary>
    Transition,

    /// <summary>It ended by itself.</summary>
    Finished,
}

/// <summary>An event (docs/engine/ecs.md#events) of the music of a <see cref="MusicPlayer"/>.</summary>
/// <param name="Player">The entity.</param>
/// <param name="Kind">What happened.</param>
/// <param name="Name">The section or marker; empty for the others.</param>
/// <param name="Bar">The bar in the section, from 1, of a bar or beat.</param>
/// <param name="Beat">The beat in the bar, from 1, of a beat.</param>
/// <param name="Seconds">How long until a transition.</param>
public readonly record struct MusicEvent(Entity Player, MusicEventKind Kind, StringName Name = default, int Bar = 0, int Beat = 0, float Seconds = 0f);

/// <summary>
/// The music of a world's <see cref="MusicPlayer"/>s, a resource: a system that asks for <c>ResMut&lt;MusicPlayers&gt;</c> sets parameters, goes to sections and
/// plays stingers through <see cref="Of"/>.
/// </summary>
public sealed class MusicPlayers
{
    private readonly World _world;
    private readonly Query _query;
    private readonly Action<Held> _release;
    private readonly Func<Held> _create;
    private EntitySlots<Held> _slots = new();
    private AudioServer? _server;

    internal MusicPlayers(World world)
    {
        _world = world;
        _query = world.Query<MusicPlayer>();
        _create = () => new Held(_world, _server!);
        _release = static held =>
        {
            held.Instance.Music = null; // stops it, and the next entity starts with fresh parameters
            held.Instance.Player = default;
        };
    }

    /// <summary>The music of <paramref name="entity"/>, playing or not. Null until its first frame, without a <see cref="MusicPlayer"/> or without sound.</summary>
    /// <param name="entity">The entity.</param>
    public AdaptiveMusicInstance? Of(Entity entity) =>
        _world.TryGet<MusicPlayer>(entity, out var player) && _slots.IsOf(player.Slot, entity) ? _slots[player.Slot].Instance : null;

    /// <summary>Once a frame, before the server moves its music on.</summary>
    internal void Update(AudioServer server, bool paused)
    {
        if (!ReferenceEquals(server, _server))
        {
            Clear();
            _slots = new EntitySlots<Held>(); // their instances are of the other server
            _server = server;
        }

        _slots.Begin();
        foreach (var chunk in _query)
        {
            var players = chunk.ReadColumn<MusicPlayer>();
            for (var i = 0; i < players.Length; i++)
            {
                var player = players[i];
                if (!_slots.Meet(player.Slot, chunk.Entities[i]))
                {
                    player.Slot = _slots.Give(chunk.Entities[i], _create);
                    var added = _slots[player.Slot];
                    (added.Instance.Player, added.Played) = (chunk.Entities[i], false);
                }

                var held = _slots[player.Slot];
                held.Instance.Held = paused && !player.PlaysWhilePaused;
                Update(held, ref player);
                if (player.Slot != players[i].Slot || player.Playing != players[i].Playing)
                    chunk.Column<MusicPlayer>()[i] = player;
            }
        }

        _slots.TakeBack(_release);
    }

    private static void Update(Held held, ref MusicPlayer player)
    {
        var instance = held.Instance;
        var music = player.Music.Value;
        (instance.Bus, instance.VolumeDb, instance.ScheduleAhead, instance.Paused) = (player.Bus.Value, player.VolumeDb, player.ScheduleAhead, player.Paused);
        if (!ReferenceEquals(instance.Music, music))
        {
            music?.Preload();
            instance.Music = music; // which stops the last one
            held.Played = false;
        }

        if (player.Playing && !held.Played && !instance.Playing && music is not null)
            instance.Play(player.StartSection.Value);
        else if (!player.Playing && held.Played)
            instance.StopImmediately();
        player.Playing = held.Played = instance.Playing;
    }

    /// <summary>
    /// Gives an entity another bake of its music at once, with the values of the parameters kept, from the downbeat of the section that played (else the start).
    /// </summary>
    internal void Swap(Entity entity, AdaptiveMusic music)
    {
        ref var player = ref _world.Get<MusicPlayer>(entity);
        var held = _slots[player.Slot];
        var instance = held.Instance;
        var (playing, section, old) = (instance.Playing, instance.CurrentSection, instance.Director?.Parameters);
        player.Music = ResourceHandle.Of(music);
        instance.Music = music;
        for (var i = 0; i < (old?.Count ?? 0); i++)
        {
            if (instance.GetParameterIndex(old!.NameOf(i)) >= 0)
                instance.SetParameterImmediate(old.NameOf(i), old.GetTarget(i));
        }

        if (!playing)
            return;
        var index = section is null ? -1 : music.Plan.FindSection(section);
        instance.Play(index >= 0 && music.Plan.Sections[index].Kind == MusicSectionKind.Section ? section : player.StartSection.Value);
        player.Playing = held.Played = instance.Playing;
    }

    internal void Clear() => _slots.Clear(_release);

    private sealed class Held
    {
        public Held(World world, AudioServer server)
        {
            Instance = new AdaptiveMusicInstance(server);
            Instance.SectionStarted += name => Send(new MusicEvent(Instance.Player, MusicEventKind.Section, name));
            Instance.Bar += bar => Send(new MusicEvent(Instance.Player, MusicEventKind.Bar, Bar: bar));
            Instance.Beat += (bar, beat) => Send(new MusicEvent(Instance.Player, MusicEventKind.Beat, Bar: bar, Beat: beat));
            Instance.Marker += name => Send(new MusicEvent(Instance.Player, MusicEventKind.Marker, name));
            Instance.TransitionScheduled += (to, seconds) => Send(new MusicEvent(Instance.Player, MusicEventKind.Transition, to, Seconds: seconds));
            Instance.Finished += () => Send(new MusicEvent(Instance.Player, MusicEventKind.Finished));

            void Send(in MusicEvent happened) => world.EventsOf<MusicEvent>().Send(happened);
        }

        public bool Played; // as the component was last told

        public AdaptiveMusicInstance Instance { get; }
    }
}
