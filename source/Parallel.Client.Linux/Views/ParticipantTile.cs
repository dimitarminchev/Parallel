using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Parallel.Client.Session;
using Parallel.Shared.Protocol;

namespace Parallel.Client.Linux.Views;

/// <summary>
/// Media-state icons for one participant: microphone (white when on, red slashed when muted), camera,
/// screen share and recording.
/// </summary>
public sealed class StatusIcons : StackPanel
{
    private readonly Image _mic, _camera, _screen, _recording;
    private Participant? _participant;

    public StatusIcons(double size = 16)
    {
        Orientation = Orientation.Horizontal;
        Spacing = 8;
        VerticalAlignment = VerticalAlignment.Center;
        _mic = Icon(size, "st_mic_off");
        _camera = Icon(size, "st_cam");
        _screen = Icon(size, "st_screen");
        _recording = Icon(size, "st_rec");
        Children.AddRange([_mic, _camera, _screen, _recording]);
    }

    public Participant? Participant
    {
        get => _participant;
        set
        {
            if (_participant != null) _participant.PropertyChanged -= OnParticipantChanged;
            _participant = value;
            if (_participant != null) _participant.PropertyChanged += OnParticipantChanged;
            Update();
        }
    }

    private void OnParticipantChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(Session.Participant.Flags)) Dispatcher.UIThread.Post(Update);
    }

    private void Update()
    {
        var flags = _participant?.Flags ?? MediaFlags.None;
        _mic.Source = Icons.Get(flags.HasFlag(MediaFlags.Microphone) ? "st_mic" : "st_mic_off");
        _mic.IsVisible = _participant != null;
        _camera.IsVisible = flags.HasFlag(MediaFlags.Camera);
        _screen.IsVisible = flags.HasFlag(MediaFlags.ScreenShare);
        _recording.IsVisible = flags.HasFlag(MediaFlags.Recording);
    }

    private static Image Icon(double size, string name) => new()
    {
        Source = Icons.Get(name),
        Width = size,
        Height = size,
        VerticalAlignment = VerticalAlignment.Center,
    };
}

/// <summary>A participant's video tile: camera (or initials), a name chip with media icons, and a speaking highlight.</summary>
public sealed class ParticipantTile : Border
{
    private readonly Participant _participant;
    private readonly VideoView _video;
    private readonly StatusIcons _status;

    public ParticipantTile(Participant participant)
    {
        _participant = participant;
        _video = new VideoView { Source = participant.Camera, Initials = participant.Initials, Fill = true };
        _status = new StatusIcons(15) { Spacing = 6, Participant = participant };

        var chip = new Border
        {
            Background = Palette.Overlay,
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(10, 4),
            Margin = new Thickness(8),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Bottom,
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 10,
                Children =
                {
                    new TextBlock { Text = participant.Title, Foreground = Palette.Text, FontSize = 14, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis },
                    _status,
                },
            },
        };

        BorderThickness = new Thickness(2);
        CornerRadius = new CornerRadius(8);
        ClipToBounds = true;
        Child = new Panel { Children = { _video, chip } };
        Update();
        participant.PropertyChanged += OnParticipantChanged;
    }

    private void OnParticipantChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(Participant.IsSpeaking)) Dispatcher.UIThread.Post(Update);
    }

    private void Update() => BorderBrush = _participant.IsSpeaking ? Palette.Speaking : Brushes.Transparent;

    public void Detach()
    {
        _participant.PropertyChanged -= OnParticipantChanged;
        _status.Participant = null;
        _video.Detach();
    }
}
