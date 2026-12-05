using Microsoft.Maui.Controls.Shapes;

namespace Parallel.Client.Views;

/// <summary>A colored circle with a white icon and a caption underneath (the meeting control bar style).</summary>
public sealed class RoundButton : ContentView
{
    private readonly Border _circle;
    private readonly Image _icon;
    private readonly Label _label;
    private string _iconSource;
    private Color _color;
    private bool _hover;

    public event EventHandler? Clicked;

    public RoundButton(string icon, string text, Color color, double size = 54)
    {
        _iconSource = icon;
        _color = color;
        _icon = new Image
        {
            Source = icon,
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions = LayoutOptions.Center,
            InputTransparent = true,
        };
        _circle = new Border
        {
            StrokeThickness = 0,
            StrokeShape = new Ellipse(),
            HorizontalOptions = LayoutOptions.Center,
            Content = _icon,
        };
        _label = new Label
        {
            Text = text,
            TextColor = Theme.Text,
            FontSize = 15,
            HorizontalOptions = LayoutOptions.Center,
            HorizontalTextAlignment = TextAlignment.Center,
            LineBreakMode = LineBreakMode.NoWrap,
        };
        Content = new VerticalStackLayout { Spacing = 4, Children = { _circle, _label } };
        SetSize(size, 15);
        ApplyColor();
        SemanticProperties.SetDescription(this, text);

        var tap = new TapGestureRecognizer();
        tap.Tapped += (_, _) => { if (IsEnabled) Clicked?.Invoke(this, EventArgs.Empty); };
        GestureRecognizers.Add(tap);

        var pointer = new PointerGestureRecognizer();
        pointer.PointerEntered += (_, _) => { _hover = true; ApplyColor(); };
        pointer.PointerExited += (_, _) => { _hover = false; _circle.Scale = 1; ApplyColor(); };
        pointer.PointerPressed += (_, _) => { if (IsEnabled) _circle.Scale = 0.93; };
        pointer.PointerReleased += (_, _) => _circle.Scale = 1;
        GestureRecognizers.Add(pointer);
    }

    /// <summary>Circle diameter and caption size (smaller on phones).</summary>
    public void SetSize(double size, double fontSize)
    {
        _circle.WidthRequest = _circle.HeightRequest = size;
        _icon.WidthRequest = _icon.HeightRequest = Math.Round(size * 0.46);
        _label.FontSize = fontSize;
        MinimumWidthRequest = size + 12;
    }

    public void Update(string icon, string text, Color color)
    {
        if (_iconSource != icon) { _iconSource = icon; _icon.Source = icon; }
        _label.Text = text;
        SemanticProperties.SetDescription(this, text);
        _color = color;
        ApplyColor();
    }

    protected override void OnPropertyChanged(string? propertyName = null)
    {
        base.OnPropertyChanged(propertyName);
        if (propertyName == nameof(IsEnabled))
        {
            Opacity = IsEnabled ? 1 : 0.5;
            if (_circle != null) ApplyColor();
        }
    }

    private void ApplyColor() =>
        _circle.BackgroundColor = _hover && IsEnabled ? _color.AddLuminosity(0.07f) : _color;
}
