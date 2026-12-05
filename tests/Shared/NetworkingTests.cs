using Parallel.Shared.Networking;
using Parallel.Shared.Protocol;

namespace Parallel.Tests;

/// <summary>PacketStream framing edge cases and OutboundQueue lanes.</summary>
public class NetworkingTests
{
    /// <summary>Returns at most one byte per read, like a slow TCP connection.</summary>
    private sealed class TrickleStream(byte[] data) : MemoryStream(data)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) =>
            base.ReadAsync(buffer[..Math.Min(1, buffer.Length)], ct);
    }

    private static byte[] Bytes(params PooledPacket[] packets)
    {
        var ms = new MemoryStream();
        foreach (var p in packets) { ms.Write(p.Memory.Span); p.Release(); }
        return ms.ToArray();
    }

    [Fact]
    public async Task Packets_are_reassembled_from_one_byte_reads()
    {
        var stream = new TrickleStream(Bytes(Messages.Text(PacketType.Chat, "fragmented"), Messages.Ping(5)));
        var chat = await PacketStream.ReadAsync(stream, default);
        var ping = await PacketStream.ReadAsync(stream, default);
        Assert.Equal("fragmented", Messages.ParseText(chat!.Body));
        Assert.Equal(PacketType.Ping, ping!.Type);
        Assert.Null(await PacketStream.ReadAsync(stream, default));
        chat.Release();
        ping.Release();
    }

    [Fact]
    public async Task Packet_with_an_empty_body_is_read()
    {
        var p = await PacketStream.ReadAsync(new MemoryStream(Bytes(Messages.KeyFrameRequest())), default);
        Assert.Equal((PacketType.KeyFrameRequest, 0), (p!.Type, p.BodyLength));
        p.Release();
    }

    [Fact]
    public async Task Connection_closed_inside_a_header_throws() =>
        await Assert.ThrowsAsync<EndOfStreamException>(async () => await PacketStream.ReadAsync(new MemoryStream(new byte[4]), default));

    [Fact]
    public async Task Connection_closed_inside_a_body_throws()
    {
        var bytes = Bytes(Messages.Text(PacketType.Chat, "this body gets cut off"));
        await Assert.ThrowsAsync<EndOfStreamException>(async () => await PacketStream.ReadAsync(new MemoryStream(bytes[..^5]), default));
    }

    [Fact]
    public async Task Negative_length_is_rejected()
    {
        var bytes = new byte[ProtocolConstants.HeaderSize];
        BitConverter.TryWriteBytes(bytes, -1);
        await Assert.ThrowsAsync<InvalidDataException>(async () => await PacketStream.ReadAsync(new MemoryStream(bytes), default));
    }

    [Fact]
    public async Task Queue_drains_lanes_in_priority_order()
    {
        var queue = new OutboundQueue(10, 10, 10, 10);
        queue.Enqueue(CameraFrameCodec.Build(0, 1, 1, [1]), SendLane.Camera);
        queue.Enqueue(ScreenFrameCodec.Begin(0, 1, 1, true, 0, 0).ToPacket(), SendLane.Screen);
        queue.Enqueue(AudioCodec.Build(0, 0, []), SendLane.Audio);
        queue.Enqueue(Messages.Ping(0), SendLane.Control);

        var order = new List<PacketType>();
        for (int i = 0; i < 4; i++)
        {
            var p = await queue.DequeueAsync(default);
            order.Add(p!.Type);
            p.Release();
        }
        Assert.Equal([PacketType.Ping, PacketType.Audio, PacketType.ScreenFrame, PacketType.CameraFrame], order);
    }

    [Fact]
    public void Queue_counts_packets_per_lane()
    {
        var queue = new OutboundQueue(10, 10, 10, 10);
        queue.Enqueue(Messages.Ping(0), SendLane.Control);
        queue.Enqueue(Messages.Ping(1), SendLane.Control);
        queue.Enqueue(CameraFrameCodec.Build(0, 1, 1, [1]), SendLane.Camera);
        Assert.Equal((2, 1, 0), (queue.CountInLane(SendLane.Control), queue.CountInLane(SendLane.Camera), queue.CountInLane(SendLane.Screen)));
        queue.Complete();
    }

    [Fact]
    public void Enqueue_after_complete_releases_the_packet()
    {
        var queue = new OutboundQueue(10, 10, 10, 10);
        queue.Complete();
        var p = Messages.Ping(0);
        queue.Enqueue(p, SendLane.Control);
        Assert.Throws<ObjectDisposedException>(() => p.Buffer);   // the queue released our only reference
    }

    [Fact]
    public async Task Dequeue_honours_cancellation()
    {
        var queue = new OutboundQueue(10, 10, 10, 10);
        using var cts = new CancellationTokenSource(100);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await queue.DequeueAsync(cts.Token));
    }

    [Fact]
    public async Task Waiting_dequeue_wakes_up_when_a_packet_arrives()
    {
        var queue = new OutboundQueue(10, 10, 10, 10);
        var pending = queue.DequeueAsync(default).AsTask();
        await Task.Delay(50);
        Assert.False(pending.IsCompleted);
        queue.Enqueue(Messages.Ping(7), SendLane.Control);
        var p = await pending.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(PacketType.Ping, p!.Type);
        p.Release();
    }
}
