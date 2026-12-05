using Parallel.Client.Pages;
using Parallel.Client.Views;

namespace Parallel.Client;

public partial class App : Application
{
    private static Window? _window;
    private static Label? _titleLabel;

    public App()
    {
        InitializeComponent();
    }

    protected override Window CreateWindow(IActivationState? activationState)
    {
        // Size the window to ~90% of the main display (in device-independent units), capped at 1400x900.
        var display = DeviceDisplay.Current.MainDisplayInfo;
        double density = display.Density > 0 ? display.Density : 1;
        double width = Math.Min(1400, display.Width / density * 0.9);
        double height = Math.Min(900, display.Height / density * 0.85);

        var splash = new SplashPage();
        var window = new Window(splash)
        {
            Title = "Parallel",
            Width = width,
            Height = height,
            MinimumWidth = 900,
            MinimumHeight = 560,
        };
        _window = window;

        splash.Loaded += async (_, _) =>
        {
            await splash.PlayAsync();
            // The dark title bar goes on after the (white) splash, together with the app's dark pages.
            if (DeviceInfo.Platform == DevicePlatform.WinUI) window.TitleBar = CreateTitleBar();
            window.Page = new NavigationPage(new LobbyPage())
            {
                BarBackgroundColor = Theme.Background,
                BarTextColor = Colors.White,
            };
        };
        return window;
    }

    /// <summary>Shows <paramref name="title"/> in the custom title bar (Windows) and the taskbar.</summary>
    public static void SetWindowTitle(string title)
    {
        if (_window != null) _window.Title = title;
        if (_titleLabel != null) _titleLabel.Text = title;
    }

    /// <summary>Windows: a black title bar with the logo and a large bold title, as in the meeting design.</summary>
    private static TitleBar CreateTitleBar()
    {
        _titleLabel = new Label
        {
            Text = _window?.Title ?? "Parallel",
            TextColor = Colors.White,
            FontSize = 20,
            FontAttributes = FontAttributes.Bold,
            VerticalOptions = LayoutOptions.Center,
        };
        var leading = new HorizontalStackLayout
        {
            Spacing = 10,
            Padding = new Thickness(12, 0, 0, 0),
            InputTransparent = true,
            Children =
            {
                new Image { Source = "parallel_logo.png", WidthRequest = 26, HeightRequest = 26, VerticalOptions = LayoutOptions.Center },
                _titleLabel,
            },
        };
        var titleBar = new TitleBar
        {
            BackgroundColor = Theme.Background,
            ForegroundColor = Colors.White,
            HeightRequest = 44,
            LeadingContent = leading,
        };
        // The logo and title are decoration: keep them part of the drag area.
        titleBar.PassthroughElements.Remove(leading);
        return titleBar;
    }
}
