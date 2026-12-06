using System.Runtime.InteropServices;

namespace Parallel.Client.Linux.Platform;

/// <summary>
/// A GStreamer pipeline that ends in an appsink delivering BGRx frames (the camera and the Wayland
/// screen cast both use one). Only the few C functions needed are imported; see gstreamer.freedesktop.org.
/// </summary>
internal sealed unsafe class GstFramePipeline : IDisposable
{
    private IntPtr _pipeline, _sink;

    /// <param name="description">gst-launch syntax; must contain an appsink named "sink" with BGRx caps.</param>
    public GstFramePipeline(string description)
    {
        Gst.EnsureInitialized();
        _pipeline = Gst.gst_parse_launch(description, out var error);
        if (_pipeline == IntPtr.Zero || error != IntPtr.Zero)
        {
            string message = Gst.TakeError(error);
            if (_pipeline != IntPtr.Zero) Gst.gst_object_unref(_pipeline);
            _pipeline = IntPtr.Zero;
            throw new InvalidOperationException($"GStreamer: {message}");
        }
        _sink = Gst.gst_bin_get_by_name(_pipeline, "sink");
        if (_sink == IntPtr.Zero) throw new InvalidOperationException("GStreamer pipeline has no appsink named 'sink'.");
    }

    /// <summary>Starts the pipeline and waits until it runs or fails (throws with GStreamer's message).</summary>
    public void Start(TimeSpan timeout)
    {
        if (Gst.gst_element_set_state(_pipeline, Gst.StatePlaying) == Gst.StateChangeFailure)
            throw new InvalidOperationException($"GStreamer: {PopError() ?? "the pipeline could not start"}");
        var result = Gst.gst_element_get_state(_pipeline, out _, out _, (ulong)timeout.Ticks * 100);
        if (result == Gst.StateChangeFailure)
            throw new InvalidOperationException($"GStreamer: {PopError() ?? "the pipeline could not start"}");
    }

    /// <summary>The pipeline's first error message, if it reported one.</summary>
    public string? PopError()
    {
        var bus = Gst.gst_element_get_bus(_pipeline);
        if (bus == IntPtr.Zero) return null;
        try
        {
            var message = Gst.gst_bus_pop_filtered(bus, Gst.MessageError);
            if (message == IntPtr.Zero) return null;
            Gst.gst_message_parse_error(message, out var error, out var debug);
            Gst.g_free(debug);
            Gst.gst_mini_object_unref(message);
            return Gst.TakeError(error);
        }
        finally
        {
            Gst.gst_object_unref(bus);
        }
    }

    /// <summary>
    /// Waits up to <paramref name="timeout"/> for the next frame and passes its pixels to
    /// <paramref name="onFrame"/> (valid only during the call). Returns false if no frame came.
    /// </summary>
    public bool TryPullFrame(TimeSpan timeout, Action<IntPtr, int, int, int> onFrame)
    {
        var sample = Gst.gst_app_sink_try_pull_sample(_sink, (ulong)Math.Max(0, timeout.Ticks) * 100);
        if (sample == IntPtr.Zero) return false;
        try
        {
            var caps = Gst.gst_sample_get_caps(sample);
            var structure = caps == IntPtr.Zero ? IntPtr.Zero : Gst.gst_caps_get_structure(caps, 0);
            if (structure == IntPtr.Zero
                || !Gst.gst_structure_get_int(structure, "width", out int width)
                || !Gst.gst_structure_get_int(structure, "height", out int height)
                || width <= 0 || height <= 0)
                return false;

            var buffer = Gst.gst_sample_get_buffer(sample);
            Gst.MapInfo map;
            if (buffer == IntPtr.Zero || !Gst.gst_buffer_map(buffer, &map, Gst.MapRead)) return false;
            try
            {
                // BGRx rows are 4-byte aligned, so the stride is the buffer size per row.
                int stride = (int)((long)map.Size / height);
                if (stride < width * 4) return false;
                onFrame(map.Data, width, height, stride);
                return true;
            }
            finally
            {
                Gst.gst_buffer_unmap(buffer, &map);
            }
        }
        finally
        {
            Gst.gst_mini_object_unref(sample);
        }
    }

    public void Dispose()
    {
        if (_sink != IntPtr.Zero) { Gst.gst_object_unref(_sink); _sink = IntPtr.Zero; }
        if (_pipeline != IntPtr.Zero)
        {
            Gst.gst_element_set_state(_pipeline, Gst.StateNull);
            Gst.gst_object_unref(_pipeline);
            _pipeline = IntPtr.Zero;
        }
    }
}

internal static unsafe partial class Gst
{
    private const string Lib = "libgstreamer-1.0.so.0";
    private const string AppLib = "libgstapp-1.0.so.0";
    private const string GLib = "libglib-2.0.so.0";

    public const int StateNull = 1, StatePlaying = 4;
    public const int StateChangeFailure = 0;
    public const int MapRead = 1;
    public const int MessageError = 1 << 1;

    private static readonly Lazy<bool> Initialized = new(() =>
    {
        if (!gst_init_check(IntPtr.Zero, IntPtr.Zero, out var error))
            throw new InvalidOperationException($"GStreamer could not start: {TakeError(error)}");
        return true;
    });

    /// <summary>Loads and initializes GStreamer once (throws if it is not installed).</summary>
    public static void EnsureInitialized()
    {
        try { _ = Initialized.Value; }
        catch (DllNotFoundException)
        {
            throw new InvalidOperationException("GStreamer is not installed (packages libgstreamer1.0-0 and gstreamer1.0-plugins-base).");
        }
    }

    /// <summary>Same layout as GstMapInfo (64-bit).</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct MapInfo
    {
        public IntPtr Memory;
        public int Flags;
        public IntPtr Data;
        public nuint Size;
        public nuint MaxSize;
        public fixed long UserAndReserved[8];
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GError
    {
        public uint Domain;
        public int Code;
        public IntPtr Message;
    }

    /// <summary>Reads and frees a GError*.</summary>
    public static string TakeError(IntPtr error)
    {
        if (error == IntPtr.Zero) return "unknown error";
        string text = Marshal.PtrToStringUTF8(((GError*)error)->Message) ?? "unknown error";
        g_error_free(error);
        return text;
    }

    [LibraryImport(Lib)] [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool gst_init_check(IntPtr argc, IntPtr argv, out IntPtr error);
    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    public static partial IntPtr gst_parse_launch(string description, out IntPtr error);
    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    public static partial IntPtr gst_bin_get_by_name(IntPtr bin, string name);
    [LibraryImport(Lib)] public static partial int gst_element_set_state(IntPtr element, int state);
    [LibraryImport(Lib)] public static partial int gst_element_get_state(IntPtr element, out int state, out int pending, ulong timeout);
    [LibraryImport(Lib)] public static partial IntPtr gst_element_get_bus(IntPtr element);
    [LibraryImport(Lib)] public static partial IntPtr gst_bus_pop_filtered(IntPtr bus, int types);
    [LibraryImport(Lib)] public static partial void gst_message_parse_error(IntPtr message, out IntPtr error, out IntPtr debug);
    [LibraryImport(Lib)] public static partial void gst_object_unref(IntPtr obj);
    [LibraryImport(Lib)] public static partial void gst_mini_object_unref(IntPtr obj);
    [LibraryImport(Lib)] public static partial IntPtr gst_sample_get_buffer(IntPtr sample);
    [LibraryImport(Lib)] public static partial IntPtr gst_sample_get_caps(IntPtr sample);
    [LibraryImport(Lib)] public static partial IntPtr gst_caps_get_structure(IntPtr caps, uint index);
    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)] [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool gst_structure_get_int(IntPtr structure, string field, out int value);
    [LibraryImport(Lib)] [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool gst_buffer_map(IntPtr buffer, MapInfo* info, int flags);
    [LibraryImport(Lib)] public static partial void gst_buffer_unmap(IntPtr buffer, MapInfo* info);
    [LibraryImport(AppLib)] public static partial IntPtr gst_app_sink_try_pull_sample(IntPtr appsink, ulong timeout);
    [LibraryImport(GLib)] public static partial void g_error_free(IntPtr error);
    [LibraryImport(GLib)] public static partial void g_free(IntPtr memory);
}
