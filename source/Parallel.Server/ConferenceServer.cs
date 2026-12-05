using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;

namespace Parallel.Server;

public sealed class ConferenceServer
{
    private readonly ServerOptions _options;
    private readonly ConcurrentDictionary<string, Room> _rooms = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _roomGate = new();
    private int _nextParticipantId;

    internal long BytesIn;
    internal long BytesOut;

    public ConferenceServer(ServerOptions options) => _options = options;

    public ServerOptions Options => _options;

    /// <summary>Open rooms right now.</summary>
    public int RoomCount => _rooms.Count;

    /// <summary>Participants across all rooms right now.</summary>
    public int ParticipantCount => _rooms.Values.Sum(r => r.Count);

    /// <summary>Total bytes received and sent since start (for throughput displays).</summary>
    public (long In, long Out) Traffic => (Interlocked.Read(ref BytesIn), Interlocked.Read(ref BytesOut));

    private readonly TaskCompletionSource<IPEndPoint> _started = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>The bound endpoint (useful with port 0).</summary>
    public IPEndPoint? LocalEndPoint { get; private set; }

    /// <summary>Completes once the listener is accepting connections.</summary>
    public Task<IPEndPoint> Started => _started.Task;

    public async Task RunAsync(CancellationToken ct)
    {
        var listener = new TcpListener(new IPEndPoint(_options.BindAddress, _options.Port));
        listener.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        listener.Start(backlog: 512);
        LocalEndPoint = (IPEndPoint)listener.LocalEndpoint;
        _started.TrySetResult(LocalEndPoint);
        Log.Info($"Listening on {LocalEndPoint} (max active speakers per room: {_options.MaxActiveSpeakers}). Press Ctrl+C to stop.");

        _ = ReportStatsAsync(ct);

        try
        {
            while (!ct.IsCancellationRequested)
            {
                var socket = await listener.AcceptSocketAsync(ct).ConfigureAwait(false);
                ConfigureSocket(socket);
                int id = Interlocked.Increment(ref _nextParticipantId);
                var session = new ClientSession(this, socket, id);
                _ = session.RunAsync(ct);
            }
        }
        finally
        {
            listener.Stop();
        }
    }

    private static void ConfigureSocket(Socket socket)
    {
        socket.NoDelay = true;                       // latency over throughput for small audio packets
        socket.SendBufferSize = 1024 * 1024;
        socket.ReceiveBufferSize = 1024 * 1024;
        socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
    }

    internal Room JoinRoom(string roomId, ClientSession session)
    {
        // The lock makes "get or create, then join" atomic against "leave, then remove if empty".
        lock (_roomGate)
        {
            var room = _rooms.GetOrAdd(roomId, id => new Room(id, _options.MaxActiveSpeakers));
            room.Join(session);
            if (room.Count == 1) Log.Info($"Room '{roomId}' opened.");
            return room;
        }
    }

    internal void LeaveRoom(Room room, ClientSession session)
    {
        lock (_roomGate)
        {
            room.Leave(session);
            if (room.Count == 0 && _rooms.TryRemove(new KeyValuePair<string, Room>(room.Id, room)))
            {
                room.Dispose();
                Log.Info($"Room '{room.Id}' closed (empty).");
            }
        }
    }

    private async Task ReportStatsAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
        long lastIn = 0, lastOut = 0;
        try
        {
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                long inNow = Interlocked.Read(ref BytesIn), outNow = Interlocked.Read(ref BytesOut);
                double inMbps = (inNow - lastIn) * 8 / 30.0 / 1_000_000, outMbps = (outNow - lastOut) * 8 / 30.0 / 1_000_000;
                lastIn = inNow; lastOut = outNow;
                int participants = _rooms.Values.Sum(r => r.Count);
                Log.Info($"Stats: {_rooms.Count} room(s), {participants} participant(s), in {inMbps:F1} Mbit/s, out {outMbps:F1} Mbit/s");
            }
        }
        catch (OperationCanceledException) { }
    }
}
