using System.Buffers;
using System.Buffers.Binary;
using Parallel.Shared.Protocol;

namespace Parallel.Shared.Networking;

/// <summary>Reads length-prefixed packets from a stream into pooled buffers.</summary>
public static class PacketStream
{
    /// <summary>Returns null when the remote side closed the connection cleanly.</summary>
    public static async ValueTask<PooledPacket?> ReadAsync(Stream stream, CancellationToken ct)
    {
        var header = ArrayPool<byte>.Shared.Rent(ProtocolConstants.HeaderSize);
        try
        {
            if (!await ReadExactlyOrEofAsync(stream, header.AsMemory(0, ProtocolConstants.HeaderSize), ct).ConfigureAwait(false))
                return null;

            int bodyLength = BinaryPrimitives.ReadInt32LittleEndian(header);
            if (bodyLength < 0 || bodyLength > ProtocolConstants.MaxBodySize)
                throw new InvalidDataException($"Invalid packet body length {bodyLength}.");

            int total = ProtocolConstants.HeaderSize + bodyLength;
            var buffer = ArrayPool<byte>.Shared.Rent(total);
            Buffer.BlockCopy(header, 0, buffer, 0, ProtocolConstants.HeaderSize);
            try
            {
                if (bodyLength > 0)
                    await stream.ReadExactlyAsync(buffer.AsMemory(ProtocolConstants.HeaderSize, bodyLength), ct).ConfigureAwait(false);
            }
            catch
            {
                ArrayPool<byte>.Shared.Return(buffer);
                throw;
            }
            return new PooledPacket(buffer, total);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(header);
        }
    }

    private static async ValueTask<bool> ReadExactlyOrEofAsync(Stream stream, Memory<byte> target, CancellationToken ct)
    {
        int read = 0;
        while (read < target.Length)
        {
            int n = await stream.ReadAsync(target[read..], ct).ConfigureAwait(false);
            if (n == 0)
            {
                if (read == 0) return false;
                throw new EndOfStreamException("Connection closed in the middle of a packet header.");
            }
            read += n;
        }
        return true;
    }
}
