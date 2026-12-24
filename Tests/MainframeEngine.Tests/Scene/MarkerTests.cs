namespace MainframeEngine.Tests.Scene;

/// <summary>#108: Godot's position-only <see cref="Marker2D"/>.</summary>
public sealed class MarkerTests
{
    [Fact]
    public void DefaultsMatchGodot()
    {
        Assert.Equal(10f, new Marker2D().GizmoExtents);
    }
}
