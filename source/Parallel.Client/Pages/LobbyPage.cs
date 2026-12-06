using Parallel.Client.Audio;
using Parallel.Client.Capture;
using Microsoft.Maui.Controls.Shapes;
using Parallel.Client.Session;
using Parallel.Client.Views;

namespace Parallel.Client.Pages;

/// <summary>Connection details, devices and quality settings before joining a meeting.</summary>
public sealed class LobbyPage : ContentPage
{
    private readonly ClientSettings _settings = ClientSettings.Load();

    private readonly Entry _host = new() { Placeholder = "Server address" };
    private readonly Entry _port = new() { Placeholder = "Port", Keyboard = Keyboard.Numeric };
    private readonly Entry _room = new() { Placeholder = "Meeting room" };
    private readonly Entry _name = new() { Placeholder = "Your name" };
    private readonly Picker _camera = new() { Title = "Camera" };
    private readonly Picker _microphone = new() { Title = "Microphone" };
    private readonly Picker _cameraQuality = new() { Title = "Camera quality" };
    private readonly Picker _screenFps = new() { Title = "Screen share frame rate" };
    private readonly Picker _recording = new() { Title = "Recording quality" };
    private readonly Button _join = new()
    {
        Text = "Join meeting", FontAttributes = FontAttributes.Bold, FontSize = 16, HeightRequest = 50,
        CornerRadius = 25, BackgroundColor = Theme.Accent, TextColor = Colors.White,
    };
    private readonly Label _status = new() { TextColor = Theme.Danger, HorizontalTextAlignment = TextAlignment.Center };
    private readonly ActivityIndicator _busy = new() { IsRunning = false, IsVisible = false };

    private static readonly int[] CameraHeights = [360, 540, 720, 1080];
    private static readonly int[] ScreenRates = [15, 30, 60];
    private static readonly (int Height, int Fps)[] RecordingModes = [(720, 15), (720, 30), (1080, 30)];

    private IReadOnlyList<CaptureDevice> _cameras = [];

    public LobbyPage()
    {
        Title = "Parallel";
        NavigationPage.SetHasNavigationBar(this, false);
        BackgroundColor = Theme.Background;

        _host.Text = _settings.Host;
        _port.Text = _settings.Port.ToString();
        _room.Text = _settings.Room;
        _name.Text = _settings.DisplayName;

        foreach (var entry in new[] { _host, _port, _room, _name })
        {
            entry.TextColor = Colors.White;
            entry.PlaceholderColor = Theme.Placeholder;
        }
        foreach (var picker in new[] { _camera, _microphone, _cameraQuality, _screenFps, _recording })
        {
            picker.TextColor = Colors.White;
            picker.TitleColor = Theme.TextMuted;
        }

        _cameraQuality.ItemsSource = CameraHeights.Select(h => $"{h}p").ToList();
        _cameraQuality.SelectedIndex = Math.Max(0, Array.IndexOf(CameraHeights, _settings.CameraHeight));
        _screenFps.ItemsSource = ScreenRates.Select(f => $"{f} fps · native resolution").ToList();
        _screenFps.SelectedIndex = Math.Max(0, Array.IndexOf(ScreenRates, _settings.ScreenFps));
        _recording.ItemsSource = RecordingModes.Select(m => $"{m.Height}p · {m.Fps} fps").ToList();
        _recording.SelectedIndex = Math.Max(0, Array.IndexOf(RecordingModes, (_settings.RecordingHeight, _settings.RecordingFps)));

        _join.Clicked += async (_, _) => await JoinAsync();
        _name.Completed += async (_, _) => await JoinAsync();

        var form = new VerticalStackLayout
        {
            Spacing = 10,
            Padding = new Thickness(DeviceInfo.Idiom == DeviceIdiom.Phone ? 20 : 36, 28),
            Children =
            {
                new HorizontalStackLayout
                {
                    Spacing = 12,
                    Children =
                    {
                        new Image { Source = "parallel_logo.png", WidthRequest = 44, HeightRequest = 44, VerticalOptions = LayoutOptions.Center },
                        new Label { Text = "Parallel", FontSize = 30, FontAttributes = FontAttributes.Bold, TextColor = Colors.White, VerticalOptions = LayoutOptions.Center },
                    },
                },
                new Label { Text = "Screen sharing at native resolution, camera, recording. Self-hosted over TCP.", TextColor = Theme.TextMuted },
                Section("Server"),
                new Grid
                {
                    ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(110) },
                    ColumnSpacing = 10,
                    Children = { _host, Col(_port, 1) },
                },
                ServerHint(),
                Section("Meeting"),
                _room,
                _name,
                Section("Devices"),
                _camera,
                _microphone,
                Section("Quality"),
                _cameraQuality,
                _screenFps,
                _recording,
                new BoxView { HeightRequest = 8, Color = Colors.Transparent },
                _join,
                _busy,
                _status,
            },
        };

        bool phone = DeviceInfo.Idiom == DeviceIdiom.Phone;
        var card = new Border
        {
            BackgroundColor = Theme.Panel,
            StrokeThickness = 0,
            StrokeShape = new RoundRectangle { CornerRadius = phone ? 0 : 12 },
            MaximumWidthRequest = 560,
            Margin = phone ? 0 : new Thickness(24, 32),
            VerticalOptions = LayoutOptions.Center,
            Content = form,
        };
        Content = new ScrollView { Content = card };
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        App.SetWindowTitle("Parallel");
        _join.IsEnabled = true;
        await LoadDevicesAsync();
    }

    private async Task LoadDevicesAsync()
    {
        try
        {
            await using var camera = MediaPlatform.CreateCamera();
            _cameras = await camera.GetDevicesAsync();
            _camera.ItemsSource = _cameras.Select(c => c.Name).ToList();
            var index = _cameras.ToList().FindIndex(c => c.Id == _settings.CameraDeviceId);
            _camera.SelectedIndex = _cameras.Count == 0 ? -1 : Math.Max(0, index);
            if (_cameras.Count == 0) _camera.Title = "No camera found";
        }
        catch (Exception ex)
        {
            _camera.Title = $"Camera unavailable: {ex.Message}";
        }

        try
        {
            var mics = MediaPlatform.GetMicrophones();
            _microphone.ItemsSource = mics.ToList();
            _microphone.SelectedIndex = mics.Count == 0 ? -1 : Math.Clamp(_settings.MicrophoneIndex, 0, mics.Count - 1);
            if (mics.Count == 0) _microphone.Title = "No microphone found";
        }
        catch (Exception ex)
        {
            _microphone.Title = $"Microphone unavailable: {ex.Message}";
        }
    }

    private async Task JoinAsync()
    {
        if (!_join.IsEnabled) return;
        _status.Text = "";

        if (string.IsNullOrWhiteSpace(_host.Text) || !int.TryParse(_port.Text, out int port) || port is <= 0 or > 65535)
        {
            _status.Text = "Enter a valid server address and port.";
            return;
        }
        if (string.IsNullOrWhiteSpace(_room.Text) || string.IsNullOrWhiteSpace(_name.Text))
        {
            _status.Text = "Enter a room and your name.";
            return;
        }

        _settings.Host = _host.Text.Trim();
        _settings.Port = port;
        _settings.Room = _room.Text.Trim();
        _settings.DisplayName = _name.Text.Trim();
        _settings.CameraDeviceId = _camera.SelectedIndex >= 0 && _camera.SelectedIndex < _cameras.Count ? _cameras[_camera.SelectedIndex].Id : null;
        _settings.MicrophoneIndex = Math.Max(0, _microphone.SelectedIndex);
        _settings.CameraHeight = CameraHeights[Math.Max(0, _cameraQuality.SelectedIndex)];
        _settings.ScreenFps = ScreenRates[Math.Max(0, _screenFps.SelectedIndex)];
        var mode = RecordingModes[Math.Max(0, _recording.SelectedIndex)];
        _settings.RecordingHeight = mode.Height;
        _settings.RecordingFps = mode.Fps;
        _settings.Save();

        _join.IsEnabled = false;
        _busy.IsVisible = _busy.IsRunning = true;
        try
        {
            var session = await MeetingSession.JoinAsync(_settings, new MauiUiDispatcher(Dispatcher), CancellationToken.None);
            await Navigation.PushAsync(new MeetingPage(session));
        }
        catch (Exception ex)
        {
            _status.Text = $"Could not join: {ex.Message}";
            _join.IsEnabled = true;
        }
        finally
        {
            _busy.IsVisible = _busy.IsRunning = false;
        }
    }

    /// <summary>On a phone, 127.0.0.1 is the phone itself, so explain what address to use.</summary>
    private static View ServerHint() => new Label
    {
        IsVisible = DeviceInfo.Platform == DevicePlatform.Android,
        FontSize = 12,
        TextColor = Theme.TextMuted,
        Text = DeviceInfo.DeviceType == DeviceType.Virtual
            ? "Emulator: use 10.0.2.2 to reach the server on this PC."
            : "Use the server PC's Wi-Fi/LAN address (run ipconfig on it), e.g. 192.168.1.20.",
    };

    private static Label Section(string text) => new()
    {
        Text = text.ToUpperInvariant(),
        FontSize = 12,
        FontAttributes = FontAttributes.Bold,
        TextColor = Theme.TextMuted,
        Margin = new Thickness(0, 12, 0, 0),
    };

    private static View Col(View view, int column)
    {
        Grid.SetColumn(view, column);
        return view;
    }
}
