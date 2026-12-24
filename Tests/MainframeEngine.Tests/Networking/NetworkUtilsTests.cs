using MainframeEngine.Networking;

namespace MainframeEngine.Tests.Networking;

public sealed class NetworkUtilsTests
{
    [Fact]
    public void LocalIpv4LookupDoesNotThrow()
    {
        var found = NetworkUtils.TryGetPrimaryLocalIPv4(out var address);

        Assert.NotNull(address);
        if (!found)
            Assert.Equal(System.Net.IPAddress.Loopback, address);
    }

    [Fact]
    public void RegionsAreConsistent()
    {
        Assert.Equal(5, NetworkUtils.RegionKeys.Count);
        foreach (var key in NetworkUtils.RegionKeys)
            Assert.True(NetworkUtils.Regions.ContainsKey(key));
        Assert.StartsWith("eu-", NetworkUtils.GetServerNewId(NetworkUtils.RegionEu), StringComparison.Ordinal);
    }
}
