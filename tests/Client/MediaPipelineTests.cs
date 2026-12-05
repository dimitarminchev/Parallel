using System.Buffers.Binary;
using System.Text;
using SkiaSharp;
using Parallel.Client.Media;
using Parallel.Client.Recording;
using Parallel.Shared.Protocol;
using Parallel.Tests.Infrastructure;

namespace Parallel.Tests;

/// <summary>Remote video decoding (ParticipantMedia), tile drawing (FrameDrawing) and recording (MeetingRecorder).</summary>
public class MediaPipelineTests
{
    private static byte[] Jpeg(int width, int height, SKColor color)
    {
        using var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
        bitmap.Erase(color);
        return JpegCodec.EncodeBgra(bitmap.GetPixels(), width, height, bitmap.RowBytes, 80);
    }

    private static Task WaitForFrameAsync(VideoSource source) =>
        Eventually.TrueAsync(() => source.HasFrame, "a frame is decoded");

    [Fact]
    public async Task Camera_packets_are_decoded_into_the_camera_source()
    {
        using var media = new ParticipantMedia();
        var packet = CameraFrameCodec.Build(1, 32, 24, Jpeg(32, 24, SKColors.Blue));
        media.EnqueueCamera(packet);
        packet.Release();                               // the decoder holds its own reference

        await WaitForFrameAsync(media.Camera);
        var frame = media.Camera.Acquire()!;
        Assert.Equal((32, 24), (frame.Image.Width, frame.Image.Height));
        frame.Release();
    }

    [Fact]
    public async Task A_corrupt_camera_frame_does_not_stop_the_decoder()
    {
        using var media = new ParticipantMedia();
        var bad = CameraFrameCodec.Build(1, 8, 8, [1, 2, 3, 4]);
        media.EnqueueCamera(bad);
        bad.Release();
        await Task.Delay(100);

        var good = CameraFrameCodec.Build(2, 16, 16, Jpeg(16, 16, SKColors.Green));
        media.EnqueueCamera(good);
        good.Release();
        await WaitForFrameAsync(media.Camera);
    }

    [Fact]
    public async Task Screen_packets_are_decoded_and_stop_clears_the_screen()
    {
        using var media = new ParticipantMedia();
        var packet = ScreenFrameCodec.Begin(1, 64, 48, keyFrame: true, tileCount: 0, estimatedBytes: 0).ToPacket();
        media.EnqueueScreen(packet);
        packet.Release();

        await WaitForFrameAsync(media.Screen);
        var frame = media.Screen.Acquire()!;
        Assert.Equal((64, 48), (frame.Image.Width, frame.Image.Height));
        frame.Release();

        media.StopScreen();
        Assert.False(media.Screen.HasFrame);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(4)]
    [InlineData(7)]
    [InlineData(16)]
    public void Grid_places_every_tile_inside_the_bounds_without_overlap(int count)
    {
        var bounds = SKRect.Create(0, 0, 1280, 720);
        var tiles = FrameDrawing.Grid(bounds, count, 8).ToList();

        Assert.Equal(count, tiles.Count);
        foreach (var t in tiles)
        {
            Assert.True(t.Width > 0 && t.Height > 0);
            Assert.True(bounds.Contains(t), $"{t} is outside the bounds");
        }
        for (int i = 0; i < tiles.Count; i++)
            for (int j = i + 1; j < tiles.Count; j++)
                Assert.False(tiles[i].IntersectsWith(tiles[j]), $"tiles {i} and {j} overlap");
    }

    [Fact]
    public void Grid_of_nothing_is_empty() => Assert.Empty(FrameDrawing.Grid(SKRect.Create(0, 0, 100, 100), 0, 4));

    private static SKColor Pixel(Action<SKCanvas> draw, int x, int y)
    {
        using var bitmap = new SKBitmap(200, 120);
        using (var canvas = new SKCanvas(bitmap)) draw(canvas);
        return bitmap.GetPixel(x, y);
    }

    [Fact]
    public void Tile_without_video_draws_the_initials_placeholder()
    {
        var dest = SKRect.Create(0, 0, 200, 120);
        var centre = Pixel(c => FrameDrawing.DrawTile(c, dest, new VideoSource(), "DM", "Dimitar", speaking: false), 100, 45);
        var corner = Pixel(c => FrameDrawing.DrawTile(c, dest, new VideoSource(), "DM", "Dimitar", speaking: false), 190, 5);
        Assert.Equal(FrameDrawing.Accent, centre);              // the avatar circle
        Assert.Equal(FrameDrawing.TileBackground, corner);
    }

    [Fact]
    public void Tile_with_video_fills_it_and_speaking_adds_a_green_border()
    {
        var source = new VideoSource();
        source.Publish(ClientModelTests.Image(40, 24, SKColors.Red));
        var dest = SKRect.Create(0, 0, 200, 120);

        Assert.Equal(SKColors.Red, Pixel(c => FrameDrawing.DrawTile(c, dest, source, "A", "Ada", speaking: false), 100, 30));
        Assert.Equal(FrameDrawing.Speaking, Pixel(c => FrameDrawing.DrawTile(c, dest, source, "A", "Ada", speaking: true), 1, 60));
    }

    [Fact]
    public void Recorder_writes_one_video_frame_per_audio_tick()
    {
        string folder = Path.Combine(Path.GetTempPath(), "parallel-tests", Guid.NewGuid().ToString("N"));
        try
        {
            int renders = 0;
            const int fps = 10;
            string file;
            using (var recorder = new MeetingRecorder(folder, 321, 241, fps, 70, (canvas, w, h) =>
            {
                Interlocked.Increment(ref renders);
                canvas.Clear(SKColors.Orange);
            }))
            {
                recorder.Start();
                var chunk = new short[AudioFormat.SamplesPerFrame];
                for (int sent = 0; sent < AudioFormat.SampleRate; sent += chunk.Length)   // exactly one second
                    recorder.OnAudio(chunk, chunk.Length);

                SpinWait.SpinUntil(() => recorder.Elapsed >= TimeSpan.FromSeconds(1), 5000);
                Assert.Equal(TimeSpan.FromSeconds(1), recorder.Elapsed);
                file = Assert.Single(recorder.Files);
                Assert.StartsWith("Meeting_", Path.GetFileName(file));
                Assert.EndsWith("_part001.avi", file);
            }

            Assert.True(renders > 0, "the layout callback is used");
            var bytes = File.ReadAllBytes(file);
            Assert.Equal("RIFF", Encoding.ASCII.GetString(bytes, 0, 4));
            Assert.Equal("AVI ", Encoding.ASCII.GetString(bytes, 8, 4));
            Assert.Equal(bytes.Length - 8, BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(4)));
            Assert.Equal(fps, BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(48)));   // avih.dwTotalFrames
            Assert.Equal(320, BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(64)));   // avih.dwWidth: made even
            Assert.Equal(240, BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(68)));   // avih.dwHeight
            Assert.Contains("idx1", Encoding.ASCII.GetString(bytes));
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
    }
}
