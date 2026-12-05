using System.Threading.Channels;
using Parallel.Shared.Protocol;

namespace Parallel.Client.Media;

/// <summary>
/// Decodes one remote participant's video off the network thread.
/// Camera: only the newest frame matters, older ones are dropped.
/// Screen: every delta must be applied in order, so nothing is dropped.
/// </summary>
public sealed class ParticipantMedia : IDisposable
{
    private readonly Channel<PooledPacket> _camera;
    private readonly Channel<PooledPacket> _screen;
    private readonly ScreenDecoder _screenDecoder = new();
    private readonly Task _cameraWorker;
    private readonly Task _screenWorker;

    public ParticipantMedia()
    {
        _camera = Channel.CreateBounded<PooledPacket>(
            new BoundedChannelOptions(2) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true },
            dropped => dropped.Release());
        _screen = Channel.CreateUnbounded<PooledPacket>(new UnboundedChannelOptions { SingleReader = true });
        _cameraWorker = Task.Run(CameraLoopAsync);
        _screenWorker = Task.Run(ScreenLoopAsync);
    }

    public VideoSource Camera { get; } = new();
    public VideoSource Screen { get; } = new();

    /// <summary>Takes a reference to the packet.</summary>
    public void EnqueueCamera(PooledPacket packet)
    {
        packet.AddRef();
        if (!_camera.Writer.TryWrite(packet)) packet.Release();
    }

    /// <summary>Takes a reference to the packet.</summary>
    public void EnqueueScreen(PooledPacket packet)
    {
        packet.AddRef();
        if (!_screen.Writer.TryWrite(packet)) packet.Release();
    }

    public void StopScreen() => Screen.Clear();

    private async Task CameraLoopAsync()
    {
        await foreach (var packet in _camera.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            try
            {
                CameraFrameCodec.Parse(packet.Body, out _, out _, out _, out var jpeg);
                var image = JpegCodec.Decode(jpeg);
                if (image != null) Camera.Publish(image);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Camera decode failed: {ex.Message}");
            }
            finally
            {
                packet.Release();
            }
        }
    }

    private async Task ScreenLoopAsync()
    {
        await foreach (var packet in _screen.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            try
            {
                var image = _screenDecoder.Apply(packet);
                if (image != null) Screen.Publish(image);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Screen decode failed: {ex.Message}");
            }
            finally
            {
                packet.Release();
            }
        }
    }

    public void Dispose()
    {
        _camera.Writer.TryComplete();
        _screen.Writer.TryComplete();
        _ = Task.WhenAll(_cameraWorker, _screenWorker).ContinueWith(_ =>
        {
            while (_camera.Reader.TryRead(out var p)) p.Release();
            while (_screen.Reader.TryRead(out var p)) p.Release();
            _screenDecoder.Dispose();
            Camera.Clear();
            Screen.Clear();
        }, TaskScheduler.Default);
    }
}
