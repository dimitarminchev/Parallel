using Parallel.Shared.Protocol;
using Parallel.Tests.Infrastructure;

namespace Parallel.Tests;

/// <summary>Room relaying, handshake validation and server bookkeeping, against the real server.</summary>
public sealed class RoomRelayTests : IAsyncLifetime
{
    private TestServer _server = null!;

    public async Task InitializeAsync() => _server = await TestServer.StartAsync();

    public async Task DisposeAsync() => await _server.DisposeAsync();

    [Fact]
    public async Task Chat_reaches_everyone_else_in_the_room_but_not_the_sender()
    {
        var a = await _server.JoinAsync("A");
        var b = await _server.JoinAsync("B");
        var c = await _server.JoinAsync("C");

        a.Send(Messages.Text(PacketType.Chat, "Hello room"));

        foreach (var receiver in new[] { b, c })
        {
            var chat = await receiver.WaitForAsync(PacketType.Chat);
            Assert.Equal(("Hello room", a.Id), (Messages.ParseText(chat.Body), chat.SourceId));
        }
        await Task.Delay(200);
        Assert.False(a.Has(PacketType.Chat));
    }

    [Fact]
    public async Task Chat_larger_than_8_KB_is_dropped()
    {
        var a = await _server.JoinAsync("A");
        var b = await _server.JoinAsync("B");
        a.Send(Messages.Text(PacketType.Chat, new string('x', 9000)));
        a.Send(Messages.Text(PacketType.Chat, "small"));
        var chat = await b.WaitForAsync(PacketType.Chat);
        Assert.Equal("small", Messages.ParseText(chat.Body));   // packets keep their order: the big one never came
        Assert.Single(b.All(PacketType.Chat));
    }

    [Fact]
    public async Task Media_state_is_broadcast_and_shown_to_late_joiners()
    {
        var a = await _server.JoinAsync("A");
        var b = await _server.JoinAsync("B");
        a.Send(Messages.MediaState(MediaFlags.Microphone | MediaFlags.Camera));

        var state = await b.WaitForAsync(PacketType.MediaState);
        Assert.Equal(a.Id, state.SourceId);
        Assert.Equal(MediaFlags.Microphone | MediaFlags.Camera, Messages.ParseMediaState(state.Body));

        var c = await _server.JoinAsync("C");
        Assert.Contains(c.Welcome.Participants, p => p.Id == a.Id && p.Flags == (MediaFlags.Microphone | MediaFlags.Camera));
    }

    [Fact]
    public async Task Ping_is_answered_with_a_pong_carrying_the_same_timestamp()
    {
        var a = await _server.JoinAsync("A");
        a.Send(Messages.Ping(424242));
        var pong = await a.WaitForAsync(PacketType.Pong);
        Assert.Equal(424242, new BodyReader(pong.Body).ReadInt64());
    }

    [Fact]
    public async Task Screen_frames_go_to_everyone_without_subscribing()
    {
        var sharer = await _server.JoinAsync("Sharer");
        var b = await _server.JoinAsync("B");
        var c = await _server.JoinAsync("C");

        sharer.Send(ScreenFrameCodec.Begin(1, 64, 64, keyFrame: true, tileCount: 0, estimatedBytes: 0).ToPacket());

        foreach (var viewer in new[] { b, c })
            Assert.Equal(sharer.Id, (await viewer.WaitForAsync(PacketType.ScreenFrame)).SourceId);
        await Task.Delay(200);
        Assert.False(sharer.Has(PacketType.ScreenFrame));
    }

    [Fact]
    public async Task Subscribing_to_yourself_is_ignored()
    {
        var a = await _server.JoinAsync("A");
        var b = await _server.JoinAsync("B");
        a.Send(Messages.IdList(PacketType.SubscribeCameras, [a.Id]));
        await Task.Delay(200);
        a.Send(CameraFrameCodec.Build(1, 2, 2, [0xFF, 0xD9]));
        await Task.Delay(300);
        Assert.False(a.Has(PacketType.CameraFrame));
        Assert.False(b.Has(PacketType.CameraFrame));
    }

    [Fact]
    public async Task Room_names_are_case_insensitive()
    {
        var a = await _server.JoinAsync("A", "Team");
        var b = await _server.JoinAsync("B", "TEAM");
        Assert.Equal(a.Id, Assert.Single(b.Welcome.Participants).Id);
    }

    [Fact]
    public async Task Names_and_rooms_are_trimmed()
    {
        await _server.JoinAsync("A", "lobby");
        var b = await _server.JoinAsync("  Bob  ", "  lobby ");
        Assert.Equal("A", Assert.Single(b.Welcome.Participants).DisplayName);
        Assert.Equal("lobby", b.Welcome.RoomId);
    }

    [Fact]
    public async Task Every_participant_gets_a_unique_id()
    {
        var clients = await Task.WhenAll(Enumerable.Range(0, 10).Select(i => _server.JoinAsync($"P{i}")));
        Assert.Equal(10, clients.Select(c => c.Id).Distinct().Count());
    }

    [Fact]
    public async Task Wrong_protocol_version_is_rejected()
    {
        var hello = new PacketBuilder(PacketType.Hello).WriteInt32(99).WriteString("r").WriteString("Old client").ToPacket();
        var reply = await TestClient.HandshakeReplyAsync(_server.EndPoint, hello);
        Assert.Equal(PacketType.Error, reply!.Type);
        Assert.Contains("Protocol version 99", Messages.ParseText(reply.Body));
        reply.Release();
    }

    [Fact]
    public async Task First_packet_must_be_hello()
    {
        var reply = await TestClient.HandshakeReplyAsync(_server.EndPoint, Messages.Ping(1));
        Assert.Equal((PacketType.Error, "Expected Hello."), (reply!.Type, Messages.ParseText(reply.Body)));
        reply.Release();
    }

    [Theory]
    [InlineData("r", "")]
    [InlineData("r", "   ")]
    [InlineData("", "Ada")]
    public async Task Empty_room_or_name_is_rejected(string room, string name)
    {
        var reply = await TestClient.HandshakeReplyAsync(_server.EndPoint, Messages.Hello(room, name));
        Assert.Equal(PacketType.Error, reply!.Type);
        reply.Release();
    }

    [Fact]
    public async Task Names_longer_than_64_characters_are_rejected()
    {
        var reply = await TestClient.HandshakeReplyAsync(_server.EndPoint, Messages.Hello("r", new string('n', 65)));
        Assert.Equal("Display name must be 1-64 characters.", Messages.ParseText(reply!.Body));
        reply.Release();
    }

    [Fact]
    public async Task Room_and_participant_counts_follow_joins_and_leaves()
    {
        var server = _server.Server;
        var a = await _server.JoinAsync("A", "one");
        var b = await _server.JoinAsync("B", "one");
        var c = await _server.JoinAsync("C", "two");
        Assert.Equal((2, 3), (server.RoomCount, server.ParticipantCount));

        c.Dispose();
        await Eventually.TrueAsync(() => server.RoomCount == 1, "the empty room closes");
        Assert.Equal(2, server.ParticipantCount);

        a.Dispose();
        b.Dispose();
        await Eventually.TrueAsync(() => server.RoomCount == 0 && server.ParticipantCount == 0, "every room closes");
    }

    [Fact]
    public async Task Traffic_counters_grow()
    {
        var a = await _server.JoinAsync("A");
        var b = await _server.JoinAsync("B");
        var before = _server.Server.Traffic;
        a.Send(Messages.Text(PacketType.Chat, new string('x', 1000)));
        await b.WaitForAsync(PacketType.Chat);
        await Eventually.TrueAsync(() => _server.Server.Traffic.In >= before.In + 1000 && _server.Server.Traffic.Out >= before.Out + 1000,
            "the chat is counted in and out");
    }
}
