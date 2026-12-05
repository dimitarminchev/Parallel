using SkiaSharp;
using Parallel.Shared.Protocol;

namespace Parallel.Client.Media;

/// <summary>Receiver side of <see cref="ScreenEncoder"/>: keeps a full-size canvas and paints incoming tiles into it.</summary>
public sealed class ScreenDecoder : IDisposable
{
    private SKBitmap? _canvas;
    private bool _hasKeyFrame;

    /// <summary>Returns a snapshot of the updated screen, or null if the frame could not be applied yet (waiting for a keyframe).</summary>
    public SKImage? Apply(PooledPacket packet)
    {
        var tiles = ScreenFrameCodec.Parse(packet.Body, out _, out int width, out int height, out bool keyFrame);

        if (_canvas is null || _canvas.Width != width || _canvas.Height != height)
        {
            if (!keyFrame) return null;
            _canvas?.Dispose();
            _canvas = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
            _hasKeyFrame = false;
        }
        if (keyFrame) _hasKeyFrame = true;
        if (!_hasKeyFrame) return null;

        IntPtr basePtr = _canvas.GetPixels();
        int rowBytes = _canvas.RowBytes;
        byte[] buffer = packet.Buffer;

        System.Threading.Tasks.Parallel.ForEach(tiles, tile =>
        {
            if (tile.X + tile.Width > width || tile.Y + tile.Height > height || tile.Width == 0 || tile.Height == 0) return;
            var jpeg = new ReadOnlySpan<byte>(buffer, ProtocolConstants.HeaderSize + tile.Offset, tile.Length);
            using var data = SKData.CreateCopy(jpeg);
            using var codec = SKCodec.Create(data);
            if (codec is null) return;
            var info = new SKImageInfo(tile.Width, tile.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
            codec.GetPixels(info, basePtr + tile.Y * rowBytes + tile.X * 4, rowBytes, SKCodecOptions.Default);
        });

        return SKImage.FromPixelCopy(_canvas.Info, basePtr, rowBytes);
    }

    public void Reset()
    {
        _hasKeyFrame = false;
    }

    public void Dispose()
    {
        _canvas?.Dispose();
        _canvas = null;
    }
}
