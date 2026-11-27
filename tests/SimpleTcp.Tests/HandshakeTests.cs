using SimpleNetSockets;
using SimpleTcp;

namespace SimpleTcp.Tests;

public class HandshakeTests
{
    private static readonly IpEndpoint ClientHost = new(IPv4Address.Parse("10.0.0.1"), 1);
    private static readonly IpEndpoint ServerHost = new(IPv4Address.Parse("10.0.0.2"), 1);
    private static readonly TcpSettings Fast = new(InitialRtoMs: 50, MaxRetries: 6);

    private readonly List<IDisposable> _cleanup = [];

    [TearDown]
    public void TearDown()
    {
        foreach (var item in _cleanup) item.Dispose();
        _cleanup.Clear();
    }

    private TcpStack Stack(InMemoryNetwork network, IpEndpoint host, LinkFaults? faults = null, TcpSettings? settings = null)
    {
        ILink link = network.Attach(host);
        if (faults is not null) link = new LossyLink(link, faults);
        var stack = new TcpStack(link, settings ?? Fast);
        _cleanup.Add(stack);
        return stack;
    }

    [Test]
    public void Connect_and_accept_both_reach_Established()
    {
        var network = new InMemoryNetwork();
        var server = Stack(network, ServerHost);
        var client = Stack(network, ClientHost);
        using var listener = server.Listen(80);

        var connection = client.Connect(ServerHost, 80, 5000);
        var accepted = listener.Accept(5000);

        Assert.Multiple(() =>
        {
            Assert.That(connection.State, Is.EqualTo(TcpState.Established));
            Assert.That(accepted.State, Is.EqualTo(TcpState.Established));
            Assert.That(connection.RemoteHost, Is.EqualTo(ServerHost));
            Assert.That(connection.RemotePort, Is.EqualTo(80));
            Assert.That(connection.LocalPort, Is.InRange(49152, 65535));
            Assert.That(accepted.RemoteHost, Is.EqualTo(ClientHost));
            Assert.That(accepted.RemotePort, Is.EqualTo(connection.LocalPort));
            Assert.That(accepted.LocalPort, Is.EqualTo(80));
        });
    }

    [Test]
    public void Ephemeral_ports_start_at_a_random_place()
    {
        // RFC 6056: a fixed starting port makes a new stack reuse the 4-tuples of the last one,
        // which a peer may still hold in TIME-WAIT.
        var firstPorts = Enumerable.Range(0, 5).Select(_ =>
        {
            var network = new InMemoryNetwork();
            Stack(network, ServerHost).Listen(80);
            return Stack(network, ClientHost).Connect(ServerHost, 80, 5000).LocalPort;
        }).ToList();

        Assert.That(firstPorts.Distinct().Count(), Is.GreaterThan(1));
    }

    [Test]
    public void Connecting_to_a_closed_port_is_refused()
    {
        var network = new InMemoryNetwork();
        Stack(network, ServerHost);
        var client = Stack(network, ClientHost);

        var ex = Assert.Throws<NetException>(() => client.Connect(ServerHost, 81, 5000));
        Assert.That(ex!.Error, Is.EqualTo(NetError.ConnectionRefused));
    }

    [Test]
    public void Connecting_to_a_silent_host_times_out_after_retries()
    {
        var network = new InMemoryNetwork();
        var client = Stack(network, ClientHost, settings: new TcpSettings(InitialRtoMs: 20, MaxRetries: 3));

        var ex = Assert.Throws<NetException>(() => client.Connect(ServerHost, 80, 5000));
        Assert.That(ex!.Error, Is.EqualTo(NetError.TimedOut));
    }

    [TestCase(1)]
    [TestCase(2)]
    [TestCase(3)]
    [TestCase(4)]
    [TestCase(5)]
    public void Handshake_survives_a_lossy_network(int seed)
    {
        var network = new InMemoryNetwork();
        var server = Stack(network, ServerHost, new LinkFaults(seed, DropRate: 0.2, DuplicateRate: 0.1, MaxDelayMs: 20));
        var client = Stack(network, ClientHost, new LinkFaults(seed + 100, DropRate: 0.2, DuplicateRate: 0.1, MaxDelayMs: 20));
        using var listener = server.Listen(80);

        var connection = client.Connect(ServerHost, 80, 10000);
        var accepted = listener.Accept(10000);

        Assert.Multiple(() =>
        {
            Assert.That(connection.State, Is.EqualTo(TcpState.Established));
            Assert.That(accepted.State, Is.EqualTo(TcpState.Established));
            Assert.That(accepted.RemotePort, Is.EqualTo(connection.LocalPort));
        });
    }

    [Test]
    public void One_server_accepts_several_clients()
    {
        var network = new InMemoryNetwork();
        var server = Stack(network, ServerHost);
        var client = Stack(network, ClientHost);
        using var listener = server.Listen(80);

        var clientPorts = Enumerable.Range(0, 3).Select(_ => client.Connect(ServerHost, 80, 5000).LocalPort).ToList();
        var acceptedPorts = Enumerable.Range(0, 3).Select(_ => listener.Accept(5000).RemotePort).ToList();

        Assert.Multiple(() =>
        {
            Assert.That(clientPorts, Is.Unique);
            Assert.That(acceptedPorts, Is.EquivalentTo(clientPorts));
        });
    }

    [Test]
    public void Accept_times_out_when_nobody_connects()
    {
        var network = new InMemoryNetwork();
        using var listener = Stack(network, ServerHost).Listen(80);

        var ex = Assert.Throws<NetException>(() => listener.Accept(100));
        Assert.That(ex!.Error, Is.EqualTo(NetError.TimedOut));
    }

    [Test]
    public void Listening_on_a_port_twice_fails_until_the_first_listener_closes()
    {
        var network = new InMemoryNetwork();
        var server = Stack(network, ServerHost);
        var first = server.Listen(80);

        var ex = Assert.Throws<NetException>(() => server.Listen(80));
        Assert.That(ex!.Error, Is.EqualTo(NetError.AddressInUse));

        first.Dispose();
        Assert.DoesNotThrow(() => server.Listen(80).Dispose());
    }
}
