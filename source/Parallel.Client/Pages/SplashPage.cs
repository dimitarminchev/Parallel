namespace Parallel.Client.Pages;

/// <summary>
/// Startup splash: the Parallel logo fades in, then the app continues to the lobby.
/// (MAUI's native splash screen is not shown on Windows, so the app draws its own.)
/// </summary>
public sealed class SplashPage : ContentPage
{
    private readonly Image _logo;
    private readonly VerticalStackLayout _text;

    public SplashPage()
    {
        BackgroundColor = Colors.White;
        _logo = new Image { Source = "parallel_logo.png", WidthRequest = 200, HeightRequest = 200, Opacity = 0, Scale = 0.85 };
        _text = new VerticalStackLayout
        {
            Opacity = 0,
            Spacing = 4,
            Children =
            {
                new Label { Text = "Parallel", FontSize = 40, FontAttributes = FontAttributes.Bold, TextColor = Color.FromArgb("#111827"), HorizontalTextAlignment = TextAlignment.Center },
                new Label { Text = "Meet, share and record, side by side", FontSize = 15, TextColor = Color.FromArgb("#6B7280"), HorizontalTextAlignment = TextAlignment.Center },
            },
        };
        Content = new VerticalStackLayout
        {
            Spacing = 24,
            VerticalOptions = LayoutOptions.Center,
            HorizontalOptions = LayoutOptions.Center,
            Children = { _logo, _text },
        };
    }

    /// <summary>Plays the intro and completes when the app should move on.</summary>
    public async Task PlayAsync()
    {
        await Task.WhenAll(_logo.FadeToAsync(1, 450, Easing.CubicOut), _logo.ScaleToAsync(1, 600, Easing.CubicOut));
        await _text.FadeToAsync(1, 300);
        await Task.Delay(900);
        await Task.WhenAll(_logo.FadeToAsync(0, 250), _text.FadeToAsync(0, 250));
    }
}
