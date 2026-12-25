using MainframeEngine.Audio;

namespace MainframeEngine;

// The parameters of granular sounds on the game thread (docs/audio/granular.md). The audio thread moves them: see GranularSource.
public sealed partial class AudioServer
{
    private bool _parametersToSend;
    private long _flushes; // how often everything pending was published

    /// <summary>
    /// Sets a parameter of the <see cref="GranularSound"/> that <paramref name="handle"/> plays, which goes there at its <see cref="GranularParameter.SeekSpeed"/>.
    /// Set right after the play, it starts there. False when the voice has ended or its sound has no such parameter.
    /// </summary>
    /// <param name="handle">The voice, from <see cref="PlayOneShot"/>.</param>
    /// <param name="name">The <see cref="GranularParameter.Name"/>.</param>
    /// <param name="value">Its value; the sound keeps it within its range.</param>
    public bool SetParameter(AudioVoiceHandle handle, string name, float value)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (!IsCurrent(handle) || _slots[handle.Index].Source is not GranularProgram program)
            return false;
        var index = program.Parameters.IndexOf(name);
        if (index < 0)
            return false;
        ref var slot = ref _slots[handle.Index];
        if (float.IsNaN(value))
            return true;
        SetParameter(ref slot, index, program.Parameters.Clamp(index, value));
        return true;
    }

    private void SetParameter(ref VoiceSlot slot, int index, float value)
    {
        if (slot.Parameters![index] == value)
            return;
        slot.Parameters[index] = value;
        slot.ParametersToSend |= 1u << index;
        _parametersToSend = true;
    }

    // Before the play command, which publishes the voice's GranularSource to the audio thread. Returns the seed of this play.
    private uint PrepareGranular(int index, ref VoiceSlot slot, GranularProgram program)
    {
        _graph.Voices[index].Granular ??= new GranularSource(SampleRate); // kept: later plays on this voice allocate nothing
        slot.Parameters ??= new float[GranularSound.MaxParameters];
        for (var i = 0; i < program.Parameters.Count; i++)
            slot.Parameters[i] = program.Parameters.DefaultOf(i);
        slot.ParametersToSend = 0;
        slot.ParametersSentAt = -1;
        return program.Seed != 0 ? program.Seed : _random = AudioRandom.Next(_random);
    }

    // One command for each changed parameter, however often it was set. While an earlier one still waits for room in the ring, the change does too.
    private void SendParameters()
    {
        if (!_parametersToSend)
            return;
        _parametersToSend = false;
        for (var i = 0; i < _slots.Length; i++)
        {
            ref var slot = ref _slots[i];
            if (slot.ParametersToSend == 0 || !slot.Active)
                continue;
            if (slot.ParametersSentAt == _flushes)
            {
                _parametersToSend = true;
                continue;
            }

            for (var p = 0; p < GranularSound.MaxParameters; p++)
            {
                if ((slot.ParametersToSend & (1u << p)) != 0)
                    Enqueue(new AudioCommand { Type = AudioCommandType.SetVoiceParameter, Index = i, Generation = slot.Generation, Parameter = p, Value = slot.Parameters![p] });
            }

            slot.ParametersToSend = 0;
            slot.ParametersSentAt = _flushes;
        }
    }
}
