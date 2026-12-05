using SkiaSharp;
using Parallel.Client.Media;
using Parallel.Client.Session;
using Parallel.Shared.Protocol;

namespace Parallel.Tests;

/// <summary>Participant / ChatMessage view models and the VideoSource frame hand-off.</summary>
public class ClientModelTests
{
    [Theory]
    [InlineData("Dimitar Minchev", "DM")]
    [InlineData("ada", "A")]
    [InlineData("Grace Brewster Murray Hopper", "GH")]
    [InlineData("  spaced   out  ", "SO")]
    [InlineData("", "?")]
    public void Initials_come_from_the_first_and_last_name(string name, string expected) =>
        Assert.Equal(expected, Participant.CreateLocal(1, name).Initials);

    [Fact]
    public void Local_participant_is_marked_you_and_owns_local_video_sources()
    {
        var me = Participant.CreateLocal(5, "Ada");
        Assert.Equal("Ada (you)", me.Title);
        Assert.True(me.IsLocal);
        Assert.Null(me.Media);
        Assert.NotNull(me.Camera);
        Assert.NotNull(me.Screen);
    }

    [Fact]
    public void Remote_participant_gets_decoders()
    {
        var other = Participant.CreateRemote(new ParticipantInfo(7, "Grace", MediaFlags.Camera));
        Assert.Equal(("Grace", MediaFlags.Camera), (other.Title, other.Flags));
        Assert.NotNull(other.Media);
        Assert.Same(other.Media!.Camera, other.Camera);
        Assert.Same(other.Media.Screen, other.Screen);
        other.Media.Dispose();
    }

    [Fact]
    public void Changing_flags_notifies_the_derived_properties_once()
    {
        var p = Participant.CreateLocal(1, "Ada");
        var changed = new List<string?>();
        p.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        p.Flags = MediaFlags.ScreenShare | MediaFlags.Recording;
        Assert.True(p.IsSharing);
        Assert.True(p.IsRecording);
        Assert.Equal([nameof(Participant.Flags), nameof(Participant.IsSharing), nameof(Participant.IsRecording)], changed);

        changed.Clear();
        p.Flags = MediaFlags.ScreenShare | MediaFlags.Recording;   // same value
        Assert.Empty(changed);
    }

    [Fact]
    public void Speaking_notifies_only_on_change()
    {
        var p = Participant.CreateLocal(1, "Ada");
        int count = 0;
        p.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(Participant.IsSpeaking)) count++; };
        p.IsSpeaking = true;
        p.IsSpeaking = true;
        p.IsSpeaking = false;
        Assert.Equal(2, count);
    }

    [Fact]
    public void Chat_header_shows_the_sender_and_time()
    {
        var message = new ChatMessage("Dimitar Minchev", "Hello", new DateTime(2026, 12, 5, 11, 57, 0), IsLocal: true);
        Assert.Equal("Dimitar Minchev  ·  11:57", message.Header);
    }

    internal static SKImage Image(int w = 4, int h = 4, SKColor? color = null)
    {
        using var bitmap = new SKBitmap(w, h);
        bitmap.Erase(color ?? SKColors.Red);
        return SKImage.FromBitmap(bitmap);
    }

    [Fact]
    public void Video_source_publishes_and_clears_frames()
    {
        var source = new VideoSource();
        int changes = 0;
        source.FrameChanged += () => changes++;
        Assert.False(source.HasFrame);
        Assert.Null(source.Acquire());

        source.Publish(Image());
        Assert.True(source.HasFrame);
        source.Clear();
        Assert.False(source.HasFrame);
        source.Clear();                    // nothing left: no event
        Assert.Equal(2, changes);
    }

    [Fact]
    public void Acquired_frame_survives_being_replaced()
    {
        var source = new VideoSource();
        source.Publish(Image(8, 6));
        var held = source.Acquire()!;
        source.Publish(Image(2, 2));       // drops the source's reference to the first frame

        Assert.Equal(8, held.Image.Width); // still readable through our own reference
        using (var pixels = held.Image.PeekPixels()) Assert.NotNull(pixels);
        held.Release();

        var latest = source.Acquire()!;
        Assert.Equal(2, latest.Image.Width);
        latest.Release();
    }
}
