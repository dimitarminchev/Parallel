using System.Diagnostics;
using System.Net.Sockets;
using Parallel.Shared.Networking;
using Parallel.Shared.Protocol;

namespace Parallel.Client.Networking;

/// <summary>
/// TCP connection to the conference server. Outgoing packets go through a priority queue
/// (control &gt; audio &gt; screen &gt; camera) so audio stays smooth while big video frames are in flight.
/// Events are raised on the network thread; media packets are only valid during the callback
/// (call <see cref="PooledPacket.AddRef"/> to keep one).
/// </summary>
public sealed class ConferenceClient : IAsyncDisposable
{
    private readonly TcpClient _tcp = new();
    private readonly OutboundQueue _queue;
    private readonly CancellationTokenSource _cts = new();
    private NetworkStream? _stream;
    private Task? _receiveLoop, _sendLoop, _pingLoop;
    private int _disconnected;
    private int _disposed;

    public ConferenceClient()
    {
        // The screen lane is large because the capture loop throttles itself (see ScreenBacklog);
        // dropping a screen delta would corrupt the picture, so drops trigger a keyframe instead.
        _queue = new OutboundQueue(controlCapacity: 10_000, audioCapacity: 50, screenCapacity: 32, cameraCapacity: 3);
        _queue.PacketDropped += p =>
        {
            if (p.Type == PacketType.ScreenFrame) KeyFrameRequested?.Invoke();
        };
    }

    public int SelfId { get; private set; }
    public string RoomId { get; private set; } = "";
    public TimeSpan RoundTrip { get; private set; }

    /// <summary>Screen frames waiting to be sent; the sharer skips captures while this is high.</summary>
    public int ScreenBacklog => _queue.CountInLane(SendLane.Screen);

    public event Action<ParticipantInfo>? ParticipantJoined;
    public event Action<int>? ParticipantLeft;
    public event Action<int, MediaFlags>? MediaStateChanged;
    public event Action<int[]>? ActiveSpeakersChanged;
    public event Action? KeyFrameRequested;
    public event Action<int, string>? ChatReceived;
    public event Action<PooledPacket>? CameraFrameReceived;
    public event Action<PooledPacket>? ScreenFrameReceived;
    public event Action<PooledPacket>? AudioReceived;
    public event Action<string?>? Disconnected;

    /// <summary>Connects, joins the room and returns the participants already present.</summary>
    public async Task<WelcomeMessage> ConnectAsync(string host, int port, string roomId, string displayName, CancellationToken ct)
    {
        _tcp.NoDelay = true;
        _tcp.SendBufferSize = 1024 * 1024;
        _tcp.ReceiveBufferSize = 1024 * 1024;

        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            await _tcp.ConnectAsync(host, port, timeout.Token).ConfigureAwait(false);
            _stream = _tcp.GetStream();

            var hello = Messages.Hello(roomId, displayName);
            try { await _stream.WriteAsync(hello.Memory, timeout.Token).ConfigureAwait(false); }
            finally { hello.Release(); }

            var reply = await PacketStream.ReadAsync(_stream, timeout.Token).ConfigureAwait(false)
                        ?? throw new IOException("Server closed the connection.");
            try
            {
                if (reply.Type == PacketType.Error) throw new InvalidOperationException(Messages.ParseText(reply.Body));
                if (reply.Type != PacketType.Welcome) throw new InvalidDataException($"Unexpected {reply.Type} during handshake.");
                var welcome = Messages.ParseWelcome(reply.Body);
                SelfId = welcome.YourId;
                RoomId = welcome.RoomId;

                return welcome;
            }
            finally
            {
                reply.Release();
            }
        }
    }

    /// <summary>Starts the network loops. Call after all event handlers are attached so no event is missed.</summary>
    public void Start()
    {
        _receiveLoop = Task.Run(() => ReceiveLoopAsync(_cts.Token));
        _sendLoop = Task.Run(() => SendLoopAsync(_cts.Token));
        _pingLoop = Task.Run(() => PingLoopAsync(_cts.Token));
    }

    /// <summary>Queues a packet; takes ownership of the caller's reference.</summary>
    public void Send(PooledPacket packet)
    {
        if (Volatile.Read(ref _disconnected) == 1) { packet.Release(); return; }
        _queue.Enqueue(packet, ProtocolConstants.LaneOf(packet.Type));
    }

    private async Task ReceiveLoopAsync(CancellationToken ct)
    {
        string? reason = null;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var packet = await PacketStream.ReadAsync(_stream!, ct).ConfigureAwait(false);
                if (packet is null) { reason = "The server closed the connection."; break; }
                try
                {
                    Dispatch(packet);
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"Failed to handle {packet.Type}: {ex}");
                }
                finally
                {
                    packet.Release();
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { reason = ex.Message; }
        OnDisconnected(reason);
    }

    private void Dispatch(PooledPacket packet)
    {
        int source = packet.SourceId;
        switch (packet.Type)
        {
            case PacketType.CameraFrame: CameraFrameReceived?.Invoke(packet); break;
            case PacketType.ScreenFrame: ScreenFrameReceived?.Invoke(packet); break;
            case PacketType.Audio: AudioReceived?.Invoke(packet); break;
            case PacketType.ParticipantJoined: ParticipantJoined?.Invoke(Messages.ParseParticipantJoined(packet.Body)); break;
            case PacketType.ParticipantLeft: ParticipantLeft?.Invoke(source); break;
            case PacketType.MediaState: MediaStateChanged?.Invoke(source, Messages.ParseMediaState(packet.Body)); break;
            case PacketType.ActiveSpeakers: ActiveSpeakersChanged?.Invoke(Messages.ParseIdList(packet.Body)); break;
            case PacketType.KeyFrameRequest: KeyFrameRequested?.Invoke(); break;
            case PacketType.Chat: ChatReceived?.Invoke(source, Messages.ParseText(packet.Body)); break;
            case PacketType.Pong:
                long sent = new BodyReader(packet.Body).ReadInt64();
                RoundTrip = Stopwatch.GetElapsedTime(sent);
                break;
            case PacketType.Error: OnDisconnected(Messages.ParseText(packet.Body)); break;
        }
    }

    private async Task SendLoopAsync(CancellationToken ct)
    {
        try
        {
            while (true)
            {
                var packet = await _queue.DequeueAsync(ct).ConfigureAwait(false);
                if (packet is null) return;
                try { await _stream!.WriteAsync(packet.Memory, ct).ConfigureAwait(false); }
                finally { packet.Release(); }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { OnDisconnected(ex.Message); }
    }

    private async Task PingLoopAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
        try
        {
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
                Send(Messages.Ping(Stopwatch.GetTimestamp()));
        }
        catch (OperationCanceledException) { }
    }

    private void OnDisconnected(string? reason)
    {
        if (Interlocked.Exchange(ref _disconnected, 1) == 1) return;
        _cts.Cancel();
        _queue.Complete();
        Disconnected?.Invoke(reason);
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1) return;   // safe to call more than once
        Interlocked.Exchange(ref _disconnected, 1);
        _cts.Cancel();
        _queue.Complete();
        _tcp.Dispose();
        foreach (var t in new[] { _receiveLoop, _sendLoop, _pingLoop })
        {
            if (t != null) { try { await t.ConfigureAwait(false); } catch { } }
        }
        _cts.Dispose();
    }
}
