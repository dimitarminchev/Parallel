namespace Parallel.Shared.Protocol;

public sealed record ParticipantInfo(int Id, string DisplayName, MediaFlags Flags);

public sealed record HelloMessage(int ProtocolVersion, string RoomId, string DisplayName);

public sealed record WelcomeMessage(int YourId, string RoomId, IReadOnlyList<ParticipantInfo> Participants);

/// <summary>Builders and parsers for the control messages. Media bodies live in their own codecs.</summary>
public static class Messages
{
    public static PooledPacket Hello(string roomId, string displayName) =>
        new PacketBuilder(PacketType.Hello)
            .WriteInt32(ProtocolConstants.ProtocolVersion)
            .WriteString(roomId)
            .WriteString(displayName)
            .ToPacket();

    public static HelloMessage ParseHello(ReadOnlySpan<byte> body)
    {
        var r = new BodyReader(body);
        return new HelloMessage(r.ReadInt32(), r.ReadString(), r.ReadString());
    }

    public static PooledPacket Welcome(int yourId, string roomId, IReadOnlyCollection<ParticipantInfo> participants)
    {
        var b = new PacketBuilder(PacketType.Welcome, 64 + participants.Count * 32)
            .WriteInt32(yourId)
            .WriteString(roomId)
            .WriteInt32(participants.Count);
        foreach (var p in participants) WriteParticipant(b, p);
        return b.ToPacket();
    }

    public static WelcomeMessage ParseWelcome(ReadOnlySpan<byte> body)
    {
        var r = new BodyReader(body);
        int yourId = r.ReadInt32();
        string room = r.ReadString();
        int count = r.ReadInt32();
        var list = new List<ParticipantInfo>(count);
        for (int i = 0; i < count; i++) list.Add(ReadParticipant(ref r));
        return new WelcomeMessage(yourId, room, list);
    }

    public static PooledPacket ParticipantJoined(ParticipantInfo p)
    {
        var b = new PacketBuilder(PacketType.ParticipantJoined);
        WriteParticipant(b, p);
        return b.ToPacket(p.Id);
    }

    public static ParticipantInfo ParseParticipantJoined(ReadOnlySpan<byte> body)
    {
        var r = new BodyReader(body);
        return ReadParticipant(ref r);
    }

    public static PooledPacket ParticipantLeft(int id) => new PacketBuilder(PacketType.ParticipantLeft, 0).ToPacket(id);

    public static PooledPacket MediaState(MediaFlags flags, int sourceId = 0) =>
        new PacketBuilder(PacketType.MediaState, 1).WriteByte((byte)flags).ToPacket(sourceId);

    public static MediaFlags ParseMediaState(ReadOnlySpan<byte> body) => body.Length > 0 ? (MediaFlags)body[0] : MediaFlags.None;

    public static PooledPacket IdList(PacketType type, IReadOnlyCollection<int> ids)
    {
        var b = new PacketBuilder(type, 4 + ids.Count * 4).WriteInt32(ids.Count);
        foreach (var id in ids) b.WriteInt32(id);
        return b.ToPacket();
    }

    public static int[] ParseIdList(ReadOnlySpan<byte> body)
    {
        var r = new BodyReader(body);
        int count = r.ReadInt32();
        if (count < 0 || count * 4 > r.Remaining) throw new InvalidDataException("Bad id list.");
        var ids = new int[count];
        for (int i = 0; i < count; i++) ids[i] = r.ReadInt32();
        return ids;
    }

    public static PooledPacket KeyFrameRequest() => new PacketBuilder(PacketType.KeyFrameRequest, 0).ToPacket();

    public static PooledPacket Text(PacketType type, string text, int sourceId = 0) =>
        new PacketBuilder(type).WriteString(text).ToPacket(sourceId);

    public static string ParseText(ReadOnlySpan<byte> body) => new BodyReader(body).ReadString();

    public static PooledPacket Ping(long timestamp) => new PacketBuilder(PacketType.Ping, 8).WriteInt64(timestamp).ToPacket();

    public static PooledPacket Pong(long timestamp) => new PacketBuilder(PacketType.Pong, 8).WriteInt64(timestamp).ToPacket();

    private static void WriteParticipant(PacketBuilder b, ParticipantInfo p) =>
        b.WriteInt32(p.Id).WriteString(p.DisplayName).WriteByte((byte)p.Flags);

    private static ParticipantInfo ReadParticipant(ref BodyReader r) =>
        new(r.ReadInt32(), r.ReadString(), (MediaFlags)r.ReadByte());
}
