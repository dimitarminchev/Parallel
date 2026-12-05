using System.Buffers.Binary;
using System.Runtime.InteropServices;
using SkiaSharp;
using Parallel.Client.Media;
using Parallel.Client.Recording;
using Parallel.Shared.Protocol;

namespace Parallel.Tests;

public class MediaTests
{
    private const int W = 1000, H = 700;

    private static byte[] MakeScreen(int seed)
    {
        var px = new byte[W * H * 4];
        for (int y = 0; y < H; y++)
        for (int x = 0; x < W; x++)
        {
            int i = (y * W + x) * 4;
            px[i] = (byte)(x / 4 + seed); px[i + 1] = (byte)(y / 3); px[i + 2] = (byte)((x + y) / 8); px[i + 3] = 255;
        }
        return px;
    }

    private static unsafe PooledPacket? Encode(ScreenEncoder encoder, byte[] pixels)
    {
        fixed (byte* p = pixels) return encoder.Encode((IntPtr)p, W, H, W * 4, 0);
    }

    [Fact]
    public void Screen_encoder_sends_keyframe_then_only_dirty_tiles_and_decoder_reconstructs()
    {
        var encoder = new ScreenEncoder { Quality = 90 };
        using var decoder = new ScreenDecoder();
        var screen = MakeScreen(0);

        var key = Encode(encoder, screen)!;
        Assert.True(ScreenFrameCodec.IsKeyFrame(key.Body));
        var keyTiles = ScreenFrameCodec.Parse(key.Body, out _, out int fw, out int fh, out _);
        Assert.Equal((W, H), (fw, fh));
        Assert.Equal(H / ScreenEncoder.TileSize + 1, keyTiles.Count);   // one merged strip per tile row
        using (var image = decoder.Apply(key)) Assert.NotNull(image);

        // Nothing changed -> nothing sent.
        Assert.Null(Encode(encoder, screen));

        // Paint a small white square inside a single tile.
        for (int y = 300; y < 320; y++)
        for (int x = 520; x < 540; x++)
            screen.AsSpan((y * W + x) * 4, 4).Fill(255);
        var delta = Encode(encoder, screen)!;
        Assert.False(ScreenFrameCodec.IsKeyFrame(delta.Body));
        var tile = Assert.Single(ScreenFrameCodec.Parse(delta.Body, out _, out _, out _, out _));
        Assert.Equal((512, 256, 128, 128), (tile.X, tile.Y, tile.Width, tile.Height));
        Assert.True(delta.Length < key.Length / 10);

        using var decoded = decoder.Apply(delta)!;
        using var bitmap = SKBitmap.FromImage(decoded);
        var inside = bitmap.GetPixel(530, 310);
        Assert.True(inside.Red > 230 && inside.Green > 230 && inside.Blue > 230, $"square pixel was {inside}");
        var outside = bitmap.GetPixel(100, 100);
        Assert.InRange(outside.Blue, 25 - 12, 25 + 12);   // x/4 = 25 in the blue channel (BGRA)

        key.Release();
        delta.Release();
    }

    [Fact]
    public void Decoder_ignores_deltas_until_keyframe()
    {
        var encoder = new ScreenEncoder();
        var screen = MakeScreen(0);
        Encode(encoder, screen)!.Release();             // keyframe the decoder never sees
        screen[0] = 1;
        var delta = Encode(encoder, screen)!;
        using var decoder = new ScreenDecoder();
        Assert.Null(decoder.Apply(delta));
        delta.Release();
    }

    [Fact]
    public void Avi_writer_produces_valid_riff_with_index()
    {
        string path = Path.Combine(Path.GetTempPath(), $"vc-test-{Guid.NewGuid():N}.avi");
        try
        {
            var jpeg = JpegFrame(320, 180);
            var audio = new byte[AudioFormat.BytesPerFrame];
            using (var writer = new AviWriter(path, 320, 180, 10, AudioFormat.SampleRate, 1, 16))
            {
                for (int i = 0; i < 10; i++)
                {
                    writer.WriteVideoFrame(jpeg);
                    for (int a = 0; a < 5; a++) writer.WriteAudio(audio);   // 5 x 20 ms = 100 ms per frame at 10 fps
                }
            }

            var bytes = File.ReadAllBytes(path);
            Assert.Equal("RIFF", Ascii(bytes, 0));
            Assert.Equal(bytes.Length - 8, (int)U32(bytes, 4));
            Assert.Equal("AVI ", Ascii(bytes, 8));

            int avih = IndexOf(bytes, "avih");
            Assert.Equal(10u, U32(bytes, avih + 8 + 16));           // dwTotalFrames
            Assert.Equal(2u, U32(bytes, avih + 8 + 24));            // dwStreams

            int strhAudio = IndexOf(bytes, "auds") - 8;
            Assert.Equal((uint)(50 * AudioFormat.SamplesPerFrame), U32(bytes, strhAudio + 8 + 32));   // dwLength in samples

            int movi = IndexOf(bytes, "movi");
            int idx1 = IndexOf(bytes, "idx1");
            Assert.Equal((uint)(idx1 - movi), U32(bytes, movi - 4));   // LIST size covers 'movi' + chunks
            int entries = (int)U32(bytes, idx1 + 4) / 16;
            Assert.Equal(60, entries);
            for (int e = 0; e < entries; e++)
            {
                int entry = idx1 + 8 + e * 16;
                string id = Ascii(bytes, entry);
                uint offset = U32(bytes, entry + 8), size = U32(bytes, entry + 12);
                Assert.Equal(id, Ascii(bytes, movi + (int)offset));
                Assert.Equal(size, U32(bytes, movi + (int)offset + 4));
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static unsafe byte[] JpegFrame(int w, int h)
    {
        var px = new byte[w * h * 4];
        new Random(1).NextBytes(px);
        fixed (byte* p = px) return JpegCodec.EncodeBgra((IntPtr)p, w, h, w * 4, 70);
    }

    private static string Ascii(byte[] b, int at) => System.Text.Encoding.ASCII.GetString(b, at, 4);
    private static uint U32(byte[] b, int at) => BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(at));
    private static int IndexOf(byte[] b, string fourCC) => b.AsSpan().IndexOf(System.Text.Encoding.ASCII.GetBytes(fourCC));
}
