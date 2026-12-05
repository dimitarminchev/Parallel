using Parallel.Shared.Protocol;

namespace Parallel.Shared.Networking;

/// <summary>
/// Multi-lane send queue. Lanes are drained strictly by priority (control first, camera last).
/// Each lane has a capacity; when full, the oldest packet in that lane is dropped (and reported),
/// so a slow receiver never stalls the sender or grows memory without bound.
/// </summary>
public sealed class OutboundQueue
{
    private readonly object _lock = new();
    private readonly Queue<PooledPacket>[] _lanes;
    private readonly int[] _capacities;
    private readonly SemaphoreSlim _signal = new(0);
    private bool _completed;

    /// <summary>Raised (outside the lock) for each packet dropped because its lane was full.</summary>
    public event Action<PooledPacket>? PacketDropped;

    public OutboundQueue(int controlCapacity, int audioCapacity, int screenCapacity, int cameraCapacity)
    {
        _capacities = [controlCapacity, audioCapacity, screenCapacity, cameraCapacity];
        _lanes = [new(), new(), new(), new()];
    }

    public int CountInLane(SendLane lane)
    {
        lock (_lock) return _lanes[(int)lane].Count;
    }

    /// <summary>Takes ownership of one reference of <paramref name="packet"/>.</summary>
    public void Enqueue(PooledPacket packet, SendLane lane)
    {
        PooledPacket? dropped = null;
        bool signal = false;
        lock (_lock)
        {
            if (_completed)
            {
                packet.Release();
                return;
            }
            var queue = _lanes[(int)lane];
            if (queue.Count >= _capacities[(int)lane])
            {
                dropped = queue.Dequeue();   // drop-oldest: item count unchanged, no signal
            }
            else
            {
                signal = true;
            }
            queue.Enqueue(packet);
        }

        if (signal) _signal.Release();
        if (dropped != null)
        {
            try { PacketDropped?.Invoke(dropped); }
            finally { dropped.Release(); }
        }
    }

    /// <summary>Waits for the next packet by priority. Returns null once completed.</summary>
    public async ValueTask<PooledPacket?> DequeueAsync(CancellationToken ct)
    {
        await _signal.WaitAsync(ct).ConfigureAwait(false);
        lock (_lock)
        {
            foreach (var lane in _lanes)
            {
                if (lane.Count > 0) return lane.Dequeue();
            }
        }
        return null;   // only reached after Complete()
    }

    /// <summary>Stops accepting packets and releases everything still queued.</summary>
    public void Complete()
    {
        List<PooledPacket> pending = new();
        lock (_lock)
        {
            if (_completed) return;
            _completed = true;
            foreach (var lane in _lanes)
            {
                while (lane.Count > 0) pending.Add(lane.Dequeue());
            }
        }
        foreach (var p in pending) p.Release();
        _signal.Release(1);
    }
}
