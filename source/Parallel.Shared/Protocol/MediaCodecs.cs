namespace Parallel.Shared.Protocol;

/// <summary>Camera frame body: int64 timestamp(µs), uint16 width, uint16 height, JPEG bytes.</summary>
public static class CameraFrameCodec
{
    public static PooledPacket Build(long timestampMicros, int width, int height, ReadOnlySpan<byte> jpeg) =>
        new PacketBuilder(PacketType.CameraFrame, 12 + jpeg.Length)
            .WriteInt64(timestampMicros)
            .WriteUInt16((ushort)width)
            .WriteUInt16((ushort)height)
            .WriteBytes(jpeg)
            .ToPacket();

    public static void Parse(ReadOnlySpan<byte> body, out long timestamp, out int width, out int height, out ReadOnlySpan<byte> jpeg)
    {
        var r = new BodyReader(body);
        timestamp = r.ReadInt64();
        width = r.ReadUInt16();
        height = r.ReadUInt16();
        jpeg = r.ReadToEnd();
    }
}

/// <summary>Audio body: int64 timestamp(µs), byte level (0-255), PCM16 mono samples.</summary>
public static class AudioCodec
{
    public const int HeaderSize = 9;

    public static PooledPacket Build(long timestampMicros, byte level, ReadOnlySpan<byte> pcm) =>
        new PacketBuilder(PacketType.Audio, HeaderSize + pcm.Length)
            .WriteInt64(timestampMicros)
            .WriteByte(level)
            .WriteBytes(pcm)
            .ToPacket();

    /// <summary>Cheap level peek used by the server for active-speaker selection.</summary>
    public static byte PeekLevel(ReadOnlySpan<byte> body) => body.Length >= HeaderSize ? body[8] : (byte)0;

    public static void Parse(ReadOnlySpan<byte> body, out long timestamp, out byte level, out ReadOnlySpan<byte> pcm)
    {
        var r = new BodyReader(body);
        timestamp = r.ReadInt64();
        level = r.ReadByte();
        pcm = r.ReadToEnd();
    }
}

/// <summary>
/// Screen frames are sent as dirty tiles: only regions that changed since the last sent frame
/// are JPEG-encoded. A keyframe contains every tile. Body layout:
/// int64 ts, uint16 fullWidth, uint16 fullHeight, byte flags (1 = keyframe), uint16 tileCount,
/// then per tile: uint16 x, uint16 y, uint16 w, uint16 h, int32 length, JPEG bytes.
/// </summary>
public static class ScreenFrameCodec
{
    public const byte KeyFrameFlag = 1;

    public readonly record struct Tile(int X, int Y, int Width, int Height, int Offset, int Length);

    public static PacketBuilder Begin(long timestampMicros, int fullWidth, int fullHeight, bool keyFrame, int tileCount, int estimatedBytes)
    {
        return new PacketBuilder(PacketType.ScreenFrame, 16 + estimatedBytes)
            .WriteInt64(timestampMicros)
            .WriteUInt16((ushort)fullWidth)
            .WriteUInt16((ushort)fullHeight)
            .WriteByte(keyFrame ? KeyFrameFlag : (byte)0)
            .WriteUInt16((ushort)tileCount);
    }

    public static void AddTile(PacketBuilder b, int x, int y, int w, int h, ReadOnlySpan<byte> jpeg)
    {
        b.WriteUInt16((ushort)x).WriteUInt16((ushort)y).WriteUInt16((ushort)w).WriteUInt16((ushort)h)
         .WriteInt32(jpeg.Length).WriteBytes(jpeg);
    }

    public static bool IsKeyFrame(ReadOnlySpan<byte> body) => body.Length > 12 && (body[12] & KeyFrameFlag) != 0;

    /// <summary>Parses the header and returns tile descriptors whose offsets index into <paramref name="body"/>.</summary>
    public static List<Tile> Parse(ReadOnlySpan<byte> body, out long timestamp, out int fullWidth, out int fullHeight, out bool keyFrame)
    {
        var r = new BodyReader(body);
        timestamp = r.ReadInt64();
        fullWidth = r.ReadUInt16();
        fullHeight = r.ReadUInt16();
        keyFrame = (r.ReadByte() & KeyFrameFlag) != 0;
        int count = r.ReadUInt16();
        var tiles = new List<Tile>(count);
        for (int i = 0; i < count; i++)
        {
            int x = r.ReadUInt16(), y = r.ReadUInt16(), w = r.ReadUInt16(), h = r.ReadUInt16();
            int len = r.ReadInt32();
            if (len < 0 || len > r.Remaining) throw new InvalidDataException("Bad screen tile length.");
            tiles.Add(new Tile(x, y, w, h, r.Position, len));
            r.ReadBytes(len);
        }
        return tiles;
    }
}
