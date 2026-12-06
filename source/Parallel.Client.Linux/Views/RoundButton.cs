using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace Parallel.Client.Linux.Views;

/// <summary>A colored circle with a white icon and a caption underneath (the meeting control bar style).</summary>
public sealed class RoundButton : StackPanel
{
    private readonly Border _circle;
    private readonly Image _icon;
    private readonly TextBlock _label;
    private IBrush _color;
    private bool _hover, _pressed;

    public event EventHandler? Clicked;

    public RoundButton(string icon, string text, IBrush color, double size = 54)
    {
        _color = color;
        Spacing = 4;
        Cursor = new Cursor(StandardCursorType.Hand);
        Background = Brushes.Transparent;   // the whole area, caption included, is clickable
        _icon = new Image { Source = Icons.Get(icon), Width = Math.Round(size * 0.46), Height = Math.Round(size * 0.46) };
        _circle = new Border
        {
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(size / 2),
            HorizontalAlignment = HorizontalAlignment.Center,
            Child = _icon,
        };
        _label = new TextBlock { Text = text, Foreground = Palette.Text, FontSize = 15, HorizontalAlignment = HorizontalAlignment.Center };
        Children.Add(_circle);
        Children.Add(_label);
        MinWidth = size + 12;
        ToolTip.SetTip(this, text);
        ApplyColor();
    }

    public void Update(string icon, string text, IBrush color)
    {
        _icon.Source = Icons.Get(icon);
        _label.Text = text;
        ToolTip.SetTip(this, text);
        _color = color;
        ApplyColor();
    }

    protected override void OnPointerEntered(PointerEventArgs e) { base.OnPointerEntered(e); _hover = true; ApplyColor(); }
    protected override void OnPointerExited(PointerEventArgs e) { base.OnPointerExited(e); _hover = _pressed = false; ApplyColor(); }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!IsEffectivelyEnabled || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        _pressed = true;
        ApplyColor();
        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        bool click = _pressed && _hover && IsEffectivelyEnabled;
        _pressed = false;
        ApplyColor();
        if (click) Clicked?.Invoke(this, EventArgs.Empty);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsEnabledProperty)
        {
            Opacity = IsEnabled ? 1 : 0.5;
            if (_circle != null) ApplyColor();
        }
    }

    private void ApplyColor()
    {
        _circle.Background = _hover && IsEnabled ? Palette.Lighter(_color) : _color;
        _circle.RenderTransform = _pressed ? new ScaleTransform(0.93, 0.93) : null;
    }
}
