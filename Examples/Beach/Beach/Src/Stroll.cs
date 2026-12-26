using System.Numerics;
using MainframeEngine;

namespace Beach;

/// <summary>
/// Somebody who is not seen walks down to the water, along it, and back up. Each foot is a body for the sand: it presses a print while it
/// stands (sand_tracks.comp).
/// </summary>
internal sealed class Stroll
{
    /// <summary>Bodies: the heel and the ball of the foot that stands.</summary>
    public const int Bodies = 2;

    private const float Pace = 1.3f;
    private const float Step = 0.68f;
    private const float Apart = 0.09f;
    private const float Sink = 0.045f;

    private static readonly Vector2[] s_route = [new(14f, -8f), new(11.5f, -2f), new(11f, 5f), new(17f, 8.5f), new(21f, 2f), new(19.5f, -7f), new(18.5f, -13f)];

    private readonly float _length;
    private float _walked;

    public Stroll()
    {
        for (var i = 0; i < s_route.Length; i++)
            _length += Vector2.Distance(s_route[i], s_route[(i + 1) % s_route.Length]);
    }

    /// <summary>The step it is at, from 0.</summary>
    public int Steps => (int)(_walked / Step);

    /// <summary>The middle of the print of the foot that stands.</summary>
    public Vector2 Print => FootAt(Steps).Place;

    /// <summary>Walks on and writes where the foot is.</summary>
    /// <param name="delta">Seconds.</param>
    /// <param name="bodies">Gets the <see cref="Bodies"/>.</param>
    public void Advance(float delta, Span<Floating.Body> bodies)
    {
        _walked += Pace * delta;
        var (place, way) = FootAt(Steps);
        // The heel is narrower than the ball and comes down first.
        var part = _walked / Step - Steps;
        bodies[0] = Part(place - way * 0.075f, way, 0.034f, 0.03f, part < 0.75f);
        bodies[1] = Part(place + way * 0.055f, way, 0.046f, 0.05f, part > 0.1f);

        static Floating.Body Part(Vector2 middle, Vector2 way, float radius, float half, bool down)
        {
            var (from, to) = (middle - way * half, middle + way * half);
            var height = radius - Sink + (down ? 0f : 1f);
            return new Floating.Body(new Vector4(from.X, height, from.Y, radius), new Vector4(to.X, height, to.Y, 1f), default, default);
        }
    }

    private (Vector2 Place, Vector2 Way) FootAt(int step)
    {
        var (here, ahead) = (At((step + 0.5f) * Step), At((step + 1f) * Step));
        var way = Vector2.Normalize(ahead - here);
        return (here + new Vector2(-way.Y, way.X) * (step % 2 == 0 ? Apart : -Apart), way);
    }

    // Along the route, cutting its corners.
    private Vector2 At(float walked)
    {
        const float Round = 1.5f;
        return (On(walked - Round) + On(walked) + On(walked + Round)) / 3f;
    }

    private Vector2 On(float walked)
    {
        walked = (walked % _length + _length) % _length;
        for (var i = 0; ; i++)
        {
            var (from, to) = (s_route[i % s_route.Length], s_route[(i + 1) % s_route.Length]);
            var length = Vector2.Distance(from, to);
            if (walked <= length)
                return Vector2.Lerp(from, to, walked / length);
            walked -= length;
        }
    }
}
