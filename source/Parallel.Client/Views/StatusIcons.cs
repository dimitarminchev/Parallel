using System.ComponentModel;
using Parallel.Client.Session;
using Parallel.Shared.Protocol;

namespace Parallel.Client.Views;

/// <summary>
/// Small media-state icons for the <see cref="Participant"/> in BindingContext:
/// microphone (white when on, red slashed when muted), camera, screen share and recording.
/// </summary>
public sealed class StatusIcons : HorizontalStackLayout
{
    private readonly Image _mic, _camera, _screen, _recording;
    private Participant? _participant;

    public StatusIcons(double size = 16)
    {
        Spacing = 8;
        VerticalOptions = LayoutOptions.Center;
        _mic = Icon(size, "st_mic_off.png");
        _camera = Icon(size, "st_cam.png");
        _screen = Icon(size, "st_screen.png");
        _recording = Icon(size, "st_rec.png");
        Children.Add(_mic);
        Children.Add(_camera);
        Children.Add(_screen);
        Children.Add(_recording);
    }

    protected override void OnBindingContextChanged()
    {
        base.OnBindingContextChanged();
        if (_participant != null) _participant.PropertyChanged -= OnParticipantChanged;
        _participant = BindingContext as Participant;
        if (_participant != null) _participant.PropertyChanged += OnParticipantChanged;
        Update();
    }

    private void OnParticipantChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(Participant.Flags)) Dispatcher.Dispatch(Update);
    }

    private void Update()
    {
        var flags = _participant?.Flags ?? MediaFlags.None;
        var mic = flags.HasFlag(MediaFlags.Microphone) ? "st_mic.png" : "st_mic_off.png";
        if ((_mic.Source as FileImageSource)?.File != mic) _mic.Source = mic;
        _mic.IsVisible = _participant != null;
        _camera.IsVisible = flags.HasFlag(MediaFlags.Camera);
        _screen.IsVisible = flags.HasFlag(MediaFlags.ScreenShare);
        _recording.IsVisible = flags.HasFlag(MediaFlags.Recording);
    }

    private static Image Icon(double size, string source) => new()
    {
        Source = source,
        WidthRequest = size,
        HeightRequest = size,
        VerticalOptions = LayoutOptions.Center,
    };
}
