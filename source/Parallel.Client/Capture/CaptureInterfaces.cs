namespace Parallel.Client.Capture;

public sealed record CaptureDevice(string Id, string Name)
{
    public override string ToString() => Name;
}

public sealed record MonitorDescriptor(int Index, string Name, int Left, int Top, int Width, int Height, bool IsPrimary)
{
    public override string ToString() => $"{(IsPrimary ? "Primary: " : "")}{Name} ({Width}x{Height})";
}

/// <summary>Called with a BGRA frame. The pixel buffer is only valid during the call.</summary>
public delegate void RawFrameHandler(IntPtr pixels, int width, int height, int stride);

public interface ICameraCapture : IAsyncDisposable
{
    /// <summary>The OS took the camera away after it started (e.g. Android: app went to the background).</summary>
    event Action<string>? Interrupted;

    Task<IReadOnlyList<CaptureDevice>> GetDevicesAsync();
    Task StartAsync(string? deviceId, int width, int height, int fps, RawFrameHandler onFrame);
    Task StopAsync();
}

public interface IScreenCapture : IDisposable
{
    IReadOnlyList<MonitorDescriptor> GetMonitors();
    void Open(MonitorDescriptor monitor);

    /// <summary>Grabs the current contents of the opened monitor. The buffer is valid until the next call.</summary>
    bool CaptureFrame(out IntPtr pixels, out int width, out int height, out int stride);
}
