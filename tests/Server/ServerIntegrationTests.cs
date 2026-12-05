using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using Parallel.Server;
using Parallel.Shared.Networking;
using Parallel.Shared.Protocol;

namespace Parallel.Tests;

/// <summary>Runs the real server on a random port and talks to it with raw protocol clients.</summary>
public sealed class ServerIntegrationTests : IAsyncLifetime
{
    private readonly CancellationTokenSource _cts = new();
    private ConferenceServer _server = null!;
    private IPEndPoint _endPoint = null!;
    private readonly List<TestClient> _clients = new();

    public async Task InitializeAsync()
    {
        _server = new ConferenceServer(new ServerOptions { Port = 0, BindAddress = IPAddress.Loopback, MaxActiveSpeakers = 1 });
        _ = _server.RunAsync(_cts.Token);
        _endPoint = await _server.Started.WaitAsync(TimeSpan.FromSeconds(5));
    }

    public async Task DisposeAsync()
    {
        foreach (var c in _clients) c.Dispose();
        _cts.Cancel();
        await Task.Delay(50);
    }

    private async Task<TestClient> JoinAsync(string name, string room = "r1")
    {
        var client = await TestClient.ConnectAsync(_endPoint, room, name);
        _clients.Add(client);
        return client;
    }

    [Fact]
    public async Task Participants_see_each_other_join_and_leave()
    {
        var a = await JoinAsync("A");
        Assert.Empty(a.Welcome.Participants);

        var b = await JoinAsync("B");
        Assert.Equal("A", Assert.Single(b.Welcome.Participants).DisplayName);

        var joined = await a.WaitForAsync(PacketType.ParticipantJoined);
        Assert.Equal("B", Messages.ParseParticipantJoined(joined.Body).DisplayName);

        b.Dispose();
        var left = await a.WaitForAsync(PacketType.ParticipantLeft);
        Assert.Equal(b.Id, left.SourceId);
    }

    [Fact]
    public async Task Rooms_are_isolated()
    {
        var a = await JoinAsync("A", "room-x");
        var b = await JoinAsync("B", "room-y");
        Assert.Empty(b.Welcome.Participants);
        b.Send(Messages.Text(PacketType.Chat, "hello"));
        await Task.Delay(300);
        Assert.False(a.Has(PacketType.Chat));
    }

    [Fact]
    public async Task Camera_video_only_reaches_subscribers_and_source_id_is_stamped_by_server()
    {
        var a = await JoinAsync("A");
        var b = await JoinAsync("B");
        var c = await JoinAsync("C");

        a.Send(Messages.IdList(PacketType.SubscribeCameras, [b.Id]));
        await Task.Delay(200);

        var frame = CameraFrameCodec.Build(1, 2, 2, [0xFF, 0xD8, 0xFF, 0xD9]);
        frame.SourceId = 999;   // spoof attempt
        b.Send(frame);

        var received = await a.WaitForAsync(PacketType.CameraFrame);
        Assert.Equal(b.Id, received.SourceId);
        await Task.Delay(300);
        Assert.False(c.Has(PacketType.CameraFrame));

        // Unsubscribe: no more frames.
        a.Send(Messages.IdList(PacketType.SubscribeCameras, []));
        await Task.Delay(200);
        a.Clear();
        b.Send(CameraFrameCodec.Build(2, 2, 2, [0xFF, 0xD8, 0xFF, 0xD9]));
        await Task.Delay(300);
        Assert.False(a.Has(PacketType.CameraFrame));
    }

    [Fact]
    public async Task Only_active_speakers_are_forwarded()
    {
        var listener = await JoinAsync("Listener");
        var first = await JoinAsync("First");
        var second = await JoinAsync("Second");
        var pcm = new byte[AudioFormat.BytesPerFrame];

        first.Send(AudioCodec.Build(0, 200, pcm));
        var audio = await listener.WaitForAsync(PacketType.Audio);
        Assert.Equal(first.Id, audio.SourceId);

        var speakers = await listener.WaitForAsync(PacketType.ActiveSpeakers, p => Messages.ParseIdList(p.Body).Contains(first.Id));
        Assert.NotNull(speakers);

        // MaxActiveSpeakers = 1 and "First" holds the slot: "Second" is not forwarded.
        listener.Clear();
        second.Send(AudioCodec.Build(0, 150, pcm));
        await Task.Delay(300);
        Assert.DoesNotContain(listener.All(PacketType.Audio), p => p.SourceId == second.Id);
    }

    [Fact]
    public async Task Late_joiner_triggers_keyframe_request_to_screen_sharer()
    {
        var sharer = await JoinAsync("Sharer");
        sharer.Send(Messages.MediaState(MediaFlags.ScreenShare));
        await Task.Delay(200);
        sharer.Clear();

        var late = await JoinAsync("Late");
        Assert.Contains(late.Welcome.Participants, p => p.Id == sharer.Id && p.Flags.HasFlag(MediaFlags.ScreenShare));
        await sharer.WaitForAsync(PacketType.KeyFrameRequest);
    }

    [Fact]
    public async Task Bad_handshake_is_rejected_with_error()
    {
        using var tcp = new TcpClient();
        await tcp.ConnectAsync(_endPoint);
        var stream = tcp.GetStream();
        var hello = Messages.Hello("", "Nobody");
        await stream.WriteAsync(hello.Memory);
        hello.Release();
        var reply = await PacketStream.ReadAsync(stream, default);
        Assert.Equal(PacketType.Error, reply!.Type);
        reply.Release();
    }

    /// <summary>Minimal protocol client that records every packet it receives.</summary>
    private sealed class TestClient : IDisposable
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
}
