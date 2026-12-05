using SkiaSharp;

namespace Parallel.Client.Media;

public static class JpegCodec
{
    public static SKJpegEncoderOptions Options(int quality) =>
        new(Math.Clamp(quality, 1, 100), SKJpegEncoderDownsample.Downsample420, SKJpegEncoderAlphaOption.Ignore);

    /// <summary>Encodes a BGRA region (may be a sub-rectangle of a larger buffer, described by stride).</summary>
    public static byte[] EncodeBgra(IntPtr pixels, int width, int height, int stride, int quality)
    {
        var info = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using var pixmap = new SKPixmap(info, pixels, stride);
        using var data = pixmap.Encode(Options(quality)) ?? throw new InvalidOperationException("JPEG encoding failed.");
        return data.ToArray();
    }

    /// <summary>Decodes a JPEG into a new raster image.</summary>
    public static SKImage? Decode(ReadOnlySpan<byte> jpeg)
    {
        using var bitmap = SKBitmap.Decode(jpeg);
        if (bitmap is null) return null;
        bitmap.SetImmutable();
        return SKImage.FromBitmap(bitmap);
    }
}
