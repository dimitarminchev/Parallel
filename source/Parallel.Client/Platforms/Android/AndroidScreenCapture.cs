using Android.Graphics;
using Android.Hardware.Display;
using Android.Media;
using Android.OS;
using Android.Runtime;
using Parallel.Client.Capture;

namespace Parallel.Client.Droid;

/// <summary>
/// Captures the phone screen through MediaProjection into an RGBA ImageReader and converts it to the
/// BGRA layout the shared dirty-tile ScreenEncoder expects. When nothing on screen changes Android
/// sends no new image, so the last frame is returned again (and the encoder sends nothing).
/// </summary>
internal sealed class AndroidScreenCapture : IScreenCapture
{
    private const int MaxLongSide = 2400;   // keeps very high-density screens within a sane encode budget

    private HandlerThread? _thread;
    private ImageReader? _reader;
    private VirtualDisplay? _display;
    private byte[] _buffer = [];
    private int _width, _height;
    private bool _hasFrame;

    public IReadOnlyList<MonitorDescriptor> GetMonitors()
    {
        var info = DeviceDisplay.Current.MainDisplayInfo;
        double w = info.Width, h = info.Height;
        double scale = Math.Min(1.0, MaxLongSide / Math.Max(w, h));
        int width = (int)(w * scale) & ~1, height = (int)(h * scale) & ~1;
        return [new MonitorDescriptor(0, "Phone screen", 0, 0, width, height, true)];
    }

    public void Open(MonitorDescriptor monitor)
    {
        var projection = ScreenProjection.Current
            ?? throw new InvalidOperationException("Screen capture was not allowed.");

        _width = monitor.Width;
        _height = monitor.Height;
        _buffer = GC.AllocateUninitializedArray<byte>(_width * _height * 4, pinned: true);

        _thread = new HandlerThread("ScreenCapture");
        _thread.Start();
        var handler = new Handler(_thread.Looper!);

        _reader = ImageReader.NewInstance(_width, _height, (ImageFormatType)(int)Format.Rgba8888, 2);
        int dpi = (int)(Android.Content.Res.Resources.System?.DisplayMetrics?.DensityDpi ?? Android.Util.DisplayMetricsDensity.Default);
        _display = projection.CreateVirtualDisplay("Parallel screen share", _width, _height, dpi,
            (Android.Views.DisplayFlags)(int)VirtualDisplayFlags.AutoMirror, _reader.Surface, null, handler)
            ?? throw new InvalidOperationException("Could not create the capture display.");
    }

    public unsafe bool CaptureFrame(out IntPtr pixels, out int width, out int height, out int stride)
    {
        if (!ScreenProjection.IsActive) throw new InvalidOperationException("Screen sharing was stopped.");

        pixels = IntPtr.Zero; width = _width; height = _height; stride = _width * 4;
        if (_reader is null) return false;

        var image = _reader.AcquireLatestImage();   // must be Close()d explicitly (Dispose does not close it)
        if (image != null)
        {
            try
            {
                var plane = image.GetPlanes()![0];
                byte* src = (byte*)JNIEnv.GetDirectBufferAddress(plane.Buffer!.Handle);
                int rowStride = plane.RowStride;
                int rows = Math.Min(_height, image.Height), cols = Math.Min(_width, image.Width);
                fixed (byte* dstBytes = _buffer)
                {
                    for (int y = 0; y < rows; y++)
                    {
                        uint* s = (uint*)(src + (long)y * rowStride);
                        uint* d = (uint*)(dstBytes + (long)y * _width * 4);
                        for (int x = 0; x < cols; x++)
                        {
                            uint p = s[x];   // RGBA in memory -> swap R and B for BGRA
                            d[x] = (p & 0xFF00FF00u) | ((p & 0xFFu) << 16) | ((p >> 16) & 0xFFu);
                        }
                    }
                }
                _hasFrame = true;
            }
            finally
            {
                image.Close();
                image.Dispose();
            }
        }

        if (!_hasFrame) return false;
        fixed (byte* p = _buffer) pixels = (IntPtr)p;   // array is pinned, so the address stays valid
        return true;
    }

    public void Dispose()
    {
        _display?.Release();
        _display = null;
        _reader?.Close();
        _reader = null;
        _thread?.QuitSafely();
        _thread = null;
    }
}
