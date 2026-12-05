using Parallel.Shared.Networking;
using Parallel.Shared.Protocol;

namespace Parallel.Tests;

public class ProtocolTests
{
    [Fact]
    public async Task Packets_round_trip_through_a_stream()
    {
        var stream = new MemoryStream();
        var hello = Messages.Hello("room-1", "Ada Lovelace");
        var welcome = Messages.Welcome(7, "room-1", [new ParticipantInfo(3, "Grace", MediaFlags.Camera | MediaFlags.Microphone)]);
        stream.Write(hello.Memory.Span);
        stream.Write(welcome.Memory.Span);
        hello.Release();
        welcome.Release();
        stream.Position = 0;

        var p1 = await PacketStream.ReadAsync(stream, default);
        Assert.Equal(PacketType.Hello, p1!.Type);
        var h = Messages.ParseHello(p1.Body);
        Assert.Equal(("room-1", "Ada Lovelace", ProtocolConstants.ProtocolVersion), (h.RoomId, h.DisplayName, h.ProtocolVersion));

        var p2 = await PacketStream.ReadAsync(stream, default);
        var w = Messages.ParseWelcome(p2!.Body);
        Assert.Equal(7, w.YourId);
        Assert.Equal(new ParticipantInfo(3, "Grace", MediaFlags.Camera | MediaFlags.Microphone), Assert.Single(w.Participants));

        Assert.Null(await PacketStream.ReadAsync(stream, default));   // clean EOF
        p1.Release();
        p2.Release();
    }

    [Fact]
    public async Task Oversized_length_is_rejected()
    {
        var bytes = new byte[ProtocolConstants.HeaderSize];
        BitConverter.TryWriteBytes(bytes, ProtocolConstants.MaxBodySize + 1);
        await Assert.ThrowsAsync<InvalidDataException>(async () => await PacketStream.ReadAsync(new MemoryStream(bytes), default));
    }

    [Fact]
    public async Task Queue_drains_by_priority_and_drops_oldest_when_full()
    {
        var queue = new OutboundQueue(controlCapacity: 10, audioCapacity: 10, screenCapacity: 10, cameraCapacity: 2);
        var dropped = new List<long>();
        queue.PacketDropped += p => dropped.Add(new BodyReader(p.Body).ReadInt64());

        for (int i = 1; i <= 3; i++) queue.Enqueue(CameraFrameCodec.Build(i, 1, 1, [1]), SendLane.Camera);
        queue.Enqueue(Messages.Ping(99), SendLane.Control);

        var first = await queue.DequeueAsync(default);
        Assert.Equal(PacketType.Ping, first!.Type);           // control overtakes queued video
        var second = await queue.DequeueAsync(default);
        var third = await queue.DequeueAsync(default);
        Assert.Equal(2, new BodyReader(second!.Body).ReadInt64());
        Assert.Equal(3, new BodyReader(third!.Body).ReadInt64());
        Assert.Equal([1L], dropped);                           // oldest camera frame was dropped

        queue.Complete();
        Assert.Null(await queue.DequeueAsync(default));
        foreach (var p in new[] { first, second, third }) p.Release();
    }
}
