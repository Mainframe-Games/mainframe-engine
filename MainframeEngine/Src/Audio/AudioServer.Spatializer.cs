using MainframeEngine.Audio;

namespace MainframeEngine;

// What places voices in 3D in place of panning (docs/audio/audio.md#spatializers). The audio thread runs it: see SpatialSmoother.
public sealed partial class AudioServer
{
    private readonly List<IDisposable> _oldSpatial = []; // the audio thread may still be in them
    private readonly List<AudioSpatializer> _spatializers = [];
    private AudioSpatializer? _spatializer;

    /// <summary>
    /// Places the sounds in 3D from now on, those that play too. Null, as at first, pans them between left and right. The server keeps it, so that a game can go back and
    /// forth, such as when headphones are plugged in, and disposes it as it ends.
    /// </summary>
    public AudioSpatializer? Spatializer
    {
        get => _spatializer;
        set
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _spatializer = value;
            if (value is not null && !_spatializers.Contains(value))
                _spatializers.Add(value);
        }
    }

    // Before the command that has the direction, which publishes the voice's part to the audio thread.
    private void PrepareSpatial(int index, ref VoiceParams parameters)
    {
        if (_room.Acoustics is null)
            parameters.Room = 0f;
        if (parameters.Direction == default)
            return;
        if (_spatializer is not { } spatializer)
        {
            parameters.Direction = default;
            return;
        }

        var smoother = _graph.Voices[index].Smoother;
        if (smoother.SpatialOf == spatializer)
            return;
        if (smoother.Spatial is { } old)
            _oldSpatial.Add(old);
        smoother.Spatial = spatializer.CreateVoice(SampleRate);
        smoother.SpatialOf = spatializer;
    }

    // After the audio thread and the voices are gone.
    private void DisposeSpatializers()
    {
        foreach (var old in _oldSpatial)
            DisposeQuietly(old);
        foreach (var spatializer in _spatializers)
            DisposeQuietly(spatializer);
        _oldSpatial.Clear();
        _spatializers.Clear();
    }
}
