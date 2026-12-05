using System.Runtime.InteropServices;
using Parallel.Shared.Protocol;

namespace Parallel.Client.Media;

/// <summary>
/// Turns full-resolution screen captures into compact <see cref="PacketType.ScreenFrame"/> packets.
/// The screen is split into 128x128 tiles; only tiles whose pixels changed since the last
/// encoded frame are sent (adjacent dirty tiles in a row are merged into one strip and
/// JPEG-encoded in parallel). Static screens therefore cost almost nothing, which is what
/// allows native resolution (1440p/4K) at high frame rates.
/// </summary>
public sealed unsafe class ScreenEncoder
{
    public const int TileSize = 128;

    private byte[] _previous = [];
    private int _width, _height;
    private int _keyFrameRequested = 1;

    public int Quality { get; set; } = 80;

    /// <summary>Next frame will contain every tile (new viewer, dropped packet, or start of sharing).</summary>
    public void RequestKeyFrame() => Volatile.Write(ref _keyFrameRequested, 1);

    /// <summary>
    /// Diffs and encodes one captured BGRA frame. Returns null when nothing changed.
    /// The caller owns the returned packet.
    /// </summary>
    public PooledPacket? Encode(IntPtr pixels, int width, int height, int stride, long timestampMicros)
    {
        bool keyFrame = Interlocked.Exchange(ref _keyFrameRequested, 0) == 1;
        int prevStride = width * 4;
        if (width != _width || height != _height)
        {
            _previous = GC.AllocateUninitializedArray<byte>(prevStride * height, pinned: true);
            _width = width;
            _height = height;
            keyFrame = true;
        }

        byte* src = (byte*)pixels;
        byte* prev = (byte*)Marshal.UnsafeAddrOfPinnedArrayElement(_previous, 0);
        int cols = (width + TileSize - 1) / TileSize;
        int rows = (height + TileSize - 1) / TileSize;
        var dirty = new bool[rows * cols];

        System.Threading.Tasks.Parallel.For(0, rows, row =>
        {
            int y0 = row * TileSize;
            int th = Math.Min(TileSize, height - y0);
            for (int col = 0; col < cols; col++)
            {
                int x0 = col * TileSize;
                int rowBytes = Math.Min(TileSize, width - x0) * 4;
                bool changed = keyFrame;
                for (int r = 0; r < th && !changed; r++)
                {
                    var a = new ReadOnlySpan<byte>(src + (long)(y0 + r) * stride + x0 * 4, rowBytes);
                    var b = new ReadOnlySpan<byte>(prev + (long)(y0 + r) * prevStride + x0 * 4, rowBytes);
                    changed = !a.SequenceEqual(b);
                }
                if (!changed) continue;

                for (int r = 0; r < th; r++)
                {
                    Buffer.MemoryCopy(src + (long)(y0 + r) * stride + x0 * 4, prev + (long)(y0 + r) * prevStride + x0 * 4, rowBytes, rowBytes);
                }
                dirty[row * cols + col] = true;
            }
        });

        // Merge horizontal runs of dirty tiles: fewer JPEG headers, better compression.
        var rects = new List<(int X, int Y, int W, int H)>();
        for (int row = 0; row < rows; row++)
        {
            int col = 0;
            while (col < cols)
            {
                if (!dirty[row * cols + col]) { col++; continue; }
                int start = col;
                while (col < cols && dirty[row * cols + col]) col++;
                int x = start * TileSize, y = row * TileSize;
                rects.Add((x, y, Math.Min(col * TileSize, width) - x, Math.Min(TileSize, height - y)));
            }
        }
        if (rects.Count == 0) return null;

        var encoded = new byte[rects.Count][];
        int quality = Quality;
        IntPtr prevPtr = (IntPtr)prev;
        System.Threading.Tasks.Parallel.For(0, rects.Count, i =>
        {
            var r = rects[i];
            encoded[i] = JpegCodec.EncodeBgra(prevPtr + r.Y * prevStride + r.X * 4, r.W, r.H, prevStride, quality);
        });

        int total = encoded.Sum(e => e.Length + 12);
        var builder = ScreenFrameCodec.Begin(timestampMicros, width, height, keyFrame, rects.Count, total);
        for (int i = 0; i < rects.Count; i++)
        {
            var r = rects[i];
            ScreenFrameCodec.AddTile(builder, r.X, r.Y, r.W, r.H, encoded[i]);
        }
        return builder.ToPacket();
    }
}
