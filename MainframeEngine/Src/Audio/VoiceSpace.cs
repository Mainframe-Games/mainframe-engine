using System.Numerics;

namespace MainframeEngine.Audio;

/// <summary>How a sound in 3D is heard: the settings of <see cref="AudioPlayer3D"/> and <see cref="Ecs.AudioEmitter3D"/>.</summary>
internal readonly record struct VoiceSpace3D(float VolumeDb, float PitchScale, AttenuationModel Model, float UnitSize, float MaxDistance,
    float RolloffFactor, float LowPassAtMaxDistance, float PanningStrength, bool Doppler);

/// <summary>How a sound in 2D is heard: the settings of <see cref="AudioPlayer2D"/> and <see cref="Ecs.AudioEmitter2D"/>.</summary>
internal readonly record struct VoiceSpace2D(float VolumeDb, float PitchScale, float MaxDistance, float Attenuation, float PanningStrength);

/// <summary>Where a source was in the last frame it was heard, for the doppler.</summary>
internal readonly record struct VoiceTrack(Vector3 Position, long Frame)
{
    public static VoiceTrack None => new(default, -1);
}

/// <summary>What the mixer gets for a sound at a place.</summary>
internal static class VoiceSpace
{
    public static VoiceParams Place(AudioServer server, in VoiceSpace3D sound, Vector3 position, ref VoiceTrack track, ReadOnlySpan<float> customCurve = default)
    {
        var listener = server.Listener3D;
        AudioMath.ProjectToListener(listener, position, sound.PanningStrength, out var distance, out var pan);

        var parameters = VoiceParams.Default;
        parameters.Gain = AudioMath.DbToLinear(sound.VolumeDb) *
            AudioMath.Attenuation(sound.Model, distance, sound.UnitSize, sound.MaxDistance, sound.RolloffFactor, customCurve);
        AudioMath.PanGains(pan, out parameters.PanLeft, out parameters.PanRight);

        if (sound.LowPassAtMaxDistance > 0f)
        {
            var unit = Math.Max(sound.UnitSize, 1e-3f);
            var range = sound.MaxDistance > unit ? sound.MaxDistance : 100f * unit;
            var t = Math.Clamp((distance - unit) / (range - unit), 0f, 1f);
            parameters.LowPassHz = 20000f + (Math.Min(sound.LowPassAtMaxDistance, 20000f) - 20000f) * t;
        }

        parameters.Pitch = sound.PitchScale;
        if (sound.Doppler && server.DopplerScale > 0f)
        {
            // Only from the previous frame's position: after a pause in tracking (first play, re-entering the tree,
            // frames without voices) a stale position would read as a huge velocity spike.
            var velocity = track.Frame == server.FrameIndex - 1 && server.FrameDelta > 0f
                ? (position - track.Position) / server.FrameDelta
                : Vector3.Zero;
            parameters.Pitch *= AudioMath.DopplerFactor(listener.Origin, server.ListenerVelocity, position, velocity, server.SpeedOfSound,
                server.DopplerScale);
        }

        track = new VoiceTrack(position, server.FrameIndex);
        return parameters;
    }

    public static VoiceParams Place(AudioServer server, in VoiceSpace2D sound, Vector2 position)
    {
        AudioPlayer2D.Spatialize(position, server.Listener2D, server.CanvasTransform2D, server.ScreenSize2D, sound.MaxDistance, sound.Attenuation,
            sound.PanningStrength, server.PanningStrength2D, out var gain, out var left, out var right);
        var parameters = VoiceParams.Default;
        parameters.Gain = AudioMath.DbToLinear(sound.VolumeDb) * gain;
        parameters.Pitch = sound.PitchScale;
        parameters.PanLeft = left;
        parameters.PanRight = right;
        return parameters;
    }
}
