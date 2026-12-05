using Parallel.Client.Capture;
using static Parallel.Client.WinUI.NativeMethods;

namespace Parallel.Client.WinUI;

/// <summary>
/// Captures a monitor at native resolution with GDI BitBlt into a top-down 32-bit DIB section,
/// then draws the mouse cursor on top. Coordinates are physical pixels (the app is PerMonitorV2 DPI aware).
/// </summary>
internal sealed class GdiScreenCapture : IScreenCapture
{
    private IntPtr _screenDc, _memDc, _dib, _oldObject, _bits;
    private MonitorDescriptor? _monitor;
    private bool _timerResolutionRaised;

    public IReadOnlyList<MonitorDescriptor> GetMonitors()
    {
        var monitors = new List<MonitorDescriptor>();
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr hMonitor, IntPtr _, ref RECT _, IntPtr _) =>
        {
            var info = new MONITORINFOEX { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<MONITORINFOEX>() };
            if (GetMonitorInfo(hMonitor, ref info))
            {
                var r = info.rcMonitor;
                monitors.Add(new MonitorDescriptor(monitors.Count, info.szDevice.Replace(@"\\.\", ""),
                    r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top, (info.dwFlags & MONITORINFOF_PRIMARY) != 0));
            }
            return true;
        }, IntPtr.Zero);
        return monitors;
    }

    public void Open(MonitorDescriptor monitor)
    {
        ReleaseResources();
        _monitor = monitor;

        _screenDc = GetDC(IntPtr.Zero);
        _memDc = CreateCompatibleDC(_screenDc);
        var header = new BITMAPINFOHEADER
        {
            biSize = System.Runtime.InteropServices.Marshal.SizeOf<BITMAPINFOHEADER>(),
            biWidth = monitor.Width,
            biHeight = -monitor.Height,   // negative = top-down rows
            biPlanes = 1,
            biBitCount = 32,
            biCompression = 0,            // BI_RGB
        };
        _dib = CreateDIBSection(_memDc, ref header, DIB_RGB_COLORS, out _bits, IntPtr.Zero, 0);
        if (_dib == IntPtr.Zero) throw new InvalidOperationException("CreateDIBSection failed.");
        _oldObject = SelectObject(_memDc, _dib);

        // 1 ms timer resolution so frame pacing can reach 60 fps.
        if (!_timerResolutionRaised) { timeBeginPeriod(1); _timerResolutionRaised = true; }
    }

    public bool CaptureFrame(out IntPtr pixels, out int width, out int height, out int stride)
    {
        pixels = IntPtr.Zero; width = height = stride = 0;
        if (_monitor is null || _bits == IntPtr.Zero) return false;

        var m = _monitor;
        if (!BitBlt(_memDc, 0, 0, m.Width, m.Height, _screenDc, m.Left, m.Top, SRCCOPY)) return false;
        DrawCursor(m);
        GdiFlush();

        pixels = _bits;
        width = m.Width;
        height = m.Height;
        stride = m.Width * 4;
        return true;
    }

    private void DrawCursor(MonitorDescriptor m)
    {
        var ci = new CURSORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<CURSORINFO>() };
        if (!GetCursorInfo(ref ci) || (ci.flags & CURSOR_SHOWING) == 0 || ci.hCursor == IntPtr.Zero) return;

        int hotX = 0, hotY = 0;
        if (GetIconInfo(ci.hCursor, out var icon))
        {
            hotX = icon.xHotspot;
            hotY = icon.yHotspot;
            if (icon.hbmMask != IntPtr.Zero) DeleteObject(icon.hbmMask);
            if (icon.hbmColor != IntPtr.Zero) DeleteObject(icon.hbmColor);
        }
        DrawIconEx(_memDc, ci.ptScreenPos.X - m.Left - hotX, ci.ptScreenPos.Y - m.Top - hotY, ci.hCursor, 0, 0, 0, IntPtr.Zero, DI_NORMAL);
    }

    private void ReleaseResources()
    {
        if (_memDc != IntPtr.Zero)
        {
            if (_oldObject != IntPtr.Zero) SelectObject(_memDc, _oldObject);
            DeleteDC(_memDc);
        }
        if (_dib != IntPtr.Zero) DeleteObject(_dib);
        if (_screenDc != IntPtr.Zero) ReleaseDC(IntPtr.Zero, _screenDc);
        _memDc = _dib = _oldObject = _screenDc = _bits = IntPtr.Zero;
    }

    public void Dispose()
    {
        ReleaseResources();
        if (_timerResolutionRaised) { timeEndPeriod(1); _timerResolutionRaised = false; }
    }
}
