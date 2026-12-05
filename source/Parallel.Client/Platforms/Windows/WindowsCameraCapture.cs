using System.Diagnostics;
using System.Runtime.InteropServices.WindowsRuntime;
using Parallel.Client.Capture;
using global::Windows.Devices.Enumeration;
using global::Windows.Graphics.Imaging;
using global::Windows.Media.Capture;
using global::Windows.Media.Capture.Frames;
using global::Windows.Media.MediaProperties;

namespace Parallel.Client.WinUI;

/// <summary>Camera capture through Windows.Media.Capture with a CPU frame reader delivering BGRA8 frames.</summary>
internal sealed class WindowsCameraCapture : ICameraCapture
{
#pragma warning disable CS0067 // Windows reports camera failures by throwing from StartAsync instead.
    public event Action<string>? Interrupted;
#pragma warning restore CS0067

    private MediaCapture? _capture;
    private MediaFrameReader? _reader;
    private RawFrameHandler? _handler;
    private long _minFrameTicks;
    private long _lastFrameTimestamp;
    private int _busy;
    private byte[] _buffer = [];

    public async Task<IReadOnlyList<CaptureDevice>> GetDevicesAsync()
    {
        var devices = await DeviceInformation.FindAllAsync(DeviceClass.VideoCapture);
        return devices.Select(d => new CaptureDevice(d.Id, d.Name)).ToList();
    }

    public async Task StartAsync(string? deviceId, int width, int height, int fps, RawFrameHandler onFrame)
    {
        await StopAsync();
        _handler = onFrame;
        _minFrameTicks = Stopwatch.Frequency / Math.Max(1, fps);

        var settings = new MediaCaptureInitializationSettings
        {
            StreamingCaptureMode = StreamingCaptureMode.Video,
            MemoryPreference = MediaCaptureMemoryPreference.Cpu,
            SharingMode = MediaCaptureSharingMode.ExclusiveControl,
        };
        if (!string.IsNullOrEmpty(deviceId)) settings.VideoDeviceId = deviceId;

        _capture = new MediaCapture();
        try
        {
            await _capture.InitializeAsync(settings);
        }
        catch (UnauthorizedAccessException)
        {
            throw new InvalidOperationException("Camera access is blocked. Enable 'Let desktop apps access your camera' in Windows Settings > Privacy & security > Camera.");
        }

        var source = _capture.FrameSources.Values
            .Where(s => s.Info.SourceKind == MediaFrameSourceKind.Color)
            .OrderByDescending(s => s.Info.MediaStreamType == MediaStreamType.VideoRecord)
            .FirstOrDefault() ?? throw new InvalidOperationException("The selected camera has no color stream.");

        // Pick the supported format closest to the requested size, preferring higher frame rates.
        var format = source.SupportedFormats
            .Where(f => f.VideoFormat != null && f.VideoFormat.Width > 0)
            .OrderBy(f => Math.Abs((int)f.VideoFormat.Width - width) + Math.Abs((int)f.VideoFormat.Height - height))
            .ThenByDescending(f => f.FrameRate.Denominator == 0 ? 0 : (double)f.FrameRate.Numerator / f.FrameRate.Denominator)
            .FirstOrDefault();
        if (format != null) await source.SetFormatAsync(format);

        _reader = await _capture.CreateFrameReaderAsync(source, MediaEncodingSubtypes.Bgra8);
        _reader.AcquisitionMode = MediaFrameReaderAcquisitionMode.Realtime;
        _reader.FrameArrived += OnFrameArrived;
        var status = await _reader.StartAsync();
        if (status != MediaFrameReaderStartStatus.Success)
            throw new InvalidOperationException($"Camera could not start: {status}.");
    }

    private unsafe void OnFrameArrived(MediaFrameReader sender, MediaFrameArrivedEventArgs args)
    {
        long now = Stopwatch.GetTimestamp();
        if (now - Volatile.Read(ref _lastFrameTimestamp) < _minFrameTicks) return;
        if (Interlocked.Exchange(ref _busy, 1) == 1) return;
        try
        {
            using var frame = sender.TryAcquireLatestFrame();
            var source = frame?.VideoMediaFrame?.SoftwareBitmap;
            if (source is null) return;
            Volatile.Write(ref _lastFrameTimestamp, now);

            var bgra = source.BitmapPixelFormat == BitmapPixelFormat.Bgra8
                ? source
                : SoftwareBitmap.Convert(source, BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore);
            try
            {
                int stride;
                using (var locked = bgra.LockBuffer(BitmapBufferAccessMode.Read))
                {
                    stride = locked.GetPlaneDescription(0).Stride;
                }
                int size = stride * bgra.PixelHeight;
                if (_buffer.Length < size) _buffer = new byte[size];
                bgra.CopyToBuffer(_buffer.AsBuffer(0, size));

                fixed (byte* p = _buffer)
                {
                    _handler?.Invoke((IntPtr)p, bgra.PixelWidth, bgra.PixelHeight, stride);
                }
            }
            finally
            {
                if (!ReferenceEquals(bgra, source)) bgra.Dispose();
                source.Dispose();
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Camera frame failed: {ex.Message}");
        }
        finally
        {
            Volatile.Write(ref _busy, 0);
        }
    }

    public async Task StopAsync()
    {
        var reader = _reader;
        var capture = _capture;
        _reader = null;
        _capture = null;
        if (reader != null)
        {
            reader.FrameArrived -= OnFrameArrived;
            try { await reader.StopAsync(); } catch { }
            reader.Dispose();
        }
        capture?.Dispose();
        _handler = null;
    }

    public async ValueTask DisposeAsync() => await StopAsync();
}
