namespace MainframeEngine.Tests.Scene;

public sealed class NodePathTests
{
    [Fact]
    public void EqualityAndParsing()
    {
        NodePath a = "../Player/Camera";
        var b = new NodePath("../Player/Camera");
        Assert.Equal(a, b);
        Assert.True(a == b);
        Assert.False(a.IsAbsolute);
        Assert.Equal(["..", "Player", "Camera"], a.GetNames());
        Assert.True(NodePath.Empty.IsEmpty);
        Assert.Equal(string.Empty, default(NodePath).Path);
        Assert.Equal("../Player/Camera", a.ToString());
    }
}
