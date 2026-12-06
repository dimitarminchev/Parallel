using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Parallel.Client.Capture;
using Parallel.Client.Linux.Views;
using Parallel.Client.Session;

namespace Parallel.Client.Linux.Pages;

/// <summary>The meeting: video stage/grid, participant list, chat and the control bar (the desktop layout of the MAUI app).</summary>
public sealed class MeetingView : UserControl
{
    private readonly MainWindow _window;
    private readonly MeetingSession _session;
    private readonly Grid _videoArea = new() { Margin = new Thickness(4, 0, 0, 0) };
    private readonly List<ParticipantTile> _tiles = new();
    private VideoView? _stage;

    private readonly RoundButton _micButton = new("ic_mic_off", "Unmute", Palette.Inactive);
    private readonly RoundButton _cameraButton = new("ic_videocam_off", "Camera", Palette.Inactive);
    private readonly RoundButton _shareButton = new("ic_screen", "Screen", Palette.Accent);
    private readonly RoundButton _recordButton = new("ic_record", "Record", Palette.Accent);
    private readonly RoundButton _leaveButton = new("ic_call_end", "Leave", Palette.Danger);
    private readonly Button _prevPage = PagerButton("ic_prev", "Previous page");
    private readonly Button _nextPage = PagerButton("ic_next", "Next page");
    private readonly TextBlock _pageLabel = new() { Foreground = Palette.Text, FontSize = 16, FontWeight = FontWeight.Bold, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _stats = new() { Foreground = Palette.TextSubtle, FontSize = 13, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _banner = new() { Foreground = Brushes.White, FontWeight = FontWeight.Bold, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly Border _bannerBox;
    private readonly TextBlock _participantsHeader = Header("");
    private readonly ScrollViewer _chatScroll;
    private readonly TextBox _chatEntry = new()
    {
        PlaceholderText = "Message everyone",
        Foreground = Palette.Text,
        FontSize = 15,
        VerticalAlignment = VerticalAlignment.Center,
    };
    private bool _leaving;

    public MeetingView(MainWindow window, MeetingSession session)
    {
        _window = window;
        _session = session;

        _bannerBox = new Border
        {
            IsVisible = false,
            Background = Palette.Recording,
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(16, 8),
            Child = _banner,
        };

        var participantList = new ItemsControl
        {
            ItemsSource = _session.Participants,
            ItemTemplate = new FuncDataTemplate<Participant>((participant, _) =>
            {
                var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8, Margin = new Thickness(0, 6) };
                row.Children.Add(new TextBlock { Text = participant.Title, Foreground = Palette.Text, FontSize = 15, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
                var state = new StatusIcons(17) { Participant = participant, HorizontalAlignment = HorizontalAlignment.Right };
                state.DetachedFromVisualTree += (_, _) => state.Participant = null;
                Grid.SetColumn(state, 1);
                row.Children.Add(state);
                return row;
            }),
        };

        var chatList = new ItemsControl
        {
            ItemsSource = _session.Chat,
            ItemTemplate = new FuncDataTemplate<ChatMessage>((message, _) => new StackPanel
            {
                Margin = new Thickness(0, 6),
                Spacing = 2,
                Children =
                {
                    new TextBlock { Text = message.Header, Foreground = Palette.TextMuted, FontSize = 12 },
                    new SelectableTextBlock { Text = message.Text, Foreground = Palette.Text, FontSize = 15, TextWrapping = TextWrapping.Wrap },
                },
            }),
        };
        _chatScroll = new ScrollViewer { Content = chatList };

        _session.LayoutChanged += RebuildLayout;
        _session.PropertyChanged += OnSessionChanged;
        _session.Ended += reason => _ = OnEndedAsync(reason);
        _session.Participants.CollectionChanged += (_, _) => UpdateHeaders();
        _session.Chat.CollectionChanged += (_, _) => Dispatcher.UIThread.Post(_chatScroll.ScrollToEnd, DispatcherPriority.Background);

        _micButton.Clicked += (_, _) => Run(_session.ToggleMicrophoneAsync);
        _cameraButton.Clicked += (_, _) => Run(_session.ToggleCameraAsync);
        _shareButton.Clicked += (_, _) => Run(ToggleShareAsync);
        _recordButton.Clicked += (_, _) => Run(ToggleRecordingAsync);
        _leaveButton.Clicked += (_, _) => Leave();
        _prevPage.Click += (_, _) => _session.PreviousPage();
        _nextPage.Click += (_, _) => _session.NextPage();
        _chatEntry.KeyDown += (_, e) => { if (e.Key == Key.Enter) { SendChat(); e.Handled = true; } };

        var sendButton = new RoundButton("ic_chat", "Send", Palette.Success, 50);
        sendButton.Clicked += (_, _) => SendChat();
        var chatInput = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 10 };
        chatInput.Children.Add(_chatEntry);
        Grid.SetColumn(sendButton, 1);
        chatInput.Children.Add(sendButton);

        var chatHeader = Header("Chat");
        chatHeader.Margin = new Thickness(0, 12, 0, 4);
        var side = new Grid { RowDefinitions = new RowDefinitions("Auto,2*,Auto,3*,Auto"), RowSpacing = 4 };
        Place(side, _participantsHeader, 0);
        Place(side, new ScrollViewer { Content = participantList }, 1);
        Place(side, chatHeader, 2);
        Place(side, _chatScroll, 3);
        Place(side, chatInput, 4);
        var sidePanel = Card(side, 8, new Thickness(18, 16, 14, 12));

        var controls = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 22,
            HorizontalAlignment = HorizontalAlignment.Center,
            Children = { _micButton, _cameraButton, _shareButton, _recordButton, _leaveButton },
        };
        var pager = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { _prevPage, _pageLabel, _nextPage },
        };
        var toolbarGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,*") };
        toolbarGrid.Children.Add(_stats);
        Grid.SetColumn(controls, 1);
        toolbarGrid.Children.Add(controls);
        Grid.SetColumn(pager, 2);
        toolbarGrid.Children.Add(pager);
        var toolbar = Card(toolbarGrid, 44, new Thickness(28, 12, 44, 10));

        var root = new Grid
        {
            Margin = new Thickness(12, 8, 12, 12),
            ColumnSpacing = 24,
            RowSpacing = 16,
            RowDefinitions = new RowDefinitions("Auto,*,Auto"),
            ColumnDefinitions = new ColumnDefinitions("*,320"),
        };
        Place(root, _bannerBox, 0, 0, 2);
        Place(root, _videoArea, 1, 0);
        Place(root, sidePanel, 1, 1);
        Place(root, toolbar, 2, 0, 2);
        Content = root;

        RebuildLayout();
        UpdateButtons();
        UpdateHeaders();
    }

    // ------------------------------------------------------------------ layout

    /// <summary>Rebuilds the stage and tiles for the current page.</summary>
    private void RebuildLayout()
    {
        foreach (var tile in _tiles) tile.Detach();
        _tiles.Clear();
        _stage?.Detach();
        _stage = null;
        _videoArea.Children.Clear();
        _videoArea.RowDefinitions.Clear();
        _videoArea.ColumnDefinitions.Clear();

        var visible = _session.VisibleParticipants;
        var sharer = _session.ScreenSharer;
        const double spacing = 16;

        if (sharer != null)
        {
            // Stage + filmstrip.
            _videoArea.RowSpacing = spacing;
            _videoArea.ColumnSpacing = 0;
            _videoArea.RowDefinitions = new RowDefinitions("*,150");
            _stage = new VideoView { Source = sharer.Screen, Fill = false, EmptyText = $"Waiting for {sharer.DisplayName}'s screen…" };
            var stageLabel = new Border
            {
                Background = Palette.Overlay,
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(10, 4),
                Margin = new Thickness(8),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                Child = new TextBlock { Text = $"{sharer.DisplayName} is presenting", Foreground = Palette.Text, FontSize = 14 },
            };
            Place(_videoArea, new Border { CornerRadius = new CornerRadius(8), ClipToBounds = true, Child = new Panel { Children = { _stage, stageLabel } } }, 0);

            var strip = new Grid { ColumnSpacing = spacing };
            for (int i = 0; i < visible.Count; i++)
            {
                strip.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
                Place(strip, CreateTile(visible[i]), 0, i);
            }
            Place(_videoArea, strip, 1);
        }
        else
        {
            int count = Math.Max(1, visible.Count);
            int cols = (int)Math.Ceiling(Math.Sqrt(count));
            int rows = (int)Math.Ceiling(count / (double)cols);
            for (int c = 0; c < cols; c++) _videoArea.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
            for (int r = 0; r < rows; r++) _videoArea.RowDefinitions.Add(new RowDefinition(GridLength.Star));
            _videoArea.ColumnSpacing = _videoArea.RowSpacing = spacing;
            for (int i = 0; i < visible.Count; i++) Place(_videoArea, CreateTile(visible[i]), i / cols, i % cols);
        }

        _pageLabel.Text = $"Page {_session.PageIndex + 1} / {_session.PageCount}";
        _prevPage.IsEnabled = _session.PageIndex > 0;
        _nextPage.IsEnabled = _session.PageIndex < _session.PageCount - 1;
        UpdateHeaders();
    }

    private ParticipantTile CreateTile(Participant participant)
    {
        var tile = new ParticipantTile(participant);
        _tiles.Add(tile);
        return tile;
    }

    private void UpdateHeaders()
    {
        _participantsHeader.Text = $"Participants ({_session.Participants.Count})";
        var recorders = _session.Participants.Where(p => p.IsRecording).Select(p => p.IsLocal ? "You are" : $"{p.DisplayName} is").ToList();
        _bannerBox.IsVisible = recorders.Count > 0;
        _banner.Text = recorders.Count > 0 ? $"● {string.Join(", ", recorders)} recording this meeting" : "";
    }

    private void OnSessionChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MeetingSession.StatsText)) _stats.Text = _session.StatsText;
        else UpdateButtons();
    }

    /// <summary>Mic and camera are blue while on and grey (slashed icon) while off; share and record turn into stop actions.</summary>
    private void UpdateButtons()
    {
        _micButton.Update(
            _session.IsMicrophoneOn ? "ic_mic" : "ic_mic_off",
            _session.IsMicrophoneOn ? "Mute" : "Unmute",
            _session.IsMicrophoneOn ? Palette.Accent : Palette.Inactive);
        _cameraButton.Update(
            _session.IsCameraOn ? "ic_videocam" : "ic_videocam_off",
            _session.IsCameraOn ? "Stop video" : "Camera",
            _session.IsCameraOn ? Palette.Accent : Palette.Inactive);
        _shareButton.Update(
            _session.IsSharingScreen ? "ic_screen_stop" : "ic_screen",
            _session.IsSharingScreen ? "Stop share" : "Screen",
            Palette.Accent);
        _recordButton.Update(
            _session.IsRecording ? "ic_stop" : "ic_record",
            _session.IsRecording ? "Stop rec" : "Record",
            _session.IsRecording ? Palette.Danger : Palette.Accent);
        UpdateHeaders();
    }

    // ------------------------------------------------------------------ actions

    private async Task ToggleShareAsync()
    {
        if (_session.IsSharingScreen)
        {
            _session.StopScreenShare();
            return;
        }

        var monitors = MeetingSession.GetMonitors();
        if (monitors.Count == 0) throw new InvalidOperationException("No display found.");
        var monitor = monitors[0];
        if (monitors.Count > 1)
        {
            int index = await Dialogs.ChooseAsync(_window, "Share which screen?", monitors.Select(m => m.ToString()).ToList());
            if (index < 0) return;
            monitor = monitors[index];
        }
        // Wayland: the system's screen-sharing dialog. X11: nothing to ask.
        if (!await MediaPlatform.PrepareScreenCaptureAsync()) return;
        _session.StartScreenShare(monitor);
    }

    private async Task ToggleRecordingAsync()
    {
        if (!_session.IsRecording)
        {
            _session.StartRecording();
            return;
        }

        _recordButton.IsEnabled = false;
        try
        {
            var files = await _session.StopRecordingAsync();
            if (files.Count == 0) return;
            string folder = Path.GetDirectoryName(files[0])!;
            bool open = await Dialogs.ShowAsync(_window, "Recording saved",
                $"{files.Count} file(s) saved to:\n{folder}\n\n{string.Join("\n", files.Select(Path.GetFileName))}",
                "Open folder", "OK");
            if (open) await MediaPlatform.RevealRecordingsAsync(files);
        }
        finally
        {
            _recordButton.IsEnabled = true;
        }
    }

    private void SendChat()
    {
        var text = _chatEntry.Text;
        if (string.IsNullOrWhiteSpace(text)) return;
        _session.SendChat(text);
        _chatEntry.Text = "";
    }

    /// <summary>Leaves the meeting (also used when the window is closed).</summary>
    public void Leave() => Run(LeaveAsync);

    private async Task LeaveAsync()
    {
        if (_leaving) return;
        _leaving = true;
        IReadOnlyList<string> files = _session.IsRecording ? await _session.StopRecordingAsync() : [];
        await CloseAsync();
        if (files.Count > 0) await Dialogs.ShowAsync(_window, "Recording saved", string.Join("\n", files));
        _window.ShowLobby();
    }

    private async Task OnEndedAsync(string reason)
    {
        if (_leaving) return;
        _leaving = true;
        if (_session.IsRecording) await _session.StopRecordingAsync(sendState: false);
        await Dialogs.ShowAsync(_window, "Meeting ended", reason);
        await CloseAsync();
        _window.ShowLobby();
    }

    private async Task CloseAsync()
    {
        foreach (var tile in _tiles) tile.Detach();
        _stage?.Detach();
        _session.LayoutChanged -= RebuildLayout;
        _session.PropertyChanged -= OnSessionChanged;
        await _session.DisposeAsync();
    }

    private async void Run(Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            await Dialogs.ShowAsync(_window, "Something went wrong", ex.Message);
        }
        finally
        {
            if (!_leaving) UpdateButtons();
        }
    }

    // ------------------------------------------------------------------ building blocks

    private static void Place(Grid grid, Control child, int row, int column = 0, int columnSpan = 1)
    {
        Grid.SetRow(child, row);
        Grid.SetColumn(child, column);
        Grid.SetColumnSpan(child, columnSpan);
        grid.Children.Add(child);
    }

    private static Border Card(Control content, double radius, Thickness padding) => new()
    {
        Background = Palette.Panel,
        CornerRadius = new CornerRadius(radius),
        Padding = padding,
        Child = content,
    };

    private static TextBlock Header(string text) => new()
    {
        Text = text,
        Foreground = Palette.Text,
        FontSize = 16,
        FontWeight = FontWeight.Bold,
        Margin = new Thickness(0, 0, 0, 4),
    };

    private static Button PagerButton(string icon, string description)
    {
        var button = new Button
        {
            Content = new Image { Source = Icons.Get(icon), Width = 18, Height = 18 },
            Background = Palette.Control,
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(13),
            Width = 44,
            Height = 44,
            VerticalAlignment = VerticalAlignment.Center,
        };
        ToolTip.SetTip(button, description);
        return button;
    }
}
