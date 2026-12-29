using System.Numerics;
using System.Text.Json;
using MainframeEngine.Ecs;
using MainframeEngine.Networking;
using MainframeEngine.Serialization;

namespace MainframeEngine.Tests.Core;

/// <summary>Vectors of doubles, and world positions in them (docs/engine/double-precision.md).</summary>
public sealed class DoubleVectorTests
{
    [Fact]
    public void TheyDoWhatFloatVectorsDo()
    {
        var (a, b) = (new Vector3D(1, -2, 3), new Vector3D(4, 5, -6));
        var (x, y) = ((Vector3)a, (Vector3)b);

        Assert.Equal(x + y, a + b);
        Assert.Equal(x - y, a - b);
        Assert.Equal(x * y, a * b);
        Assert.Equal(x * 0.5f, a * 0.5);
        Assert.Equal(0.5f * x, 0.5 * a);
        Assert.Equal(-x / 2f, -a / 2);
        Assert.Equal(Vector3.Dot(x, y), Vector3D.Dot(a, b));
        Assert.Equal(Vector3.Cross(x, y), Vector3D.Cross(a, b));
        Assert.Equal(Vector3.Cross(Vector3.UnitX, Vector3.UnitY), Vector3D.Cross(Vector3D.UnitX, Vector3D.UnitY));
        Assert.Equal(Vector3.Distance(x, y), Vector3D.Distance(a, b), 1e-6);
        Assert.Equal(Vector3.Min(x, y), Vector3D.Min(a, b));
        Assert.Equal(Vector3.Max(x, y), Vector3D.Max(a, b));
        Assert.Equal(Vector3.Abs(x), Vector3D.Abs(a));
        Assert.Equal(Vector3.Lerp(x, y, 0.25f), Vector3D.Lerp(a, b, 0.25));
        Assert.Equal(1, Vector3D.Normalize(a).Length(), 1e-15);
        Assert.Equal((1.0, -2.0, 3.0), (a[0], a[1], a[2]));
        Assert.Equal("<1, -2, 3>", a.ToString());

        var (c, d) = (new Vector2D(3, 4), new Vector2D(-1, 2));
        Assert.Equal(5, c.Length());
        Assert.Equal((Vector2)c + (Vector2)d, c + d);
        Assert.Equal(10, Vector2D.Cross(c, d));
        Assert.Equal(new Vector2D(-1, 4), Vector2D.Clamp(new Vector2D(-9, 9), new Vector2D(-1, 0), new Vector2D(1, 4)));
        c[1] = 7;
        Assert.Equal(new Vector2D(3, 7), c);
    }

    [Fact]
    public void TheyKeepWhatAFloatLoses()
    {
        var far = new Vector3D(1e9, 0, 0);
        Assert.Equal(0.001, (far + new Vector3D(0.001, 0, 0) - far).X, 1e-6);
        Assert.Equal(0f, ((Vector3)far + new Vector3(0.001f, 0f, 0f) - (Vector3)far).X);
    }

    [Fact]
    public void AFloatVectorTimesADoubleIsAFloatVector()
    {
        const double delta = 0.25;
        var place = new Vector3(1f, 2f, 3f);
        place += new Vector3(4f, 0f, 0f) * delta;
        Assert.Equal(new Vector3(2f, 2f, 3f), place);
        Assert.Equal(new Vector2(1f, 2f), delta * new Vector2(4f, 8f));
        Assert.Equal(new Vector2(16f, 32f), new Vector2(4f, 8f) / delta);
    }

    [Fact]
    public void AWorldPositionIsAPlaceInDoubles()
    {
        var metres = new Vector3D(100_000_000_000.125, -31.5, 1e6 + 0.001);
        var place = new WorldPosition(metres);

        Assert.InRange(MathF.Abs(place.Offset.X), 0f, WorldCell.Size / 2f);
        Assert.Equal(0, Vector3D.Distance(metres, place.ToVector3D()), 1e-4);
        Assert.Equal(new WorldPosition(new WorldCell(1, 0, 0), new Vector3(-20f, 0f, 0f)), new WorldPosition(new Vector3D(44, 0, 0)));

        var moved = place + new Vector3D(-100_000_000_000, 0, 0);
        Assert.Equal(0.125, moved.ToVector3D().X, 1e-4);
        Assert.Equal(100_000_000_000, WorldPosition.Distance(place, moved), 1e-3);
        Assert.Equal(place, place + Vector3.Zero);

        Assert.Throws<ArgumentOutOfRangeException>(() => new WorldPosition(new Vector3D(1e13, 0, 0)));
        Assert.Throws<ArgumentOutOfRangeException>(() => new WorldPosition(new Vector3D(0, double.NaN, 0)));
    }

    [Fact]
    public void TheyAreSentWithoutRounding()
    {
        var writer = new NetBufferWriter();
        NetCodec.Write(writer, new Vector3D(1e15 + 0.125, 2, 3));
        NetCodec.Write(writer, new Vector2D(0.1, 1e-300));
        Assert.Equal(40, writer.WrittenSpan.Length);

        var reader = new NetBufferReader(writer.WrittenSpan.ToArray());
        NetCodec.Read(reader, out Vector3D three);
        NetCodec.Read(reader, out Vector2D two);
        Assert.Equal(new Vector3D(1e15 + 0.125, 2, 3), three);
        Assert.Equal(new Vector2D(0.1, 1e-300), two);
    }
}
