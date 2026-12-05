using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Diagnostics;
using Parallel.Shared.Protocol;

namespace Parallel.Server;

/// <summary>
/// A meeting room acting as a selective forwarding unit (SFU):
/// camera video goes only to participants that subscribed to it (the tiles they can see),
/// audio only from the N loudest speakers, and screen frames to everyone.
/// That keeps per-client bandwidth bounded no matter how many people join.
/// </summary>
public sealed class Room : IDisposable
{
    private const int SpeakerThreshold = 6;               // level 0-255; below this counts as silence
    private static readonly TimeSpan SpeakerHold = TimeSpan.FromMilliseconds(1200);
    private static readonly TimeSpan KeyFrameInterval = TimeSpan.FromMilliseconds(750);

    private readonly ConcurrentDictionary<int, ClientSession> _members = new();
    private readonly object _membershipGate = new();

    // Reverse subscription index: camera source id -> sessions that want it.
    private readonly object _subscriptionGate = new();
    private readonly Dictionary<int, HashSet<ClientSession>> _subscribers = new();
    private readonly Dictionary<ClientSession, int[]> _subscriptionsBySession = new();
    private readonly ConcurrentDictionary<int, ClientSession[]> _subscriberSnapshot = new();

    private readonly int _maxSpeakers;
    private readonly object _speakerGate = new();
    private ImmutableHashSet<int> _activeSpeakers = ImmutableHashSet<int>.Empty;
    private readonly Timer _speakerTimer;

    private readonly ConcurrentDictionary<int, long> _lastKeyFrameRequest = new();

    public Room(string id, int maxSpeakers)
    {
        Id = id;
        _maxSpeakers = maxSpeakers;
        _speakerTimer = new Timer(_ => RecomputeSpeakers(), null, 300, 300);
    }

    public string Id { get; }
    public int Count => _members.Count;

    // ------------------------------------------------------------------ membership

    public void Join(ClientSession session)
    {
        lock (_membershipGate)
        {
            var others = _members.Values.Select(m => m.Info).ToList();
            _members[session.Id] = session;

            var welcome = Messages.Welcome(session.Id, Id, others);
            session.Send(welcome);
            welcome.Release();

            var speakers = Messages.IdList(PacketType.ActiveSpeakers, _activeSpeakers);
            session.Send(speakers);
            speakers.Release();

            var joined = Messages.ParticipantJoined(session.Info);
            BroadcastExcept(joined, session.Id);
            joined.Release();
        }

        // The newcomer needs a full picture of every screen currently being shared.
        foreach (var member in _members.Values)
        {
            if (member.Flags.HasFlag(MediaFlags.ScreenShare)) RequestKeyFrame(member.Id, force: true);
        }
    }

    public void Leave(ClientSession session)
    {
        lock (_membershipGate)
        {
            if (!_members.TryRemove(session.Id, out _)) return;
            var left = Messages.ParticipantLeft(session.Id);
            BroadcastExcept(left, session.Id);
            left.Release();
        }

        lock (_subscriptionGate)
        {
            // Remove as subscriber...
            if (_subscriptionsBySession.Remove(session, out var ids))
            {
                foreach (var source in ids)
                {
                    if (_subscribers.TryGetValue(source, out var set)) { set.Remove(session); PublishSnapshot(source); }
                }
            }
            // ...and as camera source.
            _subscribers.Remove(session.Id);
            _subscriberSnapshot.TryRemove(session.Id, out _);
        }

        lock (_speakerGate)
        {
            if (_activeSpeakers.Contains(session.Id))
            {
                _activeSpeakers = _activeSpeakers.Remove(session.Id);
                BroadcastSpeakers(_activeSpeakers);
            }
        }
        _lastKeyFrameRequest.TryRemove(session.Id, out _);
    }

    // ------------------------------------------------------------------ control

    public void UpdateMediaState(ClientSession session, MediaFlags flags)
    {
        var previous = session.Flags;
        session.Flags = flags;
        var packet = Messages.MediaState(flags, session.Id);
        BroadcastExcept(packet, session.Id);
        packet.Release();

        if (flags.HasFlag(MediaFlags.ScreenShare) && !previous.HasFlag(MediaFlags.ScreenShare))
            Log.Info($"#{session.Id} '{session.DisplayName}' started screen sharing in '{Id}'");
    }

    public void UpdateSubscriptions(ClientSession session, int[] requested)
    {
        // Bound the request so a client cannot make the server fan out every camera to it.
        var ids = requested.Where(id => id != session.Id).Distinct().Take(64).ToArray();
        lock (_subscriptionGate)
        {
            var previous = _subscriptionsBySession.GetValueOrDefault(session) ?? [];
            foreach (var source in previous.Except(ids))
            {
                if (_subscribers.TryGetValue(source, out var set)) { set.Remove(session); PublishSnapshot(source); }
            }
            foreach (var source in ids.Except(previous))
            {
                if (!_members.ContainsKey(source)) continue;
                if (!_subscribers.TryGetValue(source, out var set)) _subscribers[source] = set = new HashSet<ClientSession>();
                set.Add(session);
                PublishSnapshot(source);
            }
            _subscriptionsBySession[session] = ids;
        }
    }

    private void PublishSnapshot(int source)
    {
        if (_subscribers.TryGetValue(source, out var set) && set.Count > 0)
            _subscriberSnapshot[source] = set.ToArray();
        else
            _subscriberSnapshot.TryRemove(source, out _);
    }

    public void RelayChat(ClientSession session, PooledPacket packet)
    {
        if (packet.BodyLength > 8 * 1024) return;
        BroadcastExcept(packet, session.Id);
    }

    public void RequestKeyFrame(int sharerId, bool force = false)
    {
        long now = Stopwatch.GetTimestamp();
        if (!force && _lastKeyFrameRequest.TryGetValue(sharerId, out var last) && Stopwatch.GetElapsedTime(last, now) < KeyFrameInterval)
            return;
        _lastKeyFrameRequest[sharerId] = now;

        if (_members.TryGetValue(sharerId, out var sharer))
        {
            var request = Messages.KeyFrameRequest();
            sharer.Send(request);
            request.Release();
        }
    }

    // ------------------------------------------------------------------ media relay

    public void RelayCamera(ClientSession sender, PooledPacket packet)
    {
        if (!_subscriberSnapshot.TryGetValue(sender.Id, out var subscribers)) return;
        foreach (var s in subscribers) s.Send(packet);
    }

    public void RelayScreen(ClientSession sender, PooledPacket packet) => BroadcastExcept(packet, sender.Id);

    public void RelayAudio(ClientSession sender, PooledPacket packet)
    {
        int level = AudioCodec.PeekLevel(packet.Body);
        // Fast-attack / slow-release envelope so a speaker does not flicker in and out between words.
        int smoothed = level > sender.AudioLevel ? level : (sender.AudioLevel * 7 + level) / 8;
        sender.AudioLevel = smoothed;
        if (level >= SpeakerThreshold) Volatile.Write(ref sender.LastAudioTimestamp, Stopwatch.GetTimestamp());

        var speakers = _activeSpeakers;
        if (!speakers.Contains(sender.Id))
        {
            if (level < SpeakerThreshold) return;
            lock (_speakerGate)
            {
                speakers = _activeSpeakers;
                if (!speakers.Contains(sender.Id))
                {
                    if (speakers.Count >= _maxSpeakers) return;   // the periodic re-rank may let them in
                    _activeSpeakers = speakers = speakers.Add(sender.Id);
                    BroadcastSpeakers(speakers);
                }
            }
        }
        BroadcastExcept(packet, sender.Id);
    }

    private void RecomputeSpeakers()
    {
        try
        {
            long now = Stopwatch.GetTimestamp();
            var ranked = _members.Values
                .Where(m => Stopwatch.GetElapsedTime(Volatile.Read(ref m.LastAudioTimestamp), now) < SpeakerHold)
                .OrderByDescending(m => m.AudioLevel)
                .Take(_maxSpeakers)
                .Select(m => m.Id)
                .ToImmutableHashSet();

            lock (_speakerGate)
            {
                if (ranked.SetEquals(_activeSpeakers)) return;
                _activeSpeakers = ranked;
                BroadcastSpeakers(ranked);
            }
        }
        catch (Exception ex)
        {
            Log.Error($"Speaker ranking failed in '{Id}': {ex.Message}");
        }
    }

    private void BroadcastSpeakers(ImmutableHashSet<int> speakers)
    {
        var packet = Messages.IdList(PacketType.ActiveSpeakers, speakers);
        BroadcastExcept(packet, exceptId: 0);
        packet.Release();
    }

    private void BroadcastExcept(PooledPacket packet, int exceptId)
    {
        foreach (var member in _members.Values)
        {
            if (member.Id != exceptId) member.Send(packet);
        }
    }

    public void Dispose() => _speakerTimer.Dispose();
}
