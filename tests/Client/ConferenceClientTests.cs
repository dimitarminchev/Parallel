using System.Collections.Concurrent;
using Parallel.Client.Networking;
using Parallel.Shared.Protocol;
using Parallel.Tests.Infrastructure;

namespace Parallel.Tests;

/// <summary>The client's network layer (ConferenceClient) against the real server.</summary>
public sealed class ConferenceClientTests : IAsyncLifetime
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);
    private TestServer _server = null!;
    private readonly List<ConferenceClient> _clients = new();

    public async Task InitializeAsync() => _server = await TestServer.StartAsync();

    public async Task DisposeAsync()
    {
        foreach (var c in _clients) await c.DisposeAsync();
        await _server.DisposeAsync();
    }

    /// <summary>Connects, lets the test attach event handlers, then starts the network loops.</summary>
    private async Task<(ConferenceClient Client, WelcomeMessage Welcome)> ConnectAsync(string name, Action<ConferenceClient>? attach = null)
    {
        var client = new ConferenceClient();
        _clients.Add(client);
        var welcome = await client.ConnectAsync("127.0.0.1", _server.EndPoint.Port, "r1", name, CancellationToken.None);
        attach?.Invoke(client);
        client.Start();
        return (client, welcome);
    }

    [Fact]
    public async Task Connect_returns_the_welcome_and_sets_the_identity()
    {
        var raw = await _server.JoinAsync("Already here");
        var (client, welcome) = await ConnectAsync("Ada");
        Assert.Equal("r1", client.RoomId);
        Assert.Equal(welcome.YourId, client.SelfId);
        Assert.NotEqual(raw.Id, client.SelfId);
        Assert.Equal("Already here", Assert.Single(welcome.Participants).DisplayName);
    }

    [Fact]
    public async Task Rejected_handshake_throws_with_the_server_reason()
    {
        var client = new ConferenceClient();
        _clients.Add(client);
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            client.ConnectAsync("127.0.0.1", _server.EndPoint.Port, "", "Ada", CancellationToken.None));
        Assert.Equal("Room id must be 1-64 characters.", ex.Message);
    }

    [Fact]
    public async Task Join_chat_media_state_and_leave_events_are_raised()
    {
        var joined = new TaskCompletionSource<ParticipantInfo>();
        var left = new TaskCompletionSource<int>();
        var chat = new TaskCompletionSource<(int, string)>();
        var media = new TaskCompletionSource<(int, MediaFlags)>();
        await ConnectAsync("Ada", c =>
        {
            c.ParticipantJoined += p => joined.TrySetResult(p);
            c.ParticipantLeft += id => left.TrySetResult(id);
            c.ChatReceived += (id, text) => chat.TrySetResult((id, text));
            c.MediaStateChanged += (id, flags) => media.TrySetResult((id, flags));
        });

        var grace = await _server.JoinAsync("Grace");
        var info = await joined.Task.WaitAsync(Timeout);
        Assert.Equal((grace.Id, "Grace"), (info.Id, info.DisplayName));

        grace.Send(Messages.Text(PacketType.Chat, "Hi Ada"));
        Assert.Equal((grace.Id, "Hi Ada"), await chat.Task.WaitAsync(Timeout));

        grace.Send(Messages.MediaState(MediaFlags.Camera));
        Assert.Equal((grace.Id, MediaFlags.Camera), await media.Task.WaitAsync(Timeout));

        grace.Dispose();
        Assert.Equal(grace.Id, await left.Task.WaitAsync(Timeout));
    }

    [Fact]
    public async Task Sent_packets_reach_other_participants()
    {
        var bob = await _server.JoinAsync("Bob");
        var (client, _) = await ConnectAsync("Ada");
        client.Send(Messages.Text(PacketType.Chat, "from the client"));
        client.Send(Messages.MediaState(MediaFlags.Microphone));

        var chat = await bob.WaitForAsync(PacketType.Chat);
        Assert.Equal(("from the client", client.SelfId), (Messages.ParseText(chat.Body), chat.SourceId));
        var state = await bob.WaitForAsync(PacketType.MediaState);
        Assert.Equal(MediaFlags.Microphone, Messages.ParseMediaState(state.Body));
    }

    [Fact]
    public async Task Media_speaker_and_keyframe_events_are_raised()
    {
        var camera = new TaskCompletionSource<int>();
        var screen = new TaskCompletionSource<int>();
        var audio = new TaskCompletionSource<byte>();
        var speakers = new ConcurrentQueue<int[]>();
        var keyFrame = new TaskCompletionSource();
        var (client, _) = await ConnectAsync("Viewer", c =>
        {
            c.CameraFrameReceived += p => camera.TrySetResult(p.SourceId);
            c.ScreenFrameReceived += p => screen.TrySetResult(p.SourceId);
            c.AudioReceived += p => audio.TrySetResult(AudioCodec.PeekLevel(p.Body));
            c.ActiveSpeakersChanged += ids => speakers.Enqueue(ids);
            c.KeyFrameRequested += () => keyFrame.TrySetResult();
        });
        var other = await _server.JoinAsync("Other");

        client.Send(Messages.IdList(PacketType.SubscribeCameras, [other.Id]));
        await Task.Delay(200);
        other.Send(CameraFrameCodec.Build(1, 2, 2, [0xFF, 0xD8, 0xFF, 0xD9]));
        other.Send(ScreenFrameCodec.Begin(1, 8, 8, keyFrame: true, tileCount: 0, estimatedBytes: 0).ToPacket());
        other.Send(AudioCodec.Build(1, 180, new byte[AudioFormat.BytesPerFrame]));

        Assert.Equal(other.Id, await camera.Task.WaitAsync(Timeout));
        Assert.Equal(other.Id, await screen.Task.WaitAsync(Timeout));
        Assert.Equal(180, await audio.Task.WaitAsync(Timeout));
        await Eventually.TrueAsync(() => speakers.Any(ids => ids.Contains(other.Id)), "the speaker list includes the talker");

        // A newcomer makes the server ask every screen sharer for a keyframe.
        client.Send(Messages.MediaState(MediaFlags.ScreenShare));
        await Task.Delay(200);
        await _server.JoinAsync("Late");
        await keyFrame.Task.WaitAsync(Timeout);
    }

    [Fact]
    public async Task Server_shutdown_raises_disconnected_once()
    {
        int count = 0;
        var disconnected = new TaskCompletionSource<string?>();
        await ConnectAsync("Ada", c => c.Disconnected += reason =>
        {
            Interlocked.Increment(ref count);
            disconnected.TrySetResult(reason);
        });

        _server.Stop();
        Assert.False(string.IsNullOrEmpty(await disconnected.Task.WaitAsync(Timeout)));
        await Task.Delay(200);
        Assert.Equal(1, count);
    }

    [Fact]
    public async Task Sending_after_dispose_releases_the_packet()
    {
        var (client, _) = await ConnectAsync("Ada");
        await client.DisposeAsync();
        var packet = Messages.Text(PacketType.Chat, "too late");
        client.Send(packet);
        Assert.Throws<ObjectDisposedException>(() => packet.Buffer);
    }

    [Fact]
    public async Task Connecting_to_a_closed_port_fails()
    {
        int port;
        await using (var probe = await TestServer.StartAsync()) port = probe.EndPoint.Port;
        await Task.Delay(100);

        var client = new ConferenceClient();
        _clients.Add(client);
        await Assert.ThrowsAnyAsync<Exception>(() => client.ConnectAsync("127.0.0.1", port, "r", "Ada", CancellationToken.None));
    }
}
