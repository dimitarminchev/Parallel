using Parallel.Client.Capture;

namespace Parallel.Client.Linux.Platform;

/// <summary>
/// Webcams through GStreamer: v4l2src, whatever decoding the camera needs (MJPEG or raw), then
/// conversion and scaling to BGRx at the requested size and frame rate. Frames arrive on a background thread.
/// </summary>
internal sealed class GstCameraCapture : ICameraCapture
{
    private GstFramePipeline? _pipeline;
    private Thread? _thread;
    private volatile bool _running;

    public event Action<string>? Interrupted;

    /// <summary>Video capture devices: /dev/videoN nodes whose index is 0 (the others are metadata nodes).</summary>
    public Task<IReadOnlyList<CaptureDevice>> GetDevicesAsync()
    {
        var devices = new List<CaptureDevice>();
        const string sys = "/sys/class/video4linux";
        if (Directory.Exists(sys))
        {
            foreach (var dir in Directory.GetDirectories(sys, "video*").OrderBy(d => int.TryParse(Path.GetFileName(d)[5..], out int n) ? n : 999))
            {
                if (ReadSys(Path.Combine(dir, "index")) is { } index && index != "0") continue;
                string node = "/dev/" + Path.GetFileName(dir);
                if (!File.Exists(node)) continue;
                devices.Add(new CaptureDevice(node, ReadSys(Path.Combine(dir, "name")) ?? node));
            }
        }
        return Task.FromResult<IReadOnlyList<CaptureDevice>>(devices);
    }

    private static string? ReadSys(string path)
    {
        try { return File.Exists(path) ? File.ReadAllText(path).Trim() : null; }
        catch { return null; }
    }

    public async Task StartAsync(string? deviceId, int width, int height, int fps, RawFrameHandler onFrame)
    {
        await StopAsync();
        var devices = await GetDevicesAsync();
        if (devices.Count == 0) throw new InvalidOperationException("No camera found.");
        string device = devices.FirstOrDefault(d => d.Id == deviceId)?.Id ?? devices[0].Id;

        // decodebin handles MJPEG and raw cameras; videoscale keeps the aspect ratio (adds borders if needed);
        // videorate drops frames above the requested rate. The appsink keeps only the newest frame.
        string description =
            $"v4l2src device={device} ! decodebin ! videoconvert ! videoscale ! videorate drop-only=true " +
            $"! video/x-raw,format=BGRx,width={width},height={height},framerate={fps}/1,pixel-aspect-ratio=1/1 " +
            "! appsink name=sink max-buffers=1 drop=true sync=false";

        var pipeline = new GstFramePipeline(description);
        try
        {
            await Task.Run(() => pipeline.Start(TimeSpan.FromSeconds(5)));
        }
        catch
        {
            pipeline.Dispose();
            throw;
        }

        _pipeline = pipeline;
        _running = true;
        _thread = new Thread(() => Pump(pipeline, onFrame)) { IsBackground = true, Name = "Camera" };
        _thread.Start();
    }

    private void Pump(GstFramePipeline pipeline, RawFrameHandler onFrame)
    {
        int idle = 0;
        while (_running)
        {
            if (pipeline.TryPullFrame(TimeSpan.FromMilliseconds(200), (pixels, w, h, stride) => onFrame(pixels, w, h, stride)))
            {
                idle = 0;
                continue;
            }
            // No frame: either the camera is slow, or it went away (unplugged, taken by another app).
            if (pipeline.PopError() is { } error)
            {
                _running = false;
                Interrupted?.Invoke(error);
                return;
            }
            if (++idle == 50) Interrupted?.Invoke("The camera stopped sending video.");   // 10 s without a frame
        }
    }

    public Task StopAsync()
    {
        _running = false;
        _thread?.Join(TimeSpan.FromSeconds(2));
        _thread = null;
        _pipeline?.Dispose();
        _pipeline = null;
        return Task.CompletedTask;
    }

    public async ValueTask DisposeAsync() => await StopAsync();
}
