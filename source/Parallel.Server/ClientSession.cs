using System.Diagnostics;
using System.Net.Sockets;
using Parallel.Shared.Networking;
using Parallel.Shared.Protocol;

namespace Parallel.Server;

/// <summary>One connected participant: a receive loop that dispatches into the room and a send loop draining the outbound queue.</summary>
public sealed class ClientSession
{
    private readonly ConferenceServer _server;
    private readonly Socket _socket;
    private readonly NetworkStream _stream;
    private readonly CancellationTokenSource _cts = new();
    private int _flags;
    private long _lastReceive = Stopwatch.GetTimestamp();

    internal readonly OutboundQueue Queue;

    // Active-speaker bookkeeping, written by this session's receive loop and read by the room timer.
    internal volatile int AudioLevel;
    internal long LastAudioTimestamp;

    public ClientSession(ConferenceServer server, Socket socket, int id)
    {
        _server = server;
        _socket = socket;
        _stream = new NetworkStream(socket, ownsSocket: true);
        Id = id;
        // Lane capacities: control is effectively unbounded; media lanes drop the oldest packet when a receiver falls behind.
        Queue = new OutboundQueue(controlCapacity: 100_000, audioCapacity: 64, screenCapacity: 24, cameraCapacity: 48);
        Queue.PacketDropped += OnPacketDropped;
    }

    public int Id { get; }
    public string DisplayName { get; private set; } = "";
    public string Remote => _socket.RemoteEndPoint?.ToString() ?? "?";
    public Room? Room { get; private set; }

    public MediaFlags Flags
    {
        get => (MediaFlags)Volatile.Read(ref _flags);
        set => Volatile.Write(ref _flags, (int)value);
    }

    public ParticipantInfo Info => new(Id, DisplayName, Flags);

    /// <summary>Queues a packet. The caller keeps its own reference; this adds one for the queue.</summary>
    public void Send(PooledPacket packet) => Queue.Enqueue(packet.AddRef(), ProtocolConstants.LaneOf(packet.Type));

    public async Task RunAsync(CancellationToken serverToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(serverToken, _cts.Token);
        var ct = linked.Token;
        Task? sendLoop = null;
        try
        {
            if (!await HandshakeAsync(ct).ConfigureAwait(false)) return;

            sendLoop = SendLoopAsync(ct);
            _ = WatchdogAsync(ct);
            Log.Info($"#{Id} '{DisplayName}' joined room '{Room!.Id}' from {Remote} ({Room.Count} in room)");

            await ReceiveLoopAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or SocketException or ObjectDisposedException)
        {
        }
        catch (Exception ex)
        {
            Log.Warn($"#{Id} disconnected after error: {ex.Message}");
        }
        finally
        {
            if (Room is { } room)
            {
                _server.LeaveRoom(room, this);
                Log.Info($"#{Id} '{DisplayName}' left room '{room.Id}'");
            }
            Queue.Complete();
            _cts.Cancel();
            if (sendLoop != null) { try { await sendLoop.ConfigureAwait(false); } catch { } }
            _stream.Dispose();
            _cts.Dispose();
        }
    }

    public void Disconnect() { try { _cts.Cancel(); } catch (ObjectDisposedException) { } }

    private async Task<bool> HandshakeAsync(CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));

        var packet = await PacketStream.ReadAsync(_stream, timeout.Token).ConfigureAwait(false);
        if (packet is null) return false;
        try
        {
            if (packet.Type != PacketType.Hello) return await RejectAsync("Expected Hello.").ConfigureAwait(false);
            var hello = Messages.ParseHello(packet.Body);
            if (hello.ProtocolVersion != ProtocolConstants.ProtocolVersion)
                return await RejectAsync($"Protocol version {hello.ProtocolVersion} not supported (server speaks {ProtocolConstants.ProtocolVersion}).").ConfigureAwait(false);

            string room = hello.RoomId.Trim();
            string name = hello.DisplayName.Trim();
            if (room.Length is 0 or > 64) return await RejectAsync("Room id must be 1-64 characters.").ConfigureAwait(false);
            if (name.Length is 0 or > 64) return await RejectAsync("Display name must be 1-64 characters.").ConfigureAwait(false);

            DisplayName = name;
            Room = _server.JoinRoom(room, this);
            return true;
        }
        finally
        {
            packet.Release();
        }
    }

    private async Task<bool> RejectAsync(string reason)
    {
        var error = Messages.Text(PacketType.Error, reason);
        try { await _stream.WriteAsync(error.Memory).ConfigureAwait(false); }
        finally { error.Release(); }
        Log.Warn($"#{Id} from {Remote} rejected: {reason}");
        return false;
    }

    private async Task ReceiveLoopAsync(CancellationToken ct)
    {
        var room = Room!;
        while (!ct.IsCancellationRequested)
        {
            var packet = await PacketStream.ReadAsync(_stream, ct).ConfigureAwait(false);
            if (packet is null) return;

            Volatile.Write(ref _lastReceive, Stopwatch.GetTimestamp());
            Interlocked.Add(ref _server.BytesIn, packet.Length);
            packet.SourceId = Id;   // never trust the client's source id
            try
            {
                switch (packet.Type)
                {
                    case PacketType.CameraFrame: room.RelayCamera(this, packet); break;
                    case PacketType.ScreenFrame: room.RelayScreen(this, packet); break;
                    case PacketType.Audio: room.RelayAudio(this, packet); break;
                    case PacketType.MediaState: room.UpdateMediaState(this, Messages.ParseMediaState(packet.Body)); break;
                    case PacketType.SubscribeCameras: room.UpdateSubscriptions(this, Messages.ParseIdList(packet.Body)); break;
                    case PacketType.Chat: room.RelayChat(this, packet); break;
                    case PacketType.Ping:
                        var pong = new PacketBuilder(PacketType.Pong, 8).WriteBytes(packet.Body).ToPacket();
                        Send(pong);
                        pong.Release();
                        break;
                    case PacketType.Pong: break;
                    default:
                        Log.Warn($"#{Id} sent unexpected packet type {packet.Type}; ignoring.");
                        break;
                }
            }
            finally
            {
                packet.Release();
            }
        }
    }

    private async Task SendLoopAsync(CancellationToken ct)
    {
        try
        {
            while (true)
            {
                var packet = await Queue.DequeueAsync(ct).ConfigureAwait(false);
                if (packet is null) return;
                try
                {
                    using var writeTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    writeTimeout.CancelAfter(_server.Options.WriteTimeout);
                    await _stream.WriteAsync(packet.Memory, writeTimeout.Token).ConfigureAwait(false);
                    Interlocked.Add(ref _server.BytesOut, packet.Length);
                }
                finally
                {
                    packet.Release();
                }
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or SocketException or ObjectDisposedException)
        {
            Disconnect();
        }
    }

    private async Task WatchdogAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
        try
        {
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                var idle = Stopwatch.GetElapsedTime(Volatile.Read(ref _lastReceive));
                if (idle > _server.Options.IdleTimeout)
                {
                    Log.Warn($"#{Id} '{DisplayName}' timed out after {idle.TotalSeconds:F0}s of silence.");
                    Disconnect();
                    return;
                }
            }
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>A dropped screen delta leaves this receiver's picture stale; ask the sharer for a full frame.</summary>
    private void OnPacketDropped(PooledPacket packet)
    {
        if (packet.Type == PacketType.ScreenFrame) Room?.RequestKeyFrame(packet.SourceId);
    }
}
