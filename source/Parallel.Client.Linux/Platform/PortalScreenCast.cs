using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Parallel.Client.Capture;
using Tmds.DBus.Protocol;

namespace Parallel.Client.Linux.Platform;

/// <summary>
/// Screen sharing on Wayland, where apps cannot read the screen directly: the xdg-desktop-portal ScreenCast
/// API asks the user what to share (the system dialog), then hands out a PipeWire stream of it.
/// See https://flatpak.github.io/xdg-desktop-portal/docs/doc-org.freedesktop.portal.ScreenCast.html
/// </summary>
internal sealed class PortalScreenCast : IDisposable
{
    private const string Service = "org.freedesktop.portal.Desktop";
    private const string ObjectPath = "/org/freedesktop/portal/desktop";
    private const string ScreenCastInterface = "org.freedesktop.portal.ScreenCast";
    private const uint SourceMonitor = 1, SourceWindow = 2, CursorEmbedded = 2;

    private readonly DBusConnection _connection;
    private readonly string _sender;
    private string? _session;

    /// <summary>The share the user approved; read by <see cref="PortalScreenCapture"/>.</summary>
    public static PortalScreenCast? Current { get; private set; }

    public SafeFileHandle? PipeWireFd { get; private set; }
    public uint NodeId { get; private set; }

    private PortalScreenCast(DBusConnection connection)
    {
        _connection = connection;
        _sender = connection.UniqueName!.TrimStart(':').Replace('.', '_');
    }

    /// <summary>Shows the system "share your screen" dialog. False if the user cancelled.</summary>
    public static async Task<bool> StartAsync()
    {
        Current?.Dispose();
        Current = null;

        var address = DBusAddress.Session ?? throw new InvalidOperationException("No D-Bus session bus: screen sharing on Wayland needs xdg-desktop-portal.");
        var connection = new DBusConnection(address);
        var cast = new PortalScreenCast(connection);
        try
        {
            await connection.ConnectAsync();
            if (!await cast.StartSessionAsync())
            {
                cast.Dispose();
                return false;
            }
            Current = cast;
            return true;
        }
        catch (DBusErrorReplyException ex) when (ex.ErrorName is "org.freedesktop.DBus.Error.ServiceUnknown" or "org.freedesktop.DBus.Error.UnknownMethod" or "org.freedesktop.DBus.Error.UnknownInterface")
        {
            cast.Dispose();
            throw new InvalidOperationException("Screen sharing on Wayland needs xdg-desktop-portal with a ScreenCast backend (xdg-desktop-portal-gnome on Ubuntu).");
        }
        catch
        {
            cast.Dispose();
            throw;
        }
    }

    private async Task<bool> StartSessionAsync()
    {
        var created = await RequestAsync("CreateSession", "a{sv}", (ref MessageWriter w, string token) =>
            w.WriteDictionary(Options(token, ("session_handle_token", VariantValue.String(token)))));
        if (created == null) return false;
        var handle = created["session_handle"];
        _session = handle.Type == VariantValueType.ObjectPath ? handle.GetObjectPathAsString() : handle.GetString();

        uint cursorModes = await GetUInt32PropertyAsync("AvailableCursorModes");
        var select = new List<(string, VariantValue)>
        {
            ("types", VariantValue.UInt32(SourceMonitor | SourceWindow)),
            ("multiple", VariantValue.Bool(false)),
        };
        if ((cursorModes & CursorEmbedded) != 0) select.Add(("cursor_mode", VariantValue.UInt32(CursorEmbedded)));
        if (await RequestAsync("SelectSources", "oa{sv}", (ref MessageWriter w, string token) =>
            {
                w.WriteObjectPath(_session);
                w.WriteDictionary(Options(token, select.ToArray()));
            }) == null)
            return false;

        var started = await RequestAsync("Start", "osa{sv}", (ref MessageWriter w, string token) =>
        {
            w.WriteObjectPath(_session);
            w.WriteString("");   // no parent window handle
            w.WriteDictionary(Options(token));
        });
        if (started == null) return false;

        // streams: a(ua{sv}): the PipeWire node of each chosen source; one, since "multiple" is false.
        var streams = started["streams"];
        if (streams.Count == 0) return false;
        NodeId = streams.GetItem(0).GetItem(0).GetUInt32();

        PipeWireFd = await _connection.CallMethodAsync(
            Call("OpenPipeWireRemote", "oa{sv}", (ref MessageWriter w) =>
            {
                w.WriteObjectPath(_session);
                w.WriteDictionary(new Dictionary<string, VariantValue>());
            }),
            (message, _) => message.GetBodyReader().ReadHandle<SafeFileHandle>()!, null);
        return true;
    }

    private delegate void ArgumentWriter(ref MessageWriter writer);
    private delegate void RequestWriter(ref MessageWriter writer, string handleToken);

    private MessageBuffer Call(string member, string signature, ArgumentWriter write, string iface = ScreenCastInterface, string path = ObjectPath)
    {
        var writer = _connection.GetMessageWriter();
        try
        {
            writer.WriteMethodCallHeader(Service, path, iface, member, signature, MessageFlags.None);
            write(ref writer);
            return writer.CreateMessage();
        }
        finally
        {
            writer.Dispose();
        }
    }

    /// <summary>
    /// Calls a portal method that answers through a Request object's Response signal (it may show a dialog).
    /// Returns the results, or null if the user cancelled.
    /// </summary>
    private async Task<Dictionary<string, VariantValue>?> RequestAsync(string member, string signature, RequestWriter write)
    {
        string token = "parallel" + Random.Shared.Next(100000, 999999);
        string requestPath = $"/org/freedesktop/portal/desktop/request/{_sender}/{token}";
        var response = new TaskCompletionSource<(uint Code, Dictionary<string, VariantValue> Results)>(TaskCreationOptions.RunContinuationsAsynchronously);

        // Subscribe before calling, so a fast response cannot be missed.
        using var watch = await _connection.WatchSignalAsync(Service, requestPath, "org.freedesktop.portal.Request", "Response",
            (message, _) =>
            {
                var reader = message.GetBodyReader();
                return (reader.ReadUInt32(), reader.ReadDictionaryOfStringToVariantValue());
            },
            (Notification<(uint, Dictionary<string, VariantValue>)> notification) =>
            {
                if (notification.Exception != null) response.TrySetException(notification.Exception);
                else if (notification.HasValue) response.TrySetResult(notification.Value);
            },
            ObserverFlags.None, false, null);

        await _connection.CallMethodAsync(Call(member, signature, (ref MessageWriter w) => write(ref w, token)),
            (message, _) => message.GetBodyReader().ReadObjectPathAsString(), null);

        var (code, results) = await response.Task;
        return code switch
        {
            0 => results,
            1 => null,   // the user cancelled the dialog
            _ => throw new InvalidOperationException("The system refused to share the screen."),
        };
    }

    private async Task<uint> GetUInt32PropertyAsync(string name)
    {
        try
        {
            return await _connection.CallMethodAsync(
                Call("Get", "ss", (ref MessageWriter w) => { w.WriteString(ScreenCastInterface); w.WriteString(name); }, "org.freedesktop.DBus.Properties"),
                (message, _) => message.GetBodyReader().ReadVariantValue().GetUInt32(), null);
        }
        catch (DBusErrorReplyException)
        {
            return 0;
        }
    }

    private static Dictionary<string, VariantValue> Options(string token, params (string Key, VariantValue Value)[] extra)
    {
        var options = new Dictionary<string, VariantValue> { ["handle_token"] = VariantValue.String(token) };
        foreach (var (key, value) in extra) options[key] = value;
        return options;
    }

    public void Dispose()
    {
        if (ReferenceEquals(Current, this)) Current = null;
        if (_session != null)
        {
            // Ends the share (the system's "you are sharing" indicator goes away).
            try { _connection.TrySendMessage(Call("Close", "", (ref MessageWriter _) => { }, "org.freedesktop.portal.Session", _session)); }
            catch { }
            _session = null;
        }
        PipeWireFd?.Dispose();
        PipeWireFd = null;
        _connection.Dispose();
    }
}

/// <summary>Reads the portal's PipeWire stream through GStreamer (pipewiresrc).</summary>
internal sealed class PortalScreenCapture : IScreenCapture
{
    private GstFramePipeline? _pipeline;
    private IntPtr _frame;
    private int _frameBytes, _width, _height, _stride;
    private bool _haveFrame;

    /// <summary>Wayland: the user picks the screen or window in the system dialog, not here.</summary>
    public IReadOnlyList<MonitorDescriptor> GetMonitors() => [new MonitorDescriptor(0, "Screen or window (chosen in the system dialog)", 0, 0, 0, 0, true)];

    public void Open(MonitorDescriptor monitor)
    {
        var cast = PortalScreenCast.Current ?? throw new InvalidOperationException("Screen sharing was not approved.");
        // pipewiresrc takes ownership of the descriptor it is given, so it gets a duplicate.
        int fd = Libc.dup((int)cast.PipeWireFd!.DangerousGetHandle());
        if (fd < 0) throw new InvalidOperationException("Cannot open the screen-cast stream.");
        _pipeline = new GstFramePipeline(
            $"pipewiresrc fd={fd} path={cast.NodeId} always-copy=true ! videoconvert ! video/x-raw,format=BGRx " +
            "! appsink name=sink max-buffers=1 drop=true sync=false");
        _pipeline.Start(TimeSpan.FromSeconds(5));
    }

    /// <summary>
    /// PipeWire only sends a frame when the picture changes, so the last frame is kept and returned
    /// again until a new one arrives (the encoder then finds nothing changed and sends nothing).
    /// </summary>
    public unsafe bool CaptureFrame(out IntPtr pixels, out int width, out int height, out int stride)
    {
        var wait = _haveFrame ? TimeSpan.Zero : TimeSpan.FromSeconds(2);
        bool pulled = _pipeline != null && _pipeline.TryPullFrame(wait, (data, w, h, s) =>
        {
            int bytes = s * h;
            if (bytes > _frameBytes)
            {
                NativeMemory.Free((void*)_frame);
                _frame = (IntPtr)NativeMemory.Alloc((nuint)bytes);
                _frameBytes = bytes;
            }
            Buffer.MemoryCopy((void*)data, (void*)_frame, bytes, bytes);
            (_width, _height, _stride) = (w, h, s);
            _haveFrame = true;
        });

        if (!pulled && !_haveFrame && _pipeline?.PopError() is { } error)
            throw new InvalidOperationException($"Screen sharing stopped: {error}");

        pixels = _frame; width = _width; height = _height; stride = _stride;
        return _haveFrame;
    }

    public unsafe void Dispose()
    {
        _pipeline?.Dispose();
        _pipeline = null;
        NativeMemory.Free((void*)_frame);
        _frame = IntPtr.Zero;
        _frameBytes = 0;
        _haveFrame = false;
    }
}

internal static partial class Libc
{
    [LibraryImport("libc.so.6")] public static partial int dup(int fd);
}
