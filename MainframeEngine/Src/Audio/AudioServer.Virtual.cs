using System.Diagnostics;
using MainframeEngine.Audio;
using MainframeEngine.Ecs;

namespace MainframeEngine;

// Which of the emitters that play have a voice (docs/audio/audio.md#virtual-voices).
public sealed partial class AudioServer
{
    // What is louder than -70 dB gets a voice, and what falls under -76 dB gives it back.
    private const float Audible = 3.16e-4f;
    private const float Inaudible = Audible / 2f;

    private const float Louder = 1.41f; // 3 dB, by which a sound has to beat one that has a voice
    private const double LeastTime = 0.1; // that a sound keeps its voice, unless one of a higher priority needs it
    private const float FadeIn = 0.010f;
    private const float FadeOut = 0.020f;
    private const double FadeRoom = 0.04; // after which a voice has faded out for certain
    private const double ShortSound = 2.0;

    // What a sound has to beat for a voice of a bus, as of the last frame.
    private readonly record struct Bar(int Priority, float Loudness);

    // The emitters without a voice that a bus would hear, from the first to get one on. There is room for as many as it has voices.
    private struct Offers
    {
        public EmitterVoice[] Voices;
        public int Count;
        public Bar Bar;
        public float Gain; // of the bus with those it goes through
    }

    private Offers[] _offers = [];
    private double _clock; // seconds of frames
    private long _promotions;

    /// <summary>Which bus layout this is; an <see cref="EmitterVoice"/> of another one has ended.</summary>
    internal int Layout { get; private set; }

    /// <summary>Seconds of frames, which sounds without a voice go on by.</summary>
    internal double Clock => _clock;

    // The buses are new.
    private void ResetOffers()
    {
        Layout++;
        _offers = new Offers[_buses.Length];
        for (var i = 0; i < _offers.Length; i++)
            (_offers[i].Voices, _offers[i].Bar) = (new EmitterVoice[_buses[i].MaxVoices], new Bar(int.MinValue, Audible));
    }

    private void BeginEmitters()
    {
        for (var i = 0; i < _offers.Length; i++)
        {
            var gain = _buses[i].DirectAudible ? 1f : 0f;
            for (var bus = _buses[i]; bus is not null; bus = bus.Parent)
                gain *= bus.EffectiveGain;
            _offers[i].Gain = gain;
        }
    }

    /// <summary>An emitter starts <paramref name="stream"/>, without a voice yet; false when it cannot be loaded.</summary>
    internal bool Prepare(EmitterVoice voice, AudioStream stream, string bus, float from, bool loop, VirtualMode mode)
    {
        if (_disposed || stream.GetSource() is not { } source)
            return false;
        PlayStarted?.Invoke(stream);
        voice.Clear();
        voice.Source = source;
        voice.Bus = Math.Max(0, FindBus(bus));
        voice.Layout = Layout;
        voice.Loop = (loop || stream.Loop) && source is not ImpactProgram; // a hit is over
        stream.GetLoopFrames(source, out voice.LoopStart, out voice.LoopEnd);
        voice.Length = source is GranularProgram granular ? (long)(granular.Duration * (double)granular.SampleRate) : Math.Max(0, source.Frames);
        voice.From = Math.Max(0, from) * (double)source.SampleRate;
        if (voice.Length > 0)
            voice.From = Math.Min(voice.From, voice.Length);
        voice.Variation = NextPitchVariation(stream.PitchRandomness);
        if (mode == VirtualMode.Auto)
            mode = voice.Loop || voice.Length >= ShortSound * source.SampleRate ? VirtualMode.Resume : VirtualMode.Drop;
        voice.Mode = voice.CanWait || mode == VirtualMode.Restart ? mode : VirtualMode.Drop;
        voice.Position = voice.From;
        voice.Since = _clock;
        return true;
    }

    /// <summary>How loud a sound comes out of the mixer.</summary>
    internal float LoudnessOf(EmitterVoice voice, float gain) => gain * _offers[voice.Bus].Gain;

    /// <summary>Whether a sound without a voice is so far from one that it can be looked at less often.</summary>
    internal bool IsFar(EmitterVoice voice)
    {
        ref readonly var bar = ref _offers[voice.Bus].Bar;
        return voice.Priority < bar.Priority || voice.Loudness * 2f < (voice.Priority > bar.Priority ? Audible : bar.Loudness);
    }

    /// <summary>A sound without a voice goes on to this frame. False at its end.</summary>
    internal bool Advance(EmitterVoice voice)
    {
        var seconds = _clock - voice.Since;
        voice.Since = _clock;
        if (!voice.Active || voice.Mode == VirtualMode.Restart)
            return true;
        voice.Position += seconds * voice.Source!.SampleRate * Math.Clamp(voice.Params.Pitch * voice.Variation, 0.01f, 16f);
        if (!voice.Loop)
            return voice.Length <= 0 || voice.Position < voice.Length;
        var start = voice.LoopStart;
        var end = voice.LoopEnd > start && (voice.Length <= 0 || voice.LoopEnd <= voice.Length) ? voice.LoopEnd : voice.Length;
        if (end > start && voice.Position >= end)
            voice.Position = start + (voice.Position - start) % (end - start);
        return true;
    }

    /// <summary>A sound that is not to go on later has no voice: it plays to its end unheard, or ends if that is not known.</summary>
    internal void Lose(EmitterVoice voice)
    {
        if (voice.IsNew)
            _rejected++;
        voice.IsLost = true;
        voice.HasEnded |= !voice.CanWait;
    }

    /// <summary>An emitter without a voice would like one this frame. Its <see cref="EmitterVoice.Params"/> are up to date.</summary>
    internal void Offer(EmitterVoice voice)
    {
        if (voice.Loudness < Audible && voice.CanWait)
            return;
        ref var offers = ref _offers[voice.Bus];
        var at = offers.Count;
        if (at == offers.Voices.Length)
        {
            if (at == 0 || !IsBefore(voice, offers.Voices[at - 1]))
                return;
            at--;
        }
        else
        {
            offers.Count++;
        }

        for (; at > 0 && IsBefore(voice, offers.Voices[at - 1]); at--)
            offers.Voices[at] = offers.Voices[at - 1];
        offers.Voices[at] = voice;
    }

    private static bool IsBefore(EmitterVoice a, EmitterVoice b) =>
        a.Priority != b.Priority ? a.Priority > b.Priority : a.Loudness > b.Loudness;

    // Once every emitter has been looked at.
    private void ChooseVoices()
    {
        for (var i = 0; i < _offers.Length; i++)
        {
            ref var offers = ref _offers[i];
            var bus = _buses[i];
            if (bus.MaxVoices == 0)
                continue;
            SilenceQuiet(bus);
            var weakest = FindWeakest(bus); // while it is full; -1 otherwise
            foreach (var voice in offers.Voices.AsSpan(0, offers.Count))
            {
                if (TryPromote(bus, voice, weakest))
                    weakest = FindWeakest(bus);
            }

            Array.Clear(offers.Voices, 0, offers.Count);
            offers.Count = 0;
            offers.Bar = weakest < 0 ? new Bar(int.MinValue, Audible) : new Bar(PriorityOf(_slots[weakest]), Math.Max(Audible, LoudnessOf(_slots[weakest])));
        }
    }

    // Emitters that nobody hears any more give their voices back. One that is held by a pause keeps its voice until another needs it.
    private void SilenceQuiet(AudioBus bus)
    {
        for (var i = bus.FirstVoice; i < bus.FirstVoice + bus.VoiceSlots; i++)
        {
            ref var slot = ref _slots[i];
            if (slot is { Active: true, Owner: { Active: true, CanWait: true } owner } && owner.Loudness < Inaudible && _clock - slot.StartedAt >= LeastTime)
                Demote(i);
        }
    }

    private bool TryPromote(AudioBus bus, EmitterVoice voice, int weakest)
    {
        if (weakest >= 0)
        {
            ref readonly var slot = ref _slots[weakest];
            var priority = PriorityOf(slot);
            if (priority > voice.Priority || (priority == voice.Priority && IsRunning(slot) && !Beats(voice, slot)))
                return false;
        }

        var free = FindFree(bus);
        if (!voice.IsNew && _slots[free].SilentAt > _clock)
            return false; // all the others still fade out: it can wait for a frame, which a new sound cannot
        if (weakest >= 0)
        {
            _steals++;
            Demote(weakest);
        }

        // Where it would be by now. A new sound starts at its level, as its attack is part of it.
        var goesOn = !voice.IsNew && voice.Mode != VirtualMode.Restart;
        var frame = voice.CanWait ? voice.Position : 0;
        voice.Since = _clock;
        voice.Handle = Begin(free, voice.Source!, bus, voice, voice.Priority, frame, voice.Loop, voice.LoopStart, voice.LoopEnd, voice.Positional, voice.Params,
            whilePaused: false, voice.Variation, goesOn ? FadeIn : 0f);
        voice.Sent = voice.Grains;
        voice.Grains.SendTo(this, voice.Handle);
        if (goesOn)
            _promotions++;
        voice.IsNew = false;
        return true;
    }

    // Of the same priority. A new sound beats an older one that is as loud, so that the last shot of many is heard.
    private bool Beats(EmitterVoice voice, in VoiceSlot slot) => voice.IsNew
        ? voice.Loudness >= LoudnessOf(slot) && slot.StartedAt < _clock
        : voice.Loudness >= LoudnessOf(slot) * Louder && _clock - slot.StartedAt >= LeastTime;

    // The sound of a voice makes room: that of an emitter goes on without one.
    private void Demote(int index)
    {
        ref var slot = ref _slots[index];
        if (slot.Owner is { } owner)
        {
            if (owner.Mode == VirtualMode.Restart)
                owner.Position = owner.From;
            else if (_graph.Voices[index].TryGetPosition(slot.Generation, out var frame))
                owner.Position = frame;
            owner.Since = _clock;
            owner.IsFar = false;
            if (owner.Mode == VirtualMode.Drop)
                Lose(owner);
        }

        Release(index, sendStop: true, FadeOut);
    }

    private static int PriorityOf(in VoiceSlot slot) => slot.Owner?.Priority ?? slot.Priority;

    private static float GainOf(in VoiceSlot slot) => slot.Owner?.Params.Gain ?? slot.Gain;

    private float LoudnessOf(in VoiceSlot slot) => slot.Owner?.Loudness ?? slot.Gain * _offers[slot.Bus].Gain;

    private static bool IsRunning(in VoiceSlot slot) => slot.Owner?.Active ?? !slot.Paused;

    // A slot without a sound, of which a bus has more than voices: the one released longest ago, whose fade has ended first.
    private int FindFree(AudioBus bus)
    {
        var best = -1;
        for (var i = bus.FirstVoice; i < bus.FirstVoice + bus.VoiceSlots; i++)
        {
            if (!_slots[i].Active && (best < 0 || _slots[i].FreedSequence < _slots[best].FreedSequence))
                best = i;
        }

        Debug.Assert(best >= 0);
        return best;
    }

    // The voice to take first when a bus is full: the lowest priority, then what a pause holds, then the quietest, then the oldest. -1 when it is not full.
    private int FindWeakest(AudioBus bus)
    {
        var (weakest, active) = (-1, 0);
        for (var i = bus.FirstVoice; i < bus.FirstVoice + bus.VoiceSlots; i++)
        {
            if (!_slots[i].Active)
                continue;
            active++;
            if (weakest < 0 || IsWeaker(_slots[i], _slots[weakest]))
                weakest = i;
        }

        return active >= bus.MaxVoices ? weakest : -1;
    }

    private static bool IsWeaker(in VoiceSlot a, in VoiceSlot b)
    {
        if (PriorityOf(a) != PriorityOf(b))
            return PriorityOf(a) < PriorityOf(b);
        if (IsRunning(a) != IsRunning(b))
            return !IsRunning(a);
        return Math.Abs(GainOf(a) - GainOf(b)) > 1e-6f ? GainOf(a) < GainOf(b) : a.Sequence < b.Sequence;
    }
}
