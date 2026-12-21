using System.Net;
using StudyFlow.Api.Infrastructure;

namespace StudyFlow.Api.Tests;

/// <summary>Clave de cubo por cliente del límite de peticiones (accesible por <c>InternalsVisibleTo</c>).</summary>
public sealed class ClientKeyTests
{
    [Theory]
    [InlineData("2001:db8:1:2::1", "2001:db8:1:2:ffff:ffff:ffff:ffff", true)]
    [InlineData("2001:db8:1:2::1", "2001:db8:1:3::1", false)]
    [InlineData("::ffff:203.0.113.5", "203.0.113.5", true)]
    public void GetClientKey_TwoAddresses_ShareKeyOnlyWithinSameIPv6Slash64OrSameIPv4(string first, string second, bool shared)
    {
        var a = ServiceCollectionExtensions.GetClientKey(IPAddress.Parse(first));
        var b = ServiceCollectionExtensions.GetClientKey(IPAddress.Parse(second));

        Assert.Equal(shared, a == b);
    }
}
