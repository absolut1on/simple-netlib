// Line-echo server and client over our own TCP -> our own UDP -> raw Windows sockets, on 127.0.0.1.
// Needs Administrator (raw sockets). Run the server in one elevated terminal and the client in another:
//   dotnet run -- server 9000
//   dotnet run -- client 9000
using SimpleNetSockets;
using SimpleTcp;

const ushort EchoTcpPort = 7; // the classic echo port, inside our TCP

if (args.Length != 2 || !ushort.TryParse(args[1], out ushort udpPort) || args[0] is not ("server" or "client"))
{
    Console.Error.WriteLine("Usage: SimpleTcp.Demo server <udpPort>   |   SimpleTcp.Demo client <serverUdpPort>");
    return 1;
}

try
{
    return args[0] == "server" ? RunServer(udpPort) : RunClient(udpPort);
}
catch (NetException ex) when (ex.Error == NetError.AccessDenied)
{
    Console.Error.WriteLine("Raw sockets need Administrator. Run this from an elevated terminal.");
    return 2;
}
catch (NetException ex)
{
    Console.Error.WriteLine($"Network error: {ex.Error}");
    return 3;
}

static int RunServer(ushort udpPort)
{
    using var stack = new TcpStack(new UdpLink(new IpEndpoint(IPv4Address.Loopback, udpPort)));
    using var listener = stack.Listen(EchoTcpPort);
    Console.WriteLine($"Echo server on {stack.LocalHost}, TCP port {EchoTcpPort}. Ctrl+C to stop.");

    while (true)
    {
        var connection = listener.Accept(Timeout.Infinite);
        new Thread(() => Echo(connection)) { IsBackground = true }.Start();
    }
}

static void Echo(TcpConnection connection)
{
    string who = $"{connection.RemoteHost} TCP port {connection.RemotePort}";
    Console.WriteLine($"+ {who} connected");
    try
    {
        // Disposing the stream closes our side once the client has closed theirs.
        using var stream = connection.GetStream();
        using var reader = new StreamReader(stream);
        using var writer = new StreamWriter(stream) { AutoFlush = true };
        while (reader.ReadLine() is { } line)
        {
            Console.WriteLine($"  {who}: {line}");
            writer.WriteLine(line);
        }
        Console.WriteLine($"- {who} closed");
    }
    catch (NetException ex)
    {
        Console.WriteLine($"! {who}: {ex.Error}");
    }
}

static int RunClient(ushort serverUdpPort)
{
    using var stack = new TcpStack(new UdpLink(new IpEndpoint(IPv4Address.Loopback, 0)));
    var connection = stack.Connect(new IpEndpoint(IPv4Address.Loopback, serverUdpPort), EchoTcpPort, 5000);
    Console.WriteLine($"Connected from {stack.LocalHost} TCP port {connection.LocalPort}. Type lines; an empty line quits.");

    using (var stream = connection.GetStream())
    using (var reader = new StreamReader(stream))
    using (var writer = new StreamWriter(stream) { AutoFlush = true })
    {
        while (Console.ReadLine() is { Length: > 0 } line)
        {
            writer.WriteLine(line);
            Console.WriteLine($"echo: {reader.ReadLine()}");
        }
    }

    // Give our FIN and the server's FIN a moment to cross before the stack shuts down.
    var deadline = DateTime.UtcNow.AddSeconds(3);
    while (connection.State is not (TcpState.TimeWait or TcpState.Closed) && DateTime.UtcNow < deadline)
        Thread.Sleep(10);
    Console.WriteLine($"Closed ({connection.State}).");
    return 0;
}
