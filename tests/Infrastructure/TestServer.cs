using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using Parallel.Server;
using Parallel.Shared.Networking;
using Parallel.Shared.Protocol;

namespace Parallel.Tests.Infrastructure;

/// <summary>The real <see cref="ConferenceServer"/> on a random loopback port, stopped on dispose.</summary>
public sealed class TestServer : IAsyncDisposable
{
    private readonly CancellationTokenSource _cts = new();
    private readonly List<TestClient> _clients = new();

    private TestServer(ConferenceServer server) => Server = server;

    public ConferenceServer Server { get; }
    public IPEndPoint EndPoint { get; private set; } = null!;

    public static async Task<TestServer> StartAsync(int maxActiveSpeakers = 4)
    {
        var server = new ConferenceServer(new ServerOptions { Port = 0, BindAddress = IPAddress.Loopback, MaxActiveSpeakers = maxActiveSpeakers });
        var test = new TestServer(server);
        _ = server.RunAsync(test._cts.Token);
        test.EndPoint = await server.Started.WaitAsync(TimeSpan.FromSeconds(5));
        return test;
    }

    /// <summary>Connects a raw protocol client and completes the handshake.</summary>
    public async Task<TestClient> JoinAsync(string name, string room = "r1")
    {
        var client = await TestClient.ConnectAsync(EndPoint, room, name);
        lock (_clients) _clients.Add(client);
        return client;
    }

    /// <summary>Stops the listener and every session; connected clients see the connection close.</summary>
    public void Stop() => _cts.Cancel();

    public async ValueTask DisposeAsync()
    {
        lock (_clients) foreach (var c in _clients) c.Dispose();
        _cts.Cancel();
        await Task.Delay(50);
        _cts.Dispose();
    }
}

/// <summary>Minimal protocol client that records every packet it receives.</summary>
public sealed class TestClient : IDisposable
{
    private readonly TcpClient _tcp;
    private readonly NetworkStream _stream;
    private readonly ConcurrentQueue<PooledPacket> _received = new();
    private readonly SemaphoreSlim _arrived = new(0);
    private readonly SemaphoreSlim _writeLock = new(1);

    private TestClient(TcpClient tcp, WelcomeMessage welcome)
    {
        _tcp = tcp;
        _stream = tcp.GetStream();
        Welcome = welcome;
        _ = Task.Run(ReadLoopAsync);
    }

    public WelcomeMessage Welcome { get; }
    public int Id => Welcome.YourId;

    public static async Task<TestClient> ConnectAsync(IPEndPoint endPoint, string room, string name)
    {
        var tcp = new TcpClient { NoDelay = true };
        await tcp.ConnectAsync(endPoint);
        var hello = Messages.Hello(room, name);
        await tcp.GetStream().WriteAsync(hello.Memory);
        hello.Release();
        var reply = await PacketStream.ReadAsync(tcp.GetStream(), default);
        Assert.Equal(PacketType.Welcome, reply!.Type);
        var welcome = Messages.ParseWelcome(reply.Body);
        reply.Release();
        return new TestClient(tcp, welcome);
    }

    /// <summary>Sends <paramref name="first"/> on a fresh connection and returns the server's first reply.</summary>
    public static async Task<PooledPacket?> HandshakeReplyAsync(IPEndPoint endPoint, PooledPacket first)
    {
        using var tcp = new TcpClient();
        await tcp.ConnectAsync(endPoint);
        var stream = tcp.GetStream();
        await stream.WriteAsync(first.Memory);
        first.Release();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        return await PacketStream.ReadAsync(stream, timeout.Token);
    }

    private async Task ReadLoopAsync()
    {
        try
        {
            while (true)
            {
                var p = await PacketStream.ReadAsync(_stream, default);
                if (p is null) return;
                _received.Enqueue(p);
                _arrived.Release();
            }
        }
        catch { }
    }

    public void Send(PooledPacket packet)
    {
        _writeLock.Wait();
        try { _stream.Write(packet.Memory.Span); }
        finally { _writeLock.Release(); packet.Release(); }
    }

    public bool Has(PacketType type) => _received.Any(p => p.Type == type);
    public IEnumerable<PooledPacket> All(PacketType type) => _received.Where(p => p.Type == type).ToList();
    public void Clear() => _received.Clear();

    public async Task<PooledPacket> WaitForAsync(PacketType type, Func<PooledPacket, bool>? predicate = null)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline)
        {
            var match = _received.FirstOrDefault(p => p.Type == type && (predicate?.Invoke(p) ?? true));
            if (match != null) return match;
            await _arrived.WaitAsync(TimeSpan.FromMilliseconds(100));
        }
        throw new TimeoutException($"No {type} received. Got: {string.Join(", ", _received.Select(p => p.Type))}");
    }

    public void Dispose() => _tcp.Dispose();
}

/// <summary>Polls an asynchronous condition.</summary>
public static class Eventually
{
    public static async Task TrueAsync(Func<bool> condition, string because, int timeoutMs = 5000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException($"Timed out waiting until {because}.");
            await Task.Delay(20);
        }
    }
}

/// <summary>Finds files in the repository from the test output folder.</summary>
public static class Repo
{
    public static string Root { get; } = FindRoot();

    public static string Path(params string[] parts) => System.IO.Path.Combine([Root, .. parts]);

    private static string FindRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            if (File.Exists(System.IO.Path.Combine(dir.FullName, "Parallel.sln"))) return dir.FullName;
        }
        throw new InvalidOperationException("Parallel.sln not found above " + AppContext.BaseDirectory);
    }
}
