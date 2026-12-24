using MainframeEngine.Networking;

namespace MainframeEngine.Tests.Networking;

public class IdTests
{
    [Fact]
    public void PeerIdEqualityFollowsTheUnderlyingValue()
    {
        PeerId a = 42ul;
        PeerId b = new(42ul);
        PeerId c = 7ul;

        Assert.Equal(a, b);
        Assert.True(a == b);
        Assert.True(a != c);
        Assert.True(a.Equals(42ul));
        Assert.True(a.Equals((object)b));
        Assert.False(a.Equals((object)42ul)); // boxed ulong is not a PeerId
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
        Assert.Equal(42ul, (ulong)a);
        Assert.Equal("(PeerId: 42)", a.ToString());
    }
}
