using System.Buffers;
using System.Buffers.Binary;

namespace Parallel.Shared.Protocol;

/// <summary>
/// A complete wire packet (header + body) in an ArrayPool buffer, reference counted so the
/// server can fan the same bytes out to many receivers without copying.
/// The creator owns one reference; every additional holder calls <see cref="AddRef"/> and
/// later <see cref="Release"/>. The buffer returns to the pool when the count reaches zero.
/// </summary>
public sealed class PooledPacket
{
    private byte[]? _buffer;
    private int _refCount = 1;

    public PooledPacket(byte[] buffer, int length)
    {
        _buffer = buffer;
        Length = length;
    }

    public int Length { get; }

    public byte[] Buffer => _buffer ?? throw new ObjectDisposedException(nameof(PooledPacket));

    public PacketType Type => (PacketType)Buffer[4];

    public int SourceId
    {
        get => BinaryPrimitives.ReadInt32LittleEndian(Buffer.AsSpan(5));
        set => BinaryPrimitives.WriteInt32LittleEndian(Buffer.AsSpan(5), value);
    }

    public int BodyLength => Length - ProtocolConstants.HeaderSize;

    public ReadOnlySpan<byte> Body => Buffer.AsSpan(ProtocolConstants.HeaderSize, BodyLength);

    public ReadOnlyMemory<byte> Memory => Buffer.AsMemory(0, Length);

    public PooledPacket AddRef()
    {
        Interlocked.Increment(ref _refCount);
        return this;
    }

    public void Release()
    {
        int remaining = Interlocked.Decrement(ref _refCount);
        if (remaining == 0)
        {
            var buffer = Interlocked.Exchange(ref _buffer, null);
            if (buffer != null) ArrayPool<byte>.Shared.Return(buffer);
        }
        else if (remaining < 0)
        {
            throw new InvalidOperationException("PooledPacket released more times than referenced.");
        }
    }
}
