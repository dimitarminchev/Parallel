using System.ComponentModel;
using Microsoft.Maui.Controls.Shapes;
using Parallel.Client.Session;

namespace Parallel.Client.Views;

/// <summary>A participant's video tile: camera (or initials), a name chip with media icons, and a speaking highlight.</summary>
public sealed class ParticipantTile : ContentView
{
    private readonly Participant _participant;
    private readonly VideoView _video;
    private readonly Border _border;
    private readonly StatusIcons _status;

    public ParticipantTile(Participant participant)
    {
        _participant = participant;
        _video = new VideoView { Source = participant.Camera, Initials = participant.Initials, Fill = true };
        _status = new StatusIcons(15) { BindingContext = participant, Spacing = 6 };

        var chip = new Border
        {
            BackgroundColor = Theme.Overlay,
            StrokeThickness = 0,
            StrokeShape = new RoundRectangle { CornerRadius = 4 },
            Padding = new Thickness(10, 4),
            Margin = new Thickness(8),
            HorizontalOptions = LayoutOptions.Start,
            VerticalOptions = LayoutOptions.End,
            Content = new HorizontalStackLayout
            {
                Spacing = 10,
                Children =
                {
                    new Label
                    {
                        Text = participant.Title,
                        TextColor = Theme.Text,
                        FontSize = 14,
                        VerticalOptions = LayoutOptions.Center,
                        LineBreakMode = LineBreakMode.TailTruncation,
                    },
                    _status,
                },
            },
        };

        _border = new Border
        {
            StrokeThickness = 2,
            StrokeShape = new RoundRectangle { CornerRadius = 8 },
            Padding = 0,
            Content = new Grid { Children = { _video, chip } },
        };
        Content = _border;

        Update();
        participant.PropertyChanged += OnParticipantChanged;
    }

    private void OnParticipantChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(Participant.IsSpeaking)) Dispatcher.Dispatch(Update);
    }

    private void Update() => _border.Stroke = _participant.IsSpeaking ? Theme.Speaking : Colors.Transparent;

    public void Detach()
    {
        _participant.PropertyChanged -= OnParticipantChanged;
        _status.BindingContext = null;
        _video.Detach();
    }
}
