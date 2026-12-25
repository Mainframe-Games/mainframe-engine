using SoundFlow.Abstracts;
using SoundFlow.Components;
using SoundFlow.Modifiers;
using SoundFlow.Structs;

namespace MainframeEngine.Audio;

/// <summary>
/// The SoundFlow component graph for one bus layout: a nested <see cref="Mixer"/> per bus (effects, then a
/// <see cref="BusProcessor"/> fader) and every bus's pooled <see cref="AudioVoice"/>s, all created up front on the
/// game thread. The audio thread mixes it from the master bus down; replacing the layout builds a new graph and
/// swaps it in (<see cref="AudioCommandType.SwapGraph"/>).
/// </summary>
internal sealed class AudioGraph : IDisposable
{
    /// <summary>
    /// Volume giving unity gain on a stereo SoundFlow component: SoundFlow applies its constant-power pan law at the
    /// centre (0.5 → √0.5 per channel) on every component, so each mixer and player in the chain is set to √2.
    /// </summary>
    public const float UnityVolume = 1.4142135f;

    private readonly RoomMix _room;

    private AudioGraph(BusNode[] buses, AudioVoice[] voices, MusicVoice[] musicVoices, RoomMix room)
    {
        _room = room;
        Buses = buses;
        Voices = voices;
        MusicVoices = musicVoices;
    }

    public BusNode[] Buses { get; }
    public AudioVoice[] Voices { get; }

    /// <summary>Every bus's adaptive-music voices (<see cref="AudioBusInfo.MusicVoices"/>), bus by bus.</summary>
    public MusicVoice[] MusicVoices { get; }

    /// <summary>Builds the graph for a validated <paramref name="layout"/>; <paramref name="busGains"/> are the initial fader gains, and <paramref name="room"/> takes sounds in 3D to the reverb.</summary>
    public static AudioGraph Build(AudioEngine engine, AudioFormat format, AudioBusLayout layout, ReadOnlySpan<float> busGains, RoomMix room)
    {
        var count = layout.Buses.Count;
        var buses = new BusNode[count];
        var voiceCount = 0;
        var musicCount = 0;
        foreach (var info in layout.Buses)
        {
            voiceCount += AudioBus.SlotsFor(info.MaxVoices);
            musicCount += info.ResolvedMusicVoices;
        }

        var voices = new AudioVoice[voiceCount];
        var musicVoices = new MusicVoice[musicCount];
        var nextMusic = 0;

        var nextVoice = 0;
        for (var b = 0; b < count; b++)
        {
            var info = layout.Buses[b];
            var mixer = new Mixer(engine, format) { Name = "Bus " + info.Name, Volume = UnityVolume };
            if (b == 0)
                mixer.AddModifier(new RoomReturn(room));
            LowPassModifier? lowPass = null;
            foreach (var effect in info.Effects)
            {
                if (effect is null)
                    continue;
                var modifier = effect.CreateModifier(format);
                lowPass ??= modifier as LowPassModifier;
                mixer.AddModifier(modifier);
            }

            var parent = -1;
            if (b > 0)
            {
                for (var p = 0; p < b; p++)
                {
                    if (layout.Buses[p].Name == info.Send)
                        parent = p;
                }

                buses[parent].Mixer.AddComponent(mixer);
            }

            var fader = new BusProcessor(format.SampleRate, busGains[b]) { Parent = parent >= 0 ? buses[parent].Fader : null };
            mixer.AddModifier(fader);

            var first = nextVoice;
            for (var v = 0; v < AudioBus.SlotsFor(info.MaxVoices); v++)
            {
                var voice = new AudioVoice(engine, format, nextVoice, b, fader, room);
                voices[nextVoice++] = voice;
                mixer.AddComponent(voice.Player);
            }

            var firstMusic = nextMusic;
            for (var v = 0; v < info.ResolvedMusicVoices; v++)
            {
                var music = new MusicVoice(engine, format, nextMusic, b);
                musicVoices[nextMusic++] = music;
                mixer.AddComponent(music);
            }

            buses[b] = new BusNode(mixer, fader, lowPass, parent, first, nextVoice - first, firstMusic, nextMusic - firstMusic);
        }

        return new AudioGraph(buses, voices, musicVoices, room);
    }

    /// <summary>Audio thread: mixes every bus into <paramref name="buffer"/>.</summary>
    public void Mix(Span<float> buffer, int channels)
    {
        _room.Begin(buffer.Length / Math.Max(channels, 1));
        Buses[0].Mixer.Process(buffer, channels);
    }

    /// <summary>Audio thread: stops every voice (the graph is being retired).</summary>
    public void HaltAll()
    {
        foreach (var voice in Voices)
            voice.Halt();
    }

    /// <summary>Game thread, once the audio thread no longer uses the graph.</summary>
    public void Dispose()
    {
        // The master mixer disposes its components recursively (bus mixers, players, their sources).
        Buses[0].Mixer.Dispose();
        foreach (var voice in Voices)
            voice.Smoother.Spatial?.Dispose();
    }

    internal sealed record BusNode(Mixer Mixer, BusProcessor Fader, LowPassModifier? LowPass, int Parent, int FirstVoice, int VoiceCount,
        int FirstMusicVoice, int MusicVoiceCount);
}
