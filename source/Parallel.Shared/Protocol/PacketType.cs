namespace Parallel.Shared.Protocol;

/// <summary>
/// Every message on the wire starts with a 9-byte header:
/// [int32 bodyLength][byte type][int32 sourceId] followed by the body.
/// Clients send sourceId = 0; the server stamps the real participant id before relaying.
/// </summary>
public enum PacketType : byte
{
    // ---- Session / control ----
    Hello = 1,              // C->S  : protocolVersion, roomId, displayName
    Welcome = 2,            // S->C  : yourId, roomId, participants[]
    ParticipantJoined = 3,  // S->C  : participant
    ParticipantLeft = 4,    // S->C  : (source = participant that left)
    MediaState = 5,         // C->S->C : MediaFlags byte
    SubscribeCameras = 6,   // C->S  : list of participant ids whose camera this client wants
    ActiveSpeakers = 7,     // S->C  : list of participant ids currently forwarded as audio
    KeyFrameRequest = 8,    // S->C  : ask a screen sharer to send a full frame
    Chat = 9,               // C->S->C : utf8 text
    Ping = 10,
    Pong = 11,
    Error = 12,             // S->C  : utf8 text, connection closes afterwards

    // ---- Media (server relays the body unchanged) ----
    CameraFrame = 32,       // int64 ts, uint16 w, uint16 h, jpeg bytes
    ScreenFrame = 33,       // see ScreenFrameCodec
    Audio = 34,             // int64 ts, byte level, pcm16 mono samples
}

[Flags]
public enum MediaFlags : byte
{
    None = 0,
    Microphone = 1,
    Camera = 2,
    ScreenShare = 4,
    Recording = 8,
}

/// <summary>Priority lanes for outbound queues. Lower value = sent first.</summary>
public enum SendLane
{
    Control = 0,
    Audio = 1,
    Screen = 2,
    Camera = 3,
}

public static class ProtocolConstants
{
    public const int ProtocolVersion = 1;
    public const int HeaderSize = 9;

    /// <summary>Upper bound for a single packet body (a 4K keyframe at high quality fits comfortably).</summary>
    public const int MaxBodySize = 32 * 1024 * 1024;

    public static SendLane LaneOf(PacketType type) => type switch
    {
        PacketType.Audio => SendLane.Audio,
        PacketType.ScreenFrame => SendLane.Screen,
        PacketType.CameraFrame => SendLane.Camera,
        _ => SendLane.Control,
    };
}

/// <summary>Fixed audio format used end to end: 16 kHz, mono, signed 16-bit PCM, 20 ms packets.</summary>
public static class AudioFormat
{
    public const int SampleRate = 16000;
    public const int Channels = 1;
    public const int BitsPerSample = 16;
    public const int FrameMilliseconds = 20;
    public const int SamplesPerFrame = SampleRate * FrameMilliseconds / 1000;   // 320
    public const int BytesPerFrame = SamplesPerFrame * BitsPerSample / 8;       // 640
}
