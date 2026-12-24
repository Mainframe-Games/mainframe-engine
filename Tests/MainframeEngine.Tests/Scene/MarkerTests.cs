using System.Numerics;

namespace MainframeEngine.Tests.Scene;

/// <summary>#108: Godot's position-only <see cref="Marker3D"/> and <see cref="Marker2D"/>.</summary>
public sealed class MarkerTests
{
    [Fact]
    public void DefaultsMatchGodot()
    {
        Assert.Equal(0.25f, new Marker3D().GizmoExtents);
        Assert.Equal(10f, new Marker2D().GizmoExtents);
    }
}
