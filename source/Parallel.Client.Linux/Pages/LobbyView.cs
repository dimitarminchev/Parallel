using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Parallel.Client.Capture;
using Parallel.Client.Linux.Views;
using Parallel.Client.Session;

namespace Parallel.Client.Linux.Pages;

/// <summary>Connection details, devices and quality settings before joining a meeting.</summary>
public sealed class LobbyView : UserControl
{
    private static readonly int[] CameraHeights = [360, 540, 720, 1080];
    private static readonly int[] ScreenRates = [15, 30, 60];
    private static readonly (int Height, int Fps)[] RecordingModes = [(720, 15), (720, 30), (1080, 30)];

    private readonly MainWindow _window;
    private readonly ClientSettings _settings = ClientSettings.Load();

    private readonly TextBox _host = Field("Server address");
    private readonly TextBox _port = Field("Port");
    private readonly TextBox _room = Field("Meeting room");
    private readonly TextBox _name = Field("Your name");
    private readonly ComboBox _camera = Picker("Camera");
    private readonly ComboBox _microphone = Picker("Microphone");
    private readonly ComboBox _cameraQuality = Picker("Camera quality");
    private readonly ComboBox _screenFps = Picker("Screen share frame rate");
    private readonly ComboBox _recording = Picker("Recording quality");
    private readonly Button _join = new()
    {
        Content = "Join meeting",
        FontWeight = FontWeight.Bold,
        FontSize = 16,
        Height = 50,
        CornerRadius = new CornerRadius(25),
        Background = Palette.Accent,
        Foreground = Brushes.White,
        HorizontalAlignment = HorizontalAlignment.Stretch,
        HorizontalContentAlignment = HorizontalAlignment.Center,
        VerticalContentAlignment = VerticalAlignment.Center,
        IsDefault = true,
    };
    private readonly TextBlock _status = new() { Foreground = Palette.Danger, HorizontalAlignment = HorizontalAlignment.Center, TextWrapping = TextWrapping.Wrap };
    private readonly ProgressBar _busy = new() { IsIndeterminate = true, IsVisible = false };

    private IReadOnlyList<CaptureDevice> _cameras = [];

    public LobbyView(MainWindow window)
    {
        _window = window;
        _host.Text = _settings.Host;
        _port.Text = _settings.Port.ToString();
        _room.Text = _settings.Room;
        _name.Text = _settings.DisplayName;

        _cameraQuality.ItemsSource = CameraHeights.Select(h => $"{h}p").ToList();
        _cameraQuality.SelectedIndex = Math.Max(0, Array.IndexOf(CameraHeights, _settings.CameraHeight));
        _screenFps.ItemsSource = ScreenRates.Select(f => $"{f} fps · native resolution").ToList();
        _screenFps.SelectedIndex = Math.Max(0, Array.IndexOf(ScreenRates, _settings.ScreenFps));
        _recording.ItemsSource = RecordingModes.Select(m => $"{m.Height}p · {m.Fps} fps").ToList();
        _recording.SelectedIndex = Math.Max(0, Array.IndexOf(RecordingModes, (_settings.RecordingHeight, _settings.RecordingFps)));

        _join.Click += async (_, _) => await JoinAsync();

        Bitmap logo;
        using (var stream = AssetLoader.Open(new Uri("avares://Parallel.Client/Assets/logo.png"))) logo = new Bitmap(stream);

        var serverRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,110"), ColumnSpacing = 10 };
        serverRow.Children.Add(_host);
        Grid.SetColumn(_port, 1);
        serverRow.Children.Add(_port);

        var form = new StackPanel
        {
            Spacing = 10,
            Margin = new Thickness(36, 28),
            Children =
            {
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 12,
                    Children =
                    {
                        new Image { Source = logo, Width = 44, Height = 44, VerticalAlignment = VerticalAlignment.Center },
                        new TextBlock { Text = "Parallel", FontSize = 30, FontWeight = FontWeight.Bold, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center },
                    },
                },
                new TextBlock { Text = "Screen sharing at native resolution, camera, recording. Self-hosted over TCP.", Foreground = Palette.TextMuted, TextWrapping = TextWrapping.Wrap },
                Section("Server"),
                serverRow,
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
                new Border { Height = 8 },
                _join,
                _busy,
                _status,
            },
        };

        Content = new ScrollViewer
        {
            Content = new Border
            {
                Background = Palette.Panel,
                CornerRadius = new CornerRadius(12),
                MaxWidth = 560,
                Margin = new Thickness(24, 32),
                VerticalAlignment = VerticalAlignment.Center,
                Child = form,
            },
        };

        AttachedToVisualTree += async (_, _) =>
        {
            _join.IsEnabled = true;
            await LoadDevicesAsync();
        };
    }

    private async Task LoadDevicesAsync()
    {
        try
        {
            await using var camera = MediaPlatform.CreateCamera();
            _cameras = await camera.GetDevicesAsync();
            _camera.ItemsSource = _cameras.Select(c => c.Name).ToList();
            int index = _cameras.ToList().FindIndex(c => c.Id == _settings.CameraDeviceId);
            _camera.SelectedIndex = _cameras.Count == 0 ? -1 : Math.Max(0, index);
            if (_cameras.Count == 0) _camera.PlaceholderText = "No camera found";
        }
        catch (Exception ex)
        {
            _camera.PlaceholderText = $"Camera unavailable: {ex.Message}";
        }

        try
        {
            // pactl may take a moment: keep the UI responsive.
            var mics = await Task.Run(MediaPlatform.GetMicrophones);
            _microphone.ItemsSource = mics.ToList();
            _microphone.SelectedIndex = mics.Count == 0 ? -1 : Math.Clamp(_settings.MicrophoneIndex, 0, mics.Count - 1);
            if (mics.Count == 0) _microphone.PlaceholderText = "No microphone found";
        }
        catch (Exception ex)
        {
            _microphone.PlaceholderText = $"Microphone unavailable: {ex.Message}";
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
        _busy.IsVisible = true;
        try
        {
            var session = await MeetingSession.JoinAsync(_settings, AvaloniaUiDispatcher.Instance, CancellationToken.None);
            _window.ShowMeeting(session);
        }
        catch (Exception ex)
        {
            _status.Text = $"Could not join: {ex.Message}";
            _join.IsEnabled = true;
        }
        finally
        {
            _busy.IsVisible = false;
        }
    }

    private static TextBox Field(string placeholder) => new()
    {
        PlaceholderText = placeholder,
        Foreground = Brushes.White,
        FontSize = 15,
    };

    private static ComboBox Picker(string placeholder) => new()
    {
        PlaceholderText = placeholder,
        HorizontalAlignment = HorizontalAlignment.Stretch,
        FontSize = 15,
    };

    private static TextBlock Section(string text) => new()
    {
        Text = text.ToUpperInvariant(),
        FontSize = 12,
        FontWeight = FontWeight.Bold,
        Foreground = Palette.TextMuted,
        Margin = new Thickness(0, 12, 0, 0),
    };
}
