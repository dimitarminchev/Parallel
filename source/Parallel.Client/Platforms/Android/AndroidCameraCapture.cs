using System.Diagnostics;
using Android.Content;
using Android.Graphics;
using Android.Hardware.Camera2;
using Android.Hardware.Camera2.Params;
using Android.Media;
using Android.OS;
using Android.Runtime;
using Android.Views;
using Parallel.Client.Capture;

namespace Parallel.Client.Droid;

/// <summary>
/// Camera2 capture into a YUV_420_888 ImageReader. Each frame is converted to BGRA and rotated
/// upright (sensor orientation + how the phone is held) in a single pass, then handed to the
/// shared encoder exactly like the Windows camera frames.
/// </summary>
internal sealed class AndroidCameraCapture : ICameraCapture
{
    private readonly CameraManager _manager =
        (CameraManager)Android.App.Application.Context.GetSystemService(Context.CameraService)!;

    private HandlerThread? _thread;
    private Handler? _handler;
    private CameraDevice? _device;
    private CameraCaptureSession? _session;
    private ImageReader? _reader;
    private RawFrameHandler? _onFrame;
    private int _sensorOrientation;
    private bool _frontFacing;
    private long _minFrameTicks;
    private long _lastFrame;
    private uint[] _bgra = [];
    private volatile int _deviceRotation;   // degrees, kept current from the UI thread

    public event Action<string>? Interrupted;

    public Task<IReadOnlyList<CaptureDevice>> GetDevicesAsync()
    {
        var list = new List<CaptureDevice>();
        int external = 0;
        foreach (var id in _manager.GetCameraIdList())
        {
            var facing = Facing(_manager.GetCameraCharacteristics(id));
            string name = facing switch
            {
                LensFacing.Front => "Front camera",
                LensFacing.Back => "Back camera",
                _ => $"External camera {++external}",
            };
            list.Add(new CaptureDevice(id, name));
        }
        // Front camera first: the natural default for a video call.
        IReadOnlyList<CaptureDevice> ordered = list.OrderBy(d => d.Name.StartsWith("Front") ? 0 : 1).ToList();
        return Task.FromResult(ordered);
    }

    private static LensFacing Facing(CameraCharacteristics c) =>
        c.Get(CameraCharacteristics.LensFacing) is Java.Lang.Integer i ? (LensFacing)i.IntValue() : LensFacing.External;

    public async Task StartAsync(string? deviceId, int width, int height, int fps, RawFrameHandler onFrame)
    {
        await StopAsync();
        _onFrame = onFrame;
        UpdateDeviceRotation(DeviceDisplay.Current.MainDisplayInfo);
        DeviceDisplay.Current.MainDisplayInfoChanged += OnDisplayChanged;
        _minFrameTicks = Stopwatch.Frequency / Math.Max(1, fps);

        var ids = _manager.GetCameraIdList();
        if (ids.Length == 0) throw new InvalidOperationException("This device has no camera.");
        string id = deviceId != null && ids.Contains(deviceId)
            ? deviceId
            : ids.FirstOrDefault(i => Facing(_manager.GetCameraCharacteristics(i)) == LensFacing.Front) ?? ids[0];

        var characteristics = _manager.GetCameraCharacteristics(id);
        _frontFacing = Facing(characteristics) == LensFacing.Front;
        _sensorOrientation = characteristics.Get(CameraCharacteristics.SensorOrientation) is Java.Lang.Integer o ? o.IntValue() : 0;

        // Choose the YUV output size closest to the requested (landscape) size.
        var map = (StreamConfigurationMap)characteristics.Get(CameraCharacteristics.ScalerStreamConfigurationMap)!;
        var sizes = map.GetOutputSizes((int)ImageFormatType.Yuv420888) ?? [];
        var size = sizes
            .OrderBy(s => Math.Abs(s.Width - width) + Math.Abs(s.Height - height))
            .FirstOrDefault() ?? throw new InvalidOperationException("The camera has no usable video format.");

        _thread = new HandlerThread("Camera");
        _thread.Start();
        _handler = new Handler(_thread.Looper!);

        _reader = ImageReader.NewInstance(size.Width, size.Height, ImageFormatType.Yuv420888, 3);
        _reader.SetOnImageAvailableListener(new ImageListener(this), _handler);

        var opened = new TaskCompletionSource<CameraDevice>(TaskCreationOptions.RunContinuationsAsynchronously);
        _manager.OpenCamera(id, new DeviceCallback(opened, reason => Interrupted?.Invoke(reason)), _handler);
        _device = await opened.Task;

        var configured = new TaskCompletionSource<CameraCaptureSession>(TaskCreationOptions.RunContinuationsAsynchronously);
#pragma warning disable CA1422 // List<Surface> overload: deprecated on API 30+ but works on every version we support (26+).
        _device.CreateCaptureSession(new List<Surface> { _reader.Surface! }, new SessionCallback(configured), _handler);
#pragma warning restore CA1422
        _session = await configured.Task;

        var request = _device.CreateCaptureRequest(CameraTemplate.Record);
        request.AddTarget(_reader.Surface!);
        _session.SetRepeatingRequest(request.Build(), null, _handler);
    }

    private unsafe void OnImageAvailable(ImageReader reader)
    {
        // Note: Dispose() on a bound Java object does NOT call Image.close(); without Close() the reader
        // runs out of buffers after maxImages frames.
        var image = reader.AcquireLatestImage();
        if (image is null) return;

        try
        {
            long now = Stopwatch.GetTimestamp();
            if (now - _lastFrame < _minFrameTicks) return;
            _lastFrame = now;

            var planes = image.GetPlanes()!;
            int w = image.Width, h = image.Height;
            int rotation = FrameRotation();
            int outW = rotation is 90 or 270 ? h : w;
            int outH = rotation is 90 or 270 ? w : h;
            if (_bgra.Length < w * h) _bgra = new uint[w * h];

            byte* y = (byte*)JNIEnv.GetDirectBufferAddress(planes[0].Buffer!.Handle);
            byte* u = (byte*)JNIEnv.GetDirectBufferAddress(planes[1].Buffer!.Handle);
            byte* v = (byte*)JNIEnv.GetDirectBufferAddress(planes[2].Buffer!.Handle);
            int yRow = planes[0].RowStride, yPix = planes[0].PixelStride;
            int uvRow = planes[1].RowStride, uvPix = planes[1].PixelStride;

            fixed (uint* dst = _bgra)
            {
                YuvToRotatedBgra(y, u, v, yRow, yPix, uvRow, uvPix, w, h, rotation, dst, outW);
                _onFrame?.Invoke((IntPtr)dst, outW, outH, outW * 4);
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Camera frame failed: {ex.Message}");
        }
        finally
        {
            image.Close();
            image.Dispose();
        }
    }

    /// <summary>Degrees to rotate the sensor image clockwise so it appears upright.</summary>
    private void OnDisplayChanged(object? sender, DisplayInfoChangedEventArgs e) => UpdateDeviceRotation(e.DisplayInfo);

    private void UpdateDeviceRotation(DisplayInfo info) => _deviceRotation = info.Rotation switch
    {
        DisplayRotation.Rotation90 => 90,
        DisplayRotation.Rotation180 => 180,
        DisplayRotation.Rotation270 => 270,
        _ => 0,
    };

    private int FrameRotation()
    {
        int device = _deviceRotation;
        return _frontFacing
            ? (_sensorOrientation + device) % 360
            : (_sensorOrientation - device + 360) % 360;
    }

    /// <summary>BT.601 (limited range) YUV 4:2:0 to BGRA, rotating clockwise by 0/90/180/270 while writing.</summary>
    private static unsafe void YuvToRotatedBgra(byte* yp, byte* up, byte* vp, int yRow, int yPix, int uvRow, int uvPix,
        int w, int h, int rotation, uint* dst, int outW)
    {
        for (int row = 0; row < h; row++)
        {
            byte* yLine = yp + row * yRow;
            byte* uLine = up + (row >> 1) * uvRow;
            byte* vLine = vp + (row >> 1) * uvRow;
            for (int col = 0; col < w; col++)
            {
                int c = yLine[col * yPix] - 16;
                int d = uLine[(col >> 1) * uvPix] - 128;
                int e = vLine[(col >> 1) * uvPix] - 128;
                int r = (298 * c + 409 * e + 128) >> 8;
                int g = (298 * c - 100 * d - 208 * e + 128) >> 8;
                int b = (298 * c + 516 * d + 128) >> 8;
                r = r < 0 ? 0 : r > 255 ? 255 : r;
                g = g < 0 ? 0 : g > 255 ? 255 : g;
                b = b < 0 ? 0 : b > 255 ? 255 : b;
                uint pixel = 0xFF000000u | (uint)(r << 16) | (uint)(g << 8) | (uint)b;   // B,G,R,A in memory

                int dx, dy;
                switch (rotation)
                {
                    case 90: dx = h - 1 - row; dy = col; break;
                    case 180: dx = w - 1 - col; dy = h - 1 - row; break;
                    case 270: dx = row; dy = w - 1 - col; break;
                    default: dx = col; dy = row; break;
                }
                dst[dy * outW + dx] = pixel;
            }
        }
    }

    public async Task StopAsync()
    {
        DeviceDisplay.Current.MainDisplayInfoChanged -= OnDisplayChanged;
        var session = _session; var device = _device; var reader = _reader;
        var thread = _thread; var handler = _handler;
        _session = null; _device = null; _reader = null; _thread = null; _handler = null;
        _onFrame = null;

        void Release()
        {
            reader?.SetOnImageAvailableListener(null, null);
            try { session?.StopRepeating(); } catch { }
            try { session?.Close(); } catch { }
            try { device?.Close(); } catch { }
            reader?.Close();   // frees the frame buffers: must never run while a frame is being converted
        }

        if (handler != null)
        {
            // Frames are converted on the camera thread, so tear down on that same thread:
            // the cleanup then runs strictly between frames, never while a buffer is being read.
            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            if (handler.Post(() => { try { Release(); } finally { done.TrySetResult(); } }))
            {
                try { await done.Task.WaitAsync(TimeSpan.FromSeconds(2)); } catch (TimeoutException) { }
            }
            else
            {
                Release();   // looper already gone: nothing can be converting
            }
        }
        else
        {
            Release();
        }
        thread?.QuitSafely();
    }

    public async ValueTask DisposeAsync() => await StopAsync();

    private sealed class ImageListener(AndroidCameraCapture owner) : Java.Lang.Object, ImageReader.IOnImageAvailableListener
    {
        public void OnImageAvailable(ImageReader? reader)
        {
            if (reader != null) owner.OnImageAvailable(reader);
        }
    }

    private sealed class DeviceCallback(TaskCompletionSource<CameraDevice> opened, Action<string> interrupted) : CameraDevice.StateCallback
    {
        public override void OnOpened(CameraDevice camera) => opened.TrySetResult(camera);

        public override void OnDisconnected(CameraDevice camera)
        {
            camera.Close();
            const string reason = "The camera was taken by the system or another app.";
            if (!opened.TrySetException(new InvalidOperationException(reason))) interrupted(reason);
        }

        public override void OnError(CameraDevice camera, [GeneratedEnum] CameraError error)
        {
            camera.Close();
            string reason = $"The camera stopped ({error}).";
            if (!opened.TrySetException(new InvalidOperationException(reason))) interrupted(reason);
        }
    }

    private sealed class SessionCallback(TaskCompletionSource<CameraCaptureSession> configured) : CameraCaptureSession.StateCallback
    {
        public override void OnConfigured(CameraCaptureSession session) => configured.TrySetResult(session);

        public override void OnConfigureFailed(CameraCaptureSession session) =>
            configured.TrySetException(new InvalidOperationException("The camera rejected the capture configuration."));
    }
}
