using System.Buffers.Binary;
using Parallel.Shared.Protocol;

namespace Parallel.Tests;

/// <summary>PacketBuilder / BodyReader encoding, PooledPacket reference counting and the media codecs.</summary>
public class PacketTests
{
    [Fact]
    public void Builder_writes_the_9_byte_header()
    {
        var p = new PacketBuilder(PacketType.Chat).WriteInt32(7).ToPacket(sourceId: 1234);
        var bytes = p.Memory.Span;
        Assert.Equal(ProtocolConstants.HeaderSize + 4, p.Length);
        Assert.Equal(4, BinaryPrimitives.ReadInt32LittleEndian(bytes));          // body length
        Assert.Equal((byte)PacketType.Chat, bytes[4]);                            // type
        Assert.Equal(1234, BinaryPrimitives.ReadInt32LittleEndian(bytes[5..]));  // source id
        p.Release();
    }

    [Fact]
    public void Builder_and_reader_round_trip_every_primitive()
    {
        var p = new PacketBuilder(PacketType.Chat, initialBodyCapacity: 1)   // forces the buffer to grow
            .WriteByte(0xAB)
            .WriteUInt16(0xBEEF)
            .WriteInt32(-123456)
            .WriteInt64(long.MinValue + 1)
            .WriteString("žluťoučký kůň")
            .WriteBytes([1, 2, 3])
            .ToPacket();

        var r = new BodyReader(p.Body);
        Assert.Equal(0xAB, r.ReadByte());
        Assert.Equal(0xBEEF, r.ReadUInt16());
        Assert.Equal(-123456, r.ReadInt32());
        Assert.Equal(long.MinValue + 1, r.ReadInt64());
        Assert.Equal("žluťoučký kůň", r.ReadString());
        Assert.Equal(3, r.Remaining);
        Assert.Equal([1, 2, 3], r.ReadToEnd().ToArray());
        Assert.Equal(0, r.Remaining);
        p.Release();
    }

    [Fact]
    public void Reserved_space_can_be_patched_later()
    {
        var b = new PacketBuilder(PacketType.ScreenFrame);
        int at32 = b.Reserve(4);
        int at16 = b.Reserve(2);
        b.WriteByte(9);
        b.PatchInt32(at32, 77);
        b.PatchUInt16(at16, 5);
        var p = b.ToPacket();
        var r = new BodyReader(p.Body);
        Assert.Equal((77, 5, 9), (r.ReadInt32(), (int)r.ReadUInt16(), (int)r.ReadByte()));
        p.Release();
    }

    [Fact]
    public void Strings_longer_than_65535_utf8_bytes_are_truncated()
    {
        var p = new PacketBuilder(PacketType.Chat).WriteString(new string('x', 70_000)).ToPacket();
        Assert.Equal(ushort.MaxValue, new BodyReader(p.Body).ReadString().Length);
        p.Release();
    }

    [Fact]
    public void Source_id_can_be_restamped_without_touching_the_body()
    {
        var p = Messages.Text(PacketType.Chat, "hi");
        p.SourceId = 31;
        Assert.Equal(31, p.SourceId);
        Assert.Equal("hi", Messages.ParseText(p.Body));
        p.Release();
    }

    [Fact]
    public void Pooled_packet_stays_usable_until_the_last_reference_is_released()
    {
        var p = Messages.Ping(1);
        p.AddRef();
        p.Release();
        Assert.Equal(PacketType.Ping, p.Type);   // one reference left
        p.Release();
        Assert.Throws<ObjectDisposedException>(() => p.Buffer);
    }

    [Fact]
    public void Releasing_too_often_throws()
    {
        var p = Messages.Ping(1);
        p.Release();
        Assert.Throws<InvalidOperationException>(p.Release);
    }

    [Fact]
    public void Camera_frame_codec_round_trips()
    {
        byte[] jpeg = [0xFF, 0xD8, 1, 2, 3, 0xFF, 0xD9];
        var p = CameraFrameCodec.Build(5_000_000, 1920, 1080, jpeg);
        Assert.Equal(PacketType.CameraFrame, p.Type);
        CameraFrameCodec.Parse(p.Body, out long ts, out int w, out int h, out var data);
        Assert.Equal((5_000_000L, 1920, 1080), (ts, w, h));
        Assert.Equal(jpeg, data.ToArray());
        p.Release();
    }

    [Fact]
    public void Audio_codec_round_trips_and_the_level_can_be_peeked()
    {
        var pcm = new byte[AudioFormat.BytesPerFrame];
        new Random(3).NextBytes(pcm);
        var p = AudioCodec.Build(777, 201, pcm);
        Assert.Equal(201, AudioCodec.PeekLevel(p.Body));
        AudioCodec.Parse(p.Body, out long ts, out byte level, out var samples);
        Assert.Equal((777L, (byte)201), (ts, level));
        Assert.Equal(pcm, samples.ToArray());
        p.Release();
    }

    [Fact]
    public void Audio_level_of_a_truncated_body_is_zero() => Assert.Equal(0, AudioCodec.PeekLevel(new byte[5]));

    [Fact]
    public void Screen_frame_codec_round_trips_tiles()
    {
        byte[] tileA = [1, 2, 3], tileB = [4, 5, 6, 7];
        var b = ScreenFrameCodec.Begin(99, 2560, 1440, keyFrame: true, tileCount: 2, estimatedBytes: 64);
        ScreenFrameCodec.AddTile(b, 0, 0, 128, 128, tileA);
        ScreenFrameCodec.AddTile(b, 128, 256, 64, 32, tileB);
        var p = b.ToPacket();

        Assert.True(ScreenFrameCodec.IsKeyFrame(p.Body));
        var tiles = ScreenFrameCodec.Parse(p.Body, out long ts, out int w, out int h, out bool key);
        Assert.Equal((99L, 2560, 1440, true), (ts, w, h, key));
        Assert.Equal(2, tiles.Count);
        Assert.Equal((128, 256, 64, 32), (tiles[1].X, tiles[1].Y, tiles[1].Width, tiles[1].Height));
        Assert.Equal(tileA, p.Body.Slice(tiles[0].Offset, tiles[0].Length).ToArray());
        Assert.Equal(tileB, p.Body.Slice(tiles[1].Offset, tiles[1].Length).ToArray());
        p.Release();
    }

    [Fact]
    public void Screen_delta_frame_is_not_a_keyframe()
    {
        var p = ScreenFrameCodec.Begin(1, 100, 100, keyFrame: false, tileCount: 0, estimatedBytes: 0).ToPacket();
        Assert.False(ScreenFrameCodec.IsKeyFrame(p.Body));
        Assert.Empty(ScreenFrameCodec.Parse(p.Body, out _, out _, out _, out bool key));
        Assert.False(key);
        p.Release();
    }

    [Fact]
    public void Screen_tile_longer_than_the_body_is_rejected()
    {
        var b = ScreenFrameCodec.Begin(1, 100, 100, keyFrame: true, tileCount: 1, estimatedBytes: 16);
        b.WriteUInt16(0).WriteUInt16(0).WriteUInt16(10).WriteUInt16(10).WriteInt32(1_000);   // claims 1000 bytes, has 0
        var p = b.ToPacket();
        try { Assert.Throws<InvalidDataException>(() => ScreenFrameCodec.Parse(p.Body, out _, out _, out _, out _)); }
        finally { p.Release(); }
    }
}
