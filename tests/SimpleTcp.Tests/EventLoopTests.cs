using SimpleNetSockets;

namespace SimpleTcp.Tests;

// The stack runs on one event-loop thread; API calls from any thread post work to it and wait.
public class EventLoopTests
{
    private static readonly IpEndpoint ClientHost = new(IPv4Address.Parse("10.0.0.1"), 1);
    private static readonly IpEndpoint ServerHost = new(IPv4Address.Parse("10.0.0.2"), 1);
    private static readonly TcpSettings Settings = new(InitialRtoMs: 100, MinRtoMs: 50, TimeWaitMs: 100);

    private InMemoryNetwork _network = null!;
    private TcpStack _client = null!, _server = null!;

    [SetUp]
    public void SetUp()
    {
        _network = new InMemoryNetwork();
        _server = new TcpStack(_network.Attach(ServerHost), Settings);
        _client = new TcpStack(_network.Attach(ClientHost), Settings);
    }

    [TearDown]
    public void TearDown()
    {
        _client.Dispose();
        _server.Dispose();
    }

    // Blocking calls each need a real thread; the thread pool only grows slowly, so don't borrow from it.
    private static Task<T> OnOwnThread<T>(Func<T> work) =>
        Task.Factory.StartNew(work, TaskCreationOptions.LongRunning);

    [Test]
    public void Fifty_clients_on_fifty_threads_each_get_their_own_echo()
    {
        using var listener = _server.Listen(7);
        var server = OnOwnThread(() =>
        {
            var echoes = new List<Task<bool>>();
            for (int i = 0; i < 50; i++)
            {
                var connection = listener.Accept(10_000);
                echoes.Add(OnOwnThread(() =>
                {
                    var request = DataTransferTests.ReceiveExactly(connection, 1000, 10_000);
                    connection.Send(request);
                    return true;
                }));
            }
            Task.WaitAll(echoes.ToArray());
            return true;
        });

        var clients = Enumerable.Range(0, 50).Select(i => OnOwnThread(() =>
        {
            var connection = _client.Connect(ServerHost, 7, 10_000);
            var data = Enumerable.Repeat((byte)i, 1000).ToArray();
            connection.Send(data);
            var echo = DataTransferTests.ReceiveExactly(connection, 1000, 10_000);
            connection.Close();
            return echo.SequenceEqual(data);
        })).ToArray();

        Assert.Multiple(() =>
        {
            Assert.That(Task.WaitAll(clients, 30_000), Is.True, "all clients finished");
            Assert.That(clients.All(c => c.Result), Is.True, "each got its own bytes back");
            Assert.That(server.Wait(30_000), Is.True);
        });
    }

    [Test]
    public void A_receive_that_times_out_leaves_the_connection_working()
    {
        using var listener = _server.Listen(7);
        var client = _client.Connect(ServerHost, 7, 5000);
        var server = listener.Accept(5000);

        Assert.Throws<NetException>(() => server.Receive(new byte[10], 100));
        client.Send([1, 2, 3]);

        Assert.That(DataTransferTests.ReceiveExactly(server, 3), Is.EqualTo(new byte[] { 1, 2, 3 }));
    }

    [Test]
    public void Disposing_the_stack_releases_a_blocked_Receive()
    {
        using var listener = _server.Listen(7);
        _client.Connect(ServerHost, 7, 5000);
        var server = listener.Accept(5000);
        var receiving = Task.Run(() => server.Receive(new byte[10], Timeout.Infinite));
        Thread.Sleep(100);

        _server.Dispose();

        var ex = Assert.Throws<AggregateException>(() => receiving.Wait(2000));
        Assert.That(ex!.InnerException, Is.InstanceOf<ObjectDisposedException>());
    }

    [Test]
    public void Disposing_the_stack_releases_a_blocked_Accept()
    {
        var listener = _server.Listen(7);
        var accepting = Task.Run(() => listener.Accept(Timeout.Infinite));
        Thread.Sleep(100);

        _server.Dispose();

        var ex = Assert.Throws<AggregateException>(() => accepting.Wait(2000));
        Assert.That(ex!.InnerException, Is.InstanceOf<ObjectDisposedException>());
    }

    [Test]
    public void Disposing_the_stack_releases_a_blocked_Connect()
    {
        // Nobody is at this address, and the retries would take a long time to run out.
        using var lonely = new TcpStack(_network.Attach(new IpEndpoint(IPv4Address.Parse("10.0.0.9"), 1)),
            new TcpSettings(InitialRtoMs: 5000));
        var connecting = Task.Run(() => lonely.Connect(new IpEndpoint(IPv4Address.Parse("10.0.0.99"), 1), 80, Timeout.Infinite));
        Thread.Sleep(100);

        lonely.Dispose();

        var ex = Assert.Throws<AggregateException>(() => connecting.Wait(2000));
        Assert.That(ex!.InnerException, Is.InstanceOf<ObjectDisposedException>());
    }

    [Test]
    public void Calls_on_a_disposed_stack_throw_ObjectDisposed()
    {
        _server.Dispose();

        Assert.Multiple(() =>
        {
            Assert.Throws<ObjectDisposedException>(() => _server.Listen(80));
            Assert.Throws<ObjectDisposedException>(() => _server.Connect(ClientHost, 80, 1000));
        });
    }
}
