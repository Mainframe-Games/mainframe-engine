using System.Diagnostics;
using System.Numerics;
using MainframeEngine.Audio;

namespace MainframeEngine.Tests.Audio;

/// <summary>#404: the ways of sound around corners (docs/audio/audio.md#sounds-around-corners).</summary>
public sealed class SoundPathsTests
{
    private readonly List<Vector3> _corners = [];
    private readonly SoundPaths _paths = new();

    // A thin sheet between four corners.
    private void Sheet(Vector3 a, Vector3 b, Vector3 c, Vector3 d) => _corners.AddRange([a, b, c, a, c, d]);

    // Upright, from floor to ceiling.
    private void Wall(Vector2 from, Vector2 to, float bottom = -20f, float top = 20f) => Sheet(new Vector3(from.X, bottom, from.Y), new Vector3(to.X, bottom, to.Y),
        new Vector3(to.X, top, to.Y), new Vector3(from.X, top, from.Y));

    private (Vector3 Corner, float Length, float Turn)? Find(Vector3 place, Vector3 listener = default)
    {
        _paths.Build(_corners.ToArray(), listener);
        return _paths.Find(place, out var corner, out var length, out var turn) ? (corner, length, turn) : null;
    }

    [Theory]
    [InlineData(10, 0, 0)]
    [InlineData(-7, 3, 12.3f)]
    [InlineData(20, -4, -20)]
    public void InTheOpenItIsTheStraightLine(float x, float y, float z)
    {
        var place = new Vector3(x, y, z);
        var way = Find(place);
        Assert.NotNull(way);
        Assert.Equal(place, way.Value.Corner);
        Assert.Equal(place.Length(), way.Value.Length, 0.01f);
        Assert.Equal(0f, way.Value.Turn);
    }

    [Fact]
    public void ItGoesAroundTheEndOfAWall()
    {
        Wall(new Vector2(3, -60), new Vector2(3, 4)); // open from z = 4 on
        var way = Find(new Vector3(6, 0, 0));
        Assert.NotNull(way);
        Assert.InRange(Vector3.Distance(new Vector3(3, 0, 4), way.Value.Corner), 0f, 0.8f);
        Assert.InRange(way.Value.Length, 10f, 11.2f); // 5 m there and 5 back, and to the middles of cells
        Assert.InRange(way.Value.Turn, 1.7f, 2.1f); // 106°
    }

    [Fact]
    public void ItComesThroughTheDoorway()
    {
        Wall(new Vector2(-60, 4), new Vector2(7, 4));
        Wall(new Vector2(8, 4), new Vector2(60, 4)); // 1 m wide
        var way = Find(new Vector3(0, 0, 8));
        Assert.NotNull(way);
        Assert.InRange(Vector3.Distance(new Vector3(7.25f, 0, 4), way.Value.Corner), 0f, 0.8f);
        Assert.InRange(way.Value.Length, 15.9f, 17.5f);
        Assert.InRange(way.Value.Turn, 1.7f, 2.4f);
        Wall(new Vector2(6.9f, 4), new Vector2(8.1f, 4)); // shut
        Assert.Null(Find(new Vector3(0, 0, 8)));
    }

    [Fact]
    public void WallsHaveNoHolesHoweverTheyStand()
    {
        var random = new Random(4);
        for (var i = 0; i < 20; i++)
        {
            // A tilted box around the listener, and one that is out of it.
            _corners.Clear();
            var turn = Matrix4x4.CreateFromYawPitchRoll(random.NextSingle() * 6f, random.NextSingle() * 6f, random.NextSingle() * 6f);
            Vector3 At(float x, float y, float z) => Vector3.Transform(new Vector3(x, y, z) * 2.5f, turn);
            Sheet(At(-1, -1, -1), At(1, -1, -1), At(1, 1, -1), At(-1, 1, -1));
            Sheet(At(-1, -1, 1), At(1, -1, 1), At(1, 1, 1), At(-1, 1, 1));
            Sheet(At(-1, -1, -1), At(1, -1, -1), At(1, -1, 1), At(-1, -1, 1));
            Sheet(At(-1, 1, -1), At(1, 1, -1), At(1, 1, 1), At(-1, 1, 1));
            Sheet(At(-1, -1, -1), At(-1, 1, -1), At(-1, 1, 1), At(-1, -1, 1));
            Sheet(At(1, -1, -1), At(1, 1, -1), At(1, 1, 1), At(1, -1, 1));
            var listener = new Vector3(random.NextSingle(), random.NextSingle(), random.NextSingle()) - Vector3.One * 0.5f;
            Assert.NotNull(Find(listener * -1f, listener));
            Assert.Null(Find(new Vector3(5.5f, 0, 0), listener));
            Assert.Null(Find(new Vector3(0, -5.5f, 0), listener));
        }
    }

    [Fact]
    public void Time()
    {
        var watch = Stopwatch.StartNew();
        for (var i = 0; i < 5; i++)
            _paths.Build([], default);
        var open = watch.Elapsed.TotalMilliseconds / 5;
        for (var i = -10; i < 10; i++)
        {
            for (var k = -10; k < 10; k++)
            {
                Wall(new Vector2(i * 5, k * 5), new Vector2(i * 5 + 3.5f, k * 5));
                Wall(new Vector2(i * 5, k * 5), new Vector2(i * 5, k * 5 + 3.5f));
            }
        }

        watch.Restart();
        for (var i = 0; i < 5; i++)
            _paths.Build(_corners.ToArray(), new Vector3(1, 1, 1));
        var rooms = watch.Elapsed.TotalMilliseconds / 5;
        watch.Restart();
        var found = 0;
        for (var i = 0; i < 1000; i++)
            found += _paths.Find(new Vector3(i % 40 - 20, 0, i / 40 - 12), out _, out _, out _) ? 1 : 0;
        TestContext.Current.TestOutputHelper!.WriteLine($"open {open:F0} ms, rooms {rooms:F0} ms, find {watch.Elapsed.TotalMicroseconds / 1000:F1} us, {found} found");
    }
}
