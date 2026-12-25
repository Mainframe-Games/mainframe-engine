using System.Numerics;

namespace MainframeEngine.Audio;

/// <summary>How a sound in 3D is heard: the settings of an <see cref="Ecs.AudioEmitter3D"/>.</summary>
internal readonly record struct VoiceSpace3D(float VolumeDb, float PitchScale, AttenuationModel Model, float UnitSize, float MaxDistance,
    float RolloffFactor, float LowPassAtMaxDistance, float PanningStrength, bool Doppler);

/// <summary>How a sound in 2D is heard: the settings of an <see cref="Ecs.AudioEmitter2D"/>.</summary>
internal readonly record struct VoiceSpace2D(float VolumeDb, float PitchScale, float MaxDistance, float Attenuation, float PanningStrength);

/// <summary>Where a source was in the last frame it was heard, for the doppler.</summary>
internal readonly record struct VoiceTrack(Vector3 Position, long Frame)
{
    public static VoiceTrack None => new(default, -1);
}

/// <summary>What the mixer gets for a sound at a place.</summary>
internal static class VoiceSpace
{
    public static VoiceParams Place(AudioServer server, in VoiceSpace3D sound, Vector3 position, ref VoiceTrack track)
    {
        var listener = server.Listener3D;
        AudioMath.ProjectToListener(listener, position, sound.PanningStrength, out var distance, out var pan);

        var parameters = VoiceParams.Default;
        var attenuation = AudioMath.Attenuation(sound.Model, distance, sound.UnitSize, sound.MaxDistance, sound.RolloffFactor);
        parameters.Gain = AudioMath.DbToLinear(sound.VolumeDb) * attenuation;
        parameters.Room = AudioMath.RoomGain(attenuation);
        AudioMath.PanGains(pan, out parameters.PanLeft, out parameters.PanRight);
        parameters.Direction = AudioMath.DirectionTo(listener, position, sound.PanningStrength);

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
            // Only from the previous frame's position: after a pause in tracking (first play,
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
        Spatialize(position, server.Listener2D, server.CanvasTransform2D, server.ScreenSize2D, sound.MaxDistance, sound.Attenuation,
            sound.PanningStrength, server.PanningStrength2D, out var gain, out var left, out var right);
        var parameters = VoiceParams.Default;
        parameters.Gain = AudioMath.DbToLinear(sound.VolumeDb) * gain;
        parameters.Pitch = sound.PitchScale;
        parameters.PanLeft = left;
        parameters.PanRight = right;
        return parameters;
    }

    /// <summary>
    /// The gain and the gains of each side in 2D for an emitter at <paramref name="emitter"/> (canvas units), heard from
    /// <paramref name="listener"/> (the view centre), with the view's <paramref name="canvasTransform"/> and visible
    /// <paramref name="screenSize"/>.
    /// </summary>
    internal static void Spatialize(Vector2 emitter, Vector2 listener, in Transform2D canvasTransform, Vector2 screenSize, float maxDistance,
        float attenuation, float panningStrength, float globalPanningStrength, out float gain, out float left, out float right)
    {
        var distance = Vector2.Distance(emitter, listener);
        if (distance > maxDistance || maxDistance <= 0f)
        {
            gain = left = right = 0f;
            return;
        }

        gain = MathF.Pow(1f - distance / maxDistance, attenuation);
        var relative = canvasTransform.TransformPoint(emitter) - screenSize * 0.5f;
        var pan = Math.Clamp(screenSize.X > 0f ? relative.X / screenSize.X : 0f, -1f, 1f);
        pan = Math.Clamp(pan * panningStrength * globalPanningStrength * 0.5f + 0.5f, 0f, 1f);
        left = 1f - pan;
        right = pan;
    }
}
