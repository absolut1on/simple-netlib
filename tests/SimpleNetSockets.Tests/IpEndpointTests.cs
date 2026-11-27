using SimpleNetSockets;

namespace SimpleNetSockets.Tests;

public class IpEndpointTests
{
    [Test]
    public void ToString_is_address_colon_port()
    {
        Assert.That(new IpEndpoint(IPv4Address.Loopback, 8080).ToString(), Is.EqualTo("127.0.0.1:8080"));
    }

    [Test]
    public void Works_as_dictionary_key_by_value()
    {
        var table = new Dictionary<IpEndpoint, string>
        {
            [new IpEndpoint(IPv4Address.Parse("10.0.0.1"), 80)] = "web",
        };

        Assert.Multiple(() =>
        {
            Assert.That(table[new IpEndpoint(IPv4Address.Parse("10.0.0.1"), 80)], Is.EqualTo("web"));
            Assert.That(table.ContainsKey(new IpEndpoint(IPv4Address.Parse("10.0.0.1"), 81)), Is.False);
        });
    }
}
