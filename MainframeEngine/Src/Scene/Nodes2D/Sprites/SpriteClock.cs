namespace MainframeEngine;

/// <summary>What <see cref="SpriteClock.Turn"/> did.</summary>
internal enum SpriteTurn : byte
{
    None,
    Changed,
    Looped,
    Finished,
}

/// <summary>Godot's frame timing of a <see cref="SpriteAnimation"/>, of nodes and entities: turn the page when the frame is over, then let time pass, until none is left.</summary>
internal static class SpriteClock
{
    /// <summary>
    /// Frames a second at <paramref name="scale"/> times the animation's speed, for the frame it is at. As in Godot it is taken before <see cref="Turn"/>: the rest of a
    /// step that starts a frame runs at the rate of the one before, which only shows with uneven durations and long steps.
    /// </summary>
    public static double SpeedOf(SpriteAnimation animation, int frame, double scale) => (double)animation.Speed * scale / animation.GetFrameDuration(frame);

    /// <summary>Goes to the next frame if this one is over.</summary>
    public static SpriteTurn Turn(SpriteAnimation animation, ref int frame, ref float progress, bool backwards)
    {
        if (backwards ? progress > 0f : progress < 1f)
            return SpriteTurn.None;
        var turn = SpriteTurn.Changed;
        var last = animation.FrameCount - 1;
        if (backwards ? frame > 0 : frame < last)
        {
            frame += backwards ? -1 : 1;
        }
        else if (animation.Loop)
        {
            frame = backwards ? last : 0;
            turn = SpriteTurn.Looped;
        }
        else
        {
            frame = backwards ? 0 : last;
            return SpriteTurn.Finished;
        }

        progress = backwards ? 1f : 0f;
        return turn;
    }

    /// <summary>Lets <paramref name="seconds"/> pass, up to the end of the frame; what is left stays in it.</summary>
    public static void Pass(ref float progress, ref double seconds, double speed)
    {
        var rate = Math.Abs(speed);
        var backwards = double.IsNegative(speed);
        var now = Math.Min((backwards ? progress : 1.0 - progress) / rate, seconds);
        progress = (float)(progress + (backwards ? -now : now) * rate);
        seconds -= now;
    }
}
