using System.Runtime.InteropServices;
using Parallel.Client.Capture;

namespace Parallel.Client.Linux.Platform;

/// <summary>
/// Screen capture on an X11 session: XRandR lists the monitors, MIT-SHM copies a monitor's pixels into
/// shared memory (plain XGetImage if SHM is unavailable), and XFixes supplies the cursor, which is drawn
/// on top. 24/32-bit TrueColor screens on little-endian machines are BGRx, the format the encoder takes.
/// </summary>
internal sealed unsafe class X11ScreenCapture : IScreenCapture
{
    private IntPtr _display;
    private IntPtr _root;
    private MonitorDescriptor? _monitor;

    private IntPtr _shmImage;           // XImage* backed by shared memory
    private X11.ShmSegmentInfo _shm;
    private IntPtr _fallbackImage;      // XImage* from XGetImage (freed on the next capture)
    private bool _haveFixes;

    public X11ScreenCapture()
    {
        _display = X11.XOpenDisplay(null);
        if (_display == IntPtr.Zero) throw new InvalidOperationException("Cannot open the X display (is DISPLAY set?).");
        _root = X11.XDefaultRootWindow(_display);
    }

    public IReadOnlyList<MonitorDescriptor> GetMonitors()
    {
        var list = new List<MonitorDescriptor>();
        try
        {
            var monitors = X11.XRRGetMonitors(_display, _root, true, out int count);
            if (monitors != IntPtr.Zero)
            {
                var items = (X11.XRRMonitorInfo*)monitors;
                for (int i = 0; i < count; i++)
                {
                    var m = items[i];
                    string name = $"Monitor {i + 1}";
                    if (m.Name != 0 && X11.XGetAtomName(_display, m.Name) is var atomName && atomName != IntPtr.Zero)
                    {
                        name = Marshal.PtrToStringUTF8(atomName) ?? name;
                        X11.XFree(atomName);
                    }
                    list.Add(new MonitorDescriptor(i, name, m.X, m.Y, m.Width, m.Height, m.Primary != 0));
                }
                X11.XRRFreeMonitors(monitors);
            }
        }
        catch (DllNotFoundException)
        {
            // libXrandr missing: fall through to the whole screen.
        }
        catch (EntryPointNotFoundException)
        {
        }

        if (list.Count == 0)
        {
            int screen = X11.XDefaultScreen(_display);
            list.Add(new MonitorDescriptor(0, "Screen", 0, 0, X11.XDisplayWidth(_display, screen), X11.XDisplayHeight(_display, screen), true));
        }
        // Primary first, so a single-choice share picks it.
        return list.OrderByDescending(m => m.IsPrimary).Select((m, i) => m with { Index = i }).ToList();
    }

    public void Open(MonitorDescriptor monitor)
    {
        ReleaseImages();
        _monitor = monitor;
        _haveFixes = TryQueryFixes();
        if (!TryCreateShmImage(monitor.Width, monitor.Height)) _shmImage = IntPtr.Zero;
    }

    private bool TryQueryFixes()
    {
        try { return X11.XFixesQueryExtension(_display, out _, out _); }
        catch (DllNotFoundException) { return false; }
    }

    private bool TryCreateShmImage(int width, int height)
    {
        try
        {
            if (!X11.XShmQueryExtension(_display)) return false;
            int screen = X11.XDefaultScreen(_display);
            var visual = X11.XDefaultVisual(_display, screen);
            uint depth = (uint)X11.XDefaultDepth(_display, screen);
            fixed (X11.ShmSegmentInfo* shm = &_shm)
            {
                var image = X11.XShmCreateImage(_display, visual, depth, X11.ZPixmap, IntPtr.Zero, shm, (uint)width, (uint)height);
                if (image == IntPtr.Zero) return false;
                var info = (X11.XImage*)image;
                nint size = (nint)info->BytesPerLine * height;
                shm->ShmId = Libc.shmget(Libc.IpcPrivate, size, Libc.IpcCreat | 0x180);   // 0600
                if (shm->ShmId < 0) { X11.DestroyImage(image); return false; }
                shm->ShmAddr = Libc.shmat(shm->ShmId, IntPtr.Zero, 0);
                if (shm->ShmAddr == (IntPtr)(-1)) { Libc.shmctl(shm->ShmId, Libc.IpcRmid, IntPtr.Zero); X11.DestroyImage(image); return false; }
                info->Data = shm->ShmAddr;
                shm->ReadOnly = 0;
                if (!X11.XShmAttach(_display, shm))
                {
                    Libc.shmdt(shm->ShmAddr);
                    Libc.shmctl(shm->ShmId, Libc.IpcRmid, IntPtr.Zero);
                    info->Data = IntPtr.Zero;
                    X11.DestroyImage(image);
                    return false;
                }
                X11.XSync(_display, false);
                // Marked for removal now: the segment goes away when both sides detach, even after a crash.
                Libc.shmctl(shm->ShmId, Libc.IpcRmid, IntPtr.Zero);
                _shmImage = image;
                return true;
            }
        }
        catch (DllNotFoundException)
        {
            return false;
        }
    }

    public bool CaptureFrame(out IntPtr pixels, out int width, out int height, out int stride)
    {
        pixels = IntPtr.Zero; width = height = stride = 0;
        if (_monitor is not { } m) return false;

        X11.XImage* image;
        if (_shmImage != IntPtr.Zero)
        {
            if (!X11.XShmGetImage(_display, _root, _shmImage, m.Left, m.Top, X11.AllPlanes)) return false;
            image = (X11.XImage*)_shmImage;
        }
        else
        {
            if (_fallbackImage != IntPtr.Zero) { X11.DestroyImage(_fallbackImage); _fallbackImage = IntPtr.Zero; }
            _fallbackImage = X11.XGetImage(_display, _root, m.Left, m.Top, (uint)m.Width, (uint)m.Height, X11.AllPlanes, X11.ZPixmap);
            if (_fallbackImage == IntPtr.Zero) return false;
            image = (X11.XImage*)_fallbackImage;
        }
        if (image->BitsPerPixel != 32) throw new NotSupportedException($"Screen capture needs a 24/32-bit display (this one is {image->BitsPerPixel}-bit).");

        pixels = image->Data;
        width = image->Width;
        height = image->Height;
        stride = image->BytesPerLine;
        // X leaves the padding byte undefined; the encoder and recorder treat the frame as opaque anyway.
        if (_haveFixes) DrawCursor(pixels, width, height, stride, m);
        return true;
    }

    /// <summary>Alpha-blends the current cursor (ARGB, one unsigned long per pixel) onto the frame.</summary>
    private void DrawCursor(IntPtr pixels, int width, int height, int stride, MonitorDescriptor m)
    {
        var cursorPtr = X11.XFixesGetCursorImage(_display);
        if (cursorPtr == IntPtr.Zero) return;
        try
        {
            var c = (X11.XFixesCursorImage*)cursorPtr;
            int left = c->X - c->XHot - m.Left, top = c->Y - c->YHot - m.Top;
            var argb = (nuint*)c->Pixels;
            for (int y = 0; y < c->Height; y++)
            {
                int py = top + y;
                if ((uint)py >= (uint)height) continue;
                var row = (byte*)pixels + (long)py * stride;
                for (int x = 0; x < c->Width; x++)
                {
                    int px = left + x;
                    if ((uint)px >= (uint)width) continue;
                    uint color = (uint)argb[y * c->Width + x];   // premultiplied ARGB
                    uint a = color >> 24;
                    if (a == 0) continue;
                    byte* d = row + px * 4;
                    uint inv = 255 - a;
                    d[0] = (byte)Math.Min(255, (color & 0xFF) + d[0] * inv / 255);
                    d[1] = (byte)Math.Min(255, ((color >> 8) & 0xFF) + d[1] * inv / 255);
                    d[2] = (byte)Math.Min(255, ((color >> 16) & 0xFF) + d[2] * inv / 255);
                }
            }
        }
        finally
        {
            X11.XFree(cursorPtr);
        }
    }

    private void ReleaseImages()
    {
        if (_shmImage != IntPtr.Zero)
        {
            fixed (X11.ShmSegmentInfo* shm = &_shm) X11.XShmDetach(_display, shm);
            X11.XSync(_display, false);
            Libc.shmdt(_shm.ShmAddr);
            ((X11.XImage*)_shmImage)->Data = IntPtr.Zero;   // not malloc'ed: don't let XDestroyImage free it
            X11.DestroyImage(_shmImage);
            _shmImage = IntPtr.Zero;
            _shm = default;
        }
        if (_fallbackImage != IntPtr.Zero)
        {
            X11.DestroyImage(_fallbackImage);
            _fallbackImage = IntPtr.Zero;
        }
    }

    public void Dispose()
    {
        if (_display == IntPtr.Zero) return;
        ReleaseImages();
        X11.XCloseDisplay(_display);
        _display = IntPtr.Zero;
    }
}

internal static unsafe partial class X11
{
    private const string Lib = "libX11.so.6";
    private const string ExtLib = "libXext.so.6";
    private const string RandrLib = "libXrandr.so.2";
    private const string FixesLib = "libXfixes.so.3";

    public const int ZPixmap = 2;
    public static readonly nuint AllPlanes = nuint.MaxValue;

    /// <summary>XImage (64-bit layout); the function table follows the fields.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct XImage
    {
        public int Width, Height, XOffset, Format;
        public IntPtr Data;
        public int ByteOrder, BitmapUnit, BitmapBitOrder, BitmapPad, Depth, BytesPerLine, BitsPerPixel;
        public nuint RedMask, GreenMask, BlueMask;
        public IntPtr ObData;
        public IntPtr CreateImage, DestroyImageFn, GetPixel, PutPixel, SubImage, AddPixel;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct ShmSegmentInfo
    {
        public nuint ShmSeg;
        public int ShmId;
        public IntPtr ShmAddr;
        public int ReadOnly;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct XRRMonitorInfo
    {
        public nuint Name;          // Atom
        public int Primary, Automatic, NOutput;
        public int X, Y, Width, Height, MWidth, MHeight;
        public IntPtr Outputs;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct XFixesCursorImage
    {
        public short X, Y;
        public ushort Width, Height, XHot, YHot;
        public nuint CursorSerial;
        public IntPtr Pixels;       // unsigned long per pixel
        public nuint Atom;
        public IntPtr Name;
    }

    /// <summary>XDestroyImage is a macro: it calls the image's own destroy function.</summary>
    public static void DestroyImage(IntPtr image)
    {
        var fn = (delegate* unmanaged<IntPtr, int>)((XImage*)image)->DestroyImageFn;
        fn(image);
    }

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)] public static partial IntPtr XOpenDisplay(string? name);
    [LibraryImport(Lib)] public static partial int XCloseDisplay(IntPtr display);
    [LibraryImport(Lib)] public static partial IntPtr XDefaultRootWindow(IntPtr display);
    [LibraryImport(Lib)] public static partial int XDefaultScreen(IntPtr display);
    [LibraryImport(Lib)] public static partial IntPtr XDefaultVisual(IntPtr display, int screen);
    [LibraryImport(Lib)] public static partial int XDefaultDepth(IntPtr display, int screen);
    [LibraryImport(Lib)] public static partial int XDisplayWidth(IntPtr display, int screen);
    [LibraryImport(Lib)] public static partial int XDisplayHeight(IntPtr display, int screen);
    [LibraryImport(Lib)] public static partial IntPtr XGetImage(IntPtr display, IntPtr drawable, int x, int y, uint width, uint height, nuint planeMask, int format);
    [LibraryImport(Lib)] public static partial IntPtr XGetAtomName(IntPtr display, nuint atom);
    [LibraryImport(Lib)] public static partial int XSync(IntPtr display, [MarshalAs(UnmanagedType.Bool)] bool discard);
    [LibraryImport(Lib)] public static partial int XFree(IntPtr data);

    [LibraryImport(ExtLib)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool XShmQueryExtension(IntPtr display);
    [LibraryImport(ExtLib)] public static partial IntPtr XShmCreateImage(IntPtr display, IntPtr visual, uint depth, int format, IntPtr data, ShmSegmentInfo* shm, uint width, uint height);
    [LibraryImport(ExtLib)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool XShmAttach(IntPtr display, ShmSegmentInfo* shm);
    [LibraryImport(ExtLib)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool XShmDetach(IntPtr display, ShmSegmentInfo* shm);
    [LibraryImport(ExtLib)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool XShmGetImage(IntPtr display, IntPtr drawable, IntPtr image, int x, int y, nuint planeMask);

    [LibraryImport(RandrLib)] public static partial IntPtr XRRGetMonitors(IntPtr display, IntPtr window, [MarshalAs(UnmanagedType.Bool)] bool getActive, out int count);
    [LibraryImport(RandrLib)] public static partial void XRRFreeMonitors(IntPtr monitors);

    [LibraryImport(FixesLib)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool XFixesQueryExtension(IntPtr display, out int eventBase, out int errorBase);
    [LibraryImport(FixesLib)] public static partial IntPtr XFixesGetCursorImage(IntPtr display);
}

internal static partial class Libc
{
    public const int IpcPrivate = 0, IpcCreat = 0x200, IpcRmid = 0;

    [LibraryImport("libc.so.6")] public static partial int shmget(int key, nint size, int flags);
    [LibraryImport("libc.so.6")] public static partial IntPtr shmat(int id, IntPtr address, int flags);
    [LibraryImport("libc.so.6")] public static partial int shmdt(IntPtr address);
    [LibraryImport("libc.so.6")] public static partial int shmctl(int id, int command, IntPtr buffer);
}
