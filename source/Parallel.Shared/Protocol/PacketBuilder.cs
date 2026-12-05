using System.Buffers;
using System.Buffers.Binary;
using System.Text;

namespace Parallel.Shared.Protocol;

/// <summary>
/// Little-endian writer that builds a complete packet (header + body) into a pooled buffer.
/// Call <see cref="ToPacket"/> once; the writer must not be used afterwards.
/// </summary>
public sealed class PacketBuilder
{
    private byte[] _buffer;
    private int _position;
    private readonly PacketType _type;

    public PacketBuilder(PacketType type, int initialBodyCapacity = 256)
    {
        _type = type;
        _buffer = ArrayPool<byte>.Shared.Rent(ProtocolConstants.HeaderSize + initialBodyCapacity);
        _position = ProtocolConstants.HeaderSize;
    }

    public int BodyLength => _position - ProtocolConstants.HeaderSize;

    private void Ensure(int extra)
    {
        int needed = _position + extra;
        if (needed <= _buffer.Length) return;
        var bigger = ArrayPool<byte>.Shared.Rent(Math.Max(needed, _buffer.Length * 2));
        Buffer.BlockCopy(_buffer, 0, bigger, 0, _position);
        ArrayPool<byte>.Shared.Return(_buffer);
        _buffer = bigger;
    }

    public PacketBuilder WriteByte(byte value) { Ensure(1); _buffer[_position++] = value; return this; }

    public PacketBuilder WriteUInt16(ushort value)
    {
        Ensure(2); BinaryPrimitives.WriteUInt16LittleEndian(_buffer.AsSpan(_position), value); _position += 2; return this;
    }

    public PacketBuilder WriteInt32(int value)
    {
        Ensure(4); BinaryPrimitives.WriteInt32LittleEndian(_buffer.AsSpan(_position), value); _position += 4; return this;
    }

    public PacketBuilder WriteInt64(long value)
    {
        Ensure(8); BinaryPrimitives.WriteInt64LittleEndian(_buffer.AsSpan(_position), value); _position += 8; return this;
    }

    public PacketBuilder WriteBytes(ReadOnlySpan<byte> data)
    {
        Ensure(data.Length); data.CopyTo(_buffer.AsSpan(_position)); _position += data.Length; return this;
    }

    /// <summary>uint16 byte length + UTF-8 bytes (truncated to 65535 bytes).</summary>
    public PacketBuilder WriteString(string value)
    {
        int max = Encoding.UTF8.GetMaxByteCount(value.Length);
        Ensure(2 + max);
        int len = Encoding.UTF8.GetBytes(value, _buffer.AsSpan(_position + 2));
        if (len > ushort.MaxValue) len = ushort.MaxValue;
        BinaryPrimitives.WriteUInt16LittleEndian(_buffer.AsSpan(_position), (ushort)len);
        _position += 2 + len;
        return this;
    }

    /// <summary>Reserve space to be filled later (e.g. a length prefix). Returns the offset.</summary>
    public int Reserve(int count) { Ensure(count); int at = _position; _position += count; return at; }

    public void PatchInt32(int offset, int value) => BinaryPrimitives.WriteInt32LittleEndian(_buffer.AsSpan(offset), value);
    public void PatchUInt16(int offset, ushort value) => BinaryPrimitives.WriteUInt16LittleEndian(_buffer.AsSpan(offset), value);

    public PooledPacket ToPacket(int sourceId = 0)
    {
        int bodyLength = BodyLength;
        BinaryPrimitives.WriteInt32LittleEndian(_buffer, bodyLength);
        _buffer[4] = (byte)_type;
        BinaryPrimitives.WriteInt32LittleEndian(_buffer.AsSpan(5), sourceId);
        var packet = new PooledPacket(_buffer, _position);
        _buffer = Array.Empty<byte>();
        return packet;
    }
}

/// <summary>Little-endian reader over a packet body.</summary>
public ref struct BodyReader
{
    private readonly ReadOnlySpan<byte> _data;
    private int _position;

    public BodyReader(ReadOnlySpan<byte> data) { _data = data; _position = 0; }

    public int Remaining => _data.Length - _position;
    public int Position => _position;

    public byte ReadByte() => _data[_position++];

    public ushort ReadUInt16() { var v = BinaryPrimitives.ReadUInt16LittleEndian(_data[_position..]); _position += 2; return v; }
    public int ReadInt32() { var v = BinaryPrimitives.ReadInt32LittleEndian(_data[_position..]); _position += 4; return v; }
    public long ReadInt64() { var v = BinaryPrimitives.ReadInt64LittleEndian(_data[_position..]); _position += 8; return v; }

    public ReadOnlySpan<byte> ReadBytes(int count) { var s = _data.Slice(_position, count); _position += count; return s; }
    public ReadOnlySpan<byte> ReadToEnd() { var s = _data[_position..]; _position = _data.Length; return s; }

    public string ReadString()
    {
        int len = ReadUInt16();
        var s = Encoding.UTF8.GetString(_data.Slice(_position, len));
        _position += len;
        return s;
    }
}
