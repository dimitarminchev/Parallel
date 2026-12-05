using Parallel.Shared.Protocol;

namespace Parallel.Tests;

/// <summary>Every control message survives a build → parse round trip with the right header.</summary>
public class MessagesTests
{
    [Fact]
    public void Hello_carries_protocol_version_room_and_name()
    {
        var p = Messages.Hello("Team Room", "Ada");
        Assert.Equal(PacketType.Hello, p.Type);
        Assert.Equal(new HelloMessage(ProtocolConstants.ProtocolVersion, "Team Room", "Ada"), Messages.ParseHello(p.Body));
        p.Release();
    }

    [Fact]
    public void Welcome_with_no_participants_round_trips()
    {
        var p = Messages.Welcome(42, "r", []);
        var w = Messages.ParseWelcome(p.Body);
        Assert.Equal((42, "r"), (w.YourId, w.RoomId));
        Assert.Empty(w.Participants);
        p.Release();
    }

    [Fact]
    public void Welcome_keeps_participant_order_flags_and_unicode_names()
    {
        ParticipantInfo[] people =
        [
            new(1, "Ada", MediaFlags.Microphone),
            new(2, "Grace", MediaFlags.Camera | MediaFlags.ScreenShare | MediaFlags.Recording),
            new(3, "Снежана 😀", MediaFlags.None),
        ];
        var p = Messages.Welcome(9, "room", people);
        Assert.Equal(people, Messages.ParseWelcome(p.Body).Participants);
        p.Release();
    }

    [Fact]
    public void ParticipantJoined_is_stamped_with_the_participant_id()
    {
        var info = new ParticipantInfo(17, "Linus", MediaFlags.Camera);
        var p = Messages.ParticipantJoined(info);
        Assert.Equal((PacketType.ParticipantJoined, 17), (p.Type, p.SourceId));
        Assert.Equal(info, Messages.ParseParticipantJoined(p.Body));
        p.Release();
    }

    [Fact]
    public void ParticipantLeft_has_an_empty_body_and_the_source_id()
    {
        var p = Messages.ParticipantLeft(5);
        Assert.Equal((PacketType.ParticipantLeft, 5, 0), (p.Type, p.SourceId, p.BodyLength));
        p.Release();
    }

    [Theory]
    [InlineData(MediaFlags.None)]
    [InlineData(MediaFlags.Microphone | MediaFlags.Camera)]
    [InlineData(MediaFlags.Microphone | MediaFlags.Camera | MediaFlags.ScreenShare | MediaFlags.Recording)]
    public void MediaState_round_trips(MediaFlags flags)
    {
        var p = Messages.MediaState(flags, sourceId: 3);
        Assert.Equal((PacketType.MediaState, 3), (p.Type, p.SourceId));
        Assert.Equal(flags, Messages.ParseMediaState(p.Body));
        p.Release();
    }

    [Fact]
    public void Empty_media_state_body_means_none() => Assert.Equal(MediaFlags.None, Messages.ParseMediaState([]));

    [Theory]
    [InlineData(PacketType.SubscribeCameras)]
    [InlineData(PacketType.ActiveSpeakers)]
    public void IdList_round_trips(PacketType type)
    {
        var p = Messages.IdList(type, [4, 8, 15, 16, 23, 42]);
        Assert.Equal(type, p.Type);
        Assert.Equal([4, 8, 15, 16, 23, 42], Messages.ParseIdList(p.Body));
        p.Release();
    }

    [Theory]
    [InlineData(1000)]   // more ids than the body holds
    [InlineData(-1)]
    public void IdList_with_a_bad_count_is_rejected(int count)
    {
        var p = new PacketBuilder(PacketType.ActiveSpeakers).WriteInt32(count).WriteInt32(1).ToPacket();
        try { Assert.Throws<InvalidDataException>(() => Messages.ParseIdList(p.Body)); }
        finally { p.Release(); }
    }

    [Theory]
    [InlineData(PacketType.Chat, "Hello, everyone!")]
    [InlineData(PacketType.Error, "Room id must be 1-64 characters.")]
    [InlineData(PacketType.Chat, "")]
    public void Text_round_trips(PacketType type, string text)
    {
        var p = Messages.Text(type, text, sourceId: 2);
        Assert.Equal((type, 2), (p.Type, p.SourceId));
        Assert.Equal(text, Messages.ParseText(p.Body));
        p.Release();
    }

    [Fact]
    public void Ping_and_pong_carry_the_timestamp()
    {
        var ping = Messages.Ping(123456789);
        var pong = Messages.Pong(987654321);
        Assert.Equal((PacketType.Ping, PacketType.Pong), (ping.Type, pong.Type));
        Assert.Equal(123456789, new BodyReader(ping.Body).ReadInt64());
        Assert.Equal(987654321, new BodyReader(pong.Body).ReadInt64());
        ping.Release();
        pong.Release();
    }

    [Fact]
    public void KeyFrameRequest_is_an_empty_control_packet()
    {
        var p = Messages.KeyFrameRequest();
        Assert.Equal((PacketType.KeyFrameRequest, 0), (p.Type, p.BodyLength));
        p.Release();
    }

    [Theory]
    [InlineData(PacketType.Audio, SendLane.Audio)]
    [InlineData(PacketType.ScreenFrame, SendLane.Screen)]
    [InlineData(PacketType.CameraFrame, SendLane.Camera)]
    [InlineData(PacketType.Chat, SendLane.Control)]
    [InlineData(PacketType.KeyFrameRequest, SendLane.Control)]
    [InlineData(PacketType.MediaState, SendLane.Control)]
    public void Packets_use_the_expected_send_lane(PacketType type, SendLane lane) =>
        Assert.Equal(lane, ProtocolConstants.LaneOf(type));

    [Fact]
    public void Audio_format_is_20ms_of_16kHz_mono_pcm16()
    {
        Assert.Equal(320, AudioFormat.SamplesPerFrame);
        Assert.Equal(640, AudioFormat.BytesPerFrame);
    }
}
