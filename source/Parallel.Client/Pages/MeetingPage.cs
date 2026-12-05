using System.ComponentModel;
using Microsoft.Maui.Controls.Shapes;
using Parallel.Client.Capture;
using Parallel.Client.Session;
using Parallel.Client.Views;

namespace Parallel.Client.Pages;

/// <summary>The meeting: video stage/grid, participant list, chat and the control bar.</summary>
public sealed class MeetingPage : ContentPage
{
    private readonly MeetingSession _session;
    private readonly Grid _videoArea = new();
    private readonly List<ParticipantTile> _tiles = new();
    private VideoView? _stage;

    private readonly RoundButton _micButton = new("ic_mic_off.png", "Unmute", Theme.Inactive);
    private readonly RoundButton _cameraButton = new("ic_videocam_off.png", "Camera", Theme.Inactive);
    private readonly RoundButton _shareButton = new("ic_screen.png", "Screen", Theme.Accent);
    private readonly RoundButton _recordButton = new("ic_record.png", "Record", Theme.Accent);
    private readonly RoundButton _leaveButton = new("ic_call_end.png", "Leave", Theme.Danger);
    private readonly ImageButton _prevPage = PagerButton("ic_prev.png", "Previous page");
    private readonly ImageButton _nextPage = PagerButton("ic_next.png", "Next page");
    private readonly Label _pageLabel = new() { TextColor = Theme.Text, FontSize = 16, FontAttributes = FontAttributes.Bold, VerticalOptions = LayoutOptions.Center };
    private readonly Label _stats = new() { TextColor = Theme.TextSubtle, FontSize = 13, VerticalOptions = LayoutOptions.Center, LineBreakMode = LineBreakMode.TailTruncation };
    private readonly Label _banner = new() { TextColor = Colors.White, FontAttributes = FontAttributes.Bold, HorizontalTextAlignment = TextAlignment.Center };
    private readonly Border _bannerBox;
    private readonly Label _participantsHeader = Header("");
    private readonly Entry _chatEntry = new()
    {
        Placeholder = "Message everyone",
        TextColor = Theme.Text,
        PlaceholderColor = Theme.Placeholder,
        FontSize = 15,
        VerticalOptions = LayoutOptions.Center,
    };
    private bool _leaving;

    // Phone layout: one column with Video / People / Chat tabs instead of a side panel.
    private readonly bool _phone = DeviceInfo.Idiom == DeviceIdiom.Phone;
    private readonly Button _tabVideo = TabButton("Video");
    private readonly Button _tabPeople = TabButton("People");
    private readonly Button _tabChat = TabButton("Chat");
    private View? _peoplePanel, _chatPanel;
    private bool _unreadChat;
    private bool _landscape;

    public MeetingPage(MeetingSession session)
    {
        _session = session;
        Title = $"Meeting · {session.RoomId}";
        BackgroundColor = Theme.Background;
        NavigationPage.SetHasBackButton(this, false);
        // Windows shows the meeting name in the custom title bar instead.
        NavigationPage.SetHasNavigationBar(this, DeviceInfo.Platform != DevicePlatform.WinUI);

        _bannerBox = new Border
        {
            IsVisible = false,
            BackgroundColor = Color.FromArgb("#B91C1C"),
            StrokeThickness = 0,
            StrokeShape = new RoundRectangle { CornerRadius = 8 },
            Padding = new Thickness(16, 8),
            Content = _banner,
        };

        _session.LayoutChanged += RebuildLayout;
        _session.PropertyChanged += OnSessionChanged;
        _session.Ended += reason => _ = OnEndedAsync(reason);
        _session.Participants.CollectionChanged += (_, _) => UpdateHeaders();

        _micButton.Clicked += (_, _) => Run(_session.ToggleMicrophoneAsync);
        _cameraButton.Clicked += (_, _) => Run(_session.ToggleCameraAsync);
        _shareButton.Clicked += (_, _) => Run(ToggleShareAsync);
        _recordButton.Clicked += (_, _) => Run(ToggleRecordingAsync);
        _leaveButton.Clicked += (_, _) => Run(LeaveAsync);
        _prevPage.Clicked += (_, _) => _session.PreviousPage();
        _nextPage.Clicked += (_, _) => _session.NextPage();
        _chatEntry.Completed += (_, _) => SendChat();

        Content = BuildLayout();
        RebuildLayout();
        UpdateButtons();
        UpdateHeaders();
    }

    // ------------------------------------------------------------------ layout

    private View BuildLayout()
    {
        var participantList = new CollectionView
        {
            ItemsSource = _session.Participants,
            ItemTemplate = new DataTemplate(() =>
            {
                var name = new Label { TextColor = Theme.Text, FontSize = 15, LineBreakMode = LineBreakMode.TailTruncation, VerticalOptions = LayoutOptions.Center };
                name.SetBinding(Label.TextProperty, nameof(Participant.Title));
                var state = new StatusIcons(17) { HorizontalOptions = LayoutOptions.End };
                var row = new Grid
                {
                    Padding = new Thickness(0, 6),
                    ColumnSpacing = 8,
                    ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) },
                    Children = { name, state },
                };
                Grid.SetColumn(state, 1);
                return row;
            }),
        };

        var chatList = new CollectionView
        {
            ItemsSource = _session.Chat,
            ItemsUpdatingScrollMode = ItemsUpdatingScrollMode.KeepLastItemInView,
            ItemTemplate = new DataTemplate(() =>
            {
                var header = new Label { TextColor = Theme.TextMuted, FontSize = 12 };
                header.SetBinding(Label.TextProperty, nameof(ChatMessage.Header));
                var text = new Label { TextColor = Theme.Text, FontSize = 15, LineBreakMode = LineBreakMode.WordWrap };
                text.SetBinding(Label.TextProperty, nameof(ChatMessage.Text));
                return new VerticalStackLayout { Padding = new Thickness(0, 6), Spacing = 2, Children = { header, text } };
            }),
        };

        var sendButton = new RoundButton("ic_chat.png", "Send", Theme.Success, 50);
        sendButton.Clicked += (_, _) => SendChat();
        var entryBox = new Border
        {
            BackgroundColor = Theme.Input,
            Stroke = Theme.InputBorder,
            StrokeThickness = 1,
            StrokeShape = new RoundRectangle { CornerRadius = 6 },
            Padding = new Thickness(6, 0),
            VerticalOptions = LayoutOptions.Center,
            Content = _chatEntry,
        };
        var chatInput = new Grid
        {
            ColumnSpacing = 10,
            ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) },
            Children = { entryBox, sendButton },
        };
        Grid.SetColumn(sendButton, 1);

        if (_phone) return BuildPhoneLayout(participantList, chatList, chatInput, sendButton);

        var side = new Grid
        {
            RowSpacing = 4,
            RowDefinitions =
            {
                new RowDefinition(GridLength.Auto), new RowDefinition(new GridLength(2, GridUnitType.Star)),
                new RowDefinition(GridLength.Auto), new RowDefinition(new GridLength(3, GridUnitType.Star)),
                new RowDefinition(GridLength.Auto),
            },
        };
        var chatHeader = Header("Chat");
        chatHeader.Margin = new Thickness(0, 12, 0, 4);
        side.Add(_participantsHeader, 0, 0);
        side.Add(participantList, 0, 1);
        side.Add(chatHeader, 0, 2);
        side.Add(chatList, 0, 3);
        side.Add(chatInput, 0, 4);
        var sidePanel = Card(side, 8, new Thickness(18, 16, 14, 12));

        var controls = new HorizontalStackLayout
        {
            Spacing = 22,
            HorizontalOptions = LayoutOptions.Center,
            Children = { _micButton, _cameraButton, _shareButton, _recordButton, _leaveButton },
        };
        var pager = new HorizontalStackLayout
        {
            Spacing = 10,
            HorizontalOptions = LayoutOptions.End,
            VerticalOptions = LayoutOptions.Center,
            Children = { _prevPage, _pageLabel, _nextPage },
        };
        var toolbarGrid = new Grid
        {
            ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Star) },
        };
        toolbarGrid.Add(_stats, 0, 0);
        toolbarGrid.Add(controls, 1, 0);
        toolbarGrid.Add(pager, 2, 0);
        var toolbar = Card(toolbarGrid, 44, new Thickness(28, 12, 44, 10));

        _videoArea.Margin = new Thickness(4, 0, 0, 0);

        var root = new Grid
        {
            Padding = new Thickness(12, 8, 12, 12),
            ColumnSpacing = 24,
            RowSpacing = 16,
            RowDefinitions = { new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Star), new RowDefinition(GridLength.Auto) },
            ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(320) },
        };
        root.Add(_bannerBox, 0, 0);
        Grid.SetColumnSpan(_bannerBox, 2);
        root.Add(_videoArea, 0, 1);
        root.Add(sidePanel, 1, 1);
        root.Add(toolbar, 0, 2);
        Grid.SetColumnSpan(toolbar, 2);
        return root;
    }

    /// <summary>Phone: tabs on top, one content area, stats/pager row and a compact control bar.</summary>
    private View BuildPhoneLayout(CollectionView participantList, CollectionView chatList, View chatInput, RoundButton sendButton)
    {
        var people = new Grid
        {
            BackgroundColor = Theme.Panel,
            Padding = new Thickness(16, 12),
            RowDefinitions = { new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Star) },
        };
        people.Add(_participantsHeader, 0, 0);
        people.Add(participantList, 0, 1);
        _peoplePanel = people;

        sendButton.SetSize(42, 11);
        var chat = new Grid
        {
            BackgroundColor = Theme.Panel,
            Padding = new Thickness(16, 8, 12, 10),
            RowSpacing = 6,
            RowDefinitions = { new RowDefinition(GridLength.Star), new RowDefinition(GridLength.Auto) },
        };
        chat.Add(chatList, 0, 0);
        chat.Add(chatInput, 0, 1);
        _chatPanel = chat;

        _tabVideo.Clicked += (_, _) => ShowTab(_videoArea);
        _tabPeople.Clicked += (_, _) => ShowTab(people);
        _tabChat.Clicked += (_, _) => ShowTab(chat);
        _session.Chat.CollectionChanged += (_, _) =>
        {
            if (!chat.IsVisible) { _unreadChat = true; UpdateHeaders(); }
        };

        var tabs = new Grid
        {
            BackgroundColor = Theme.Panel,
            ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Star) },
        };
        tabs.Add(_tabVideo, 0, 0);
        tabs.Add(_tabPeople, 1, 0);
        tabs.Add(_tabChat, 2, 0);

        _videoArea.Padding = 6;
        var content = new Grid { Children = { _videoArea, people, chat } };

        _stats.FontSize = 10;
        foreach (var b in new[] { _prevPage, _nextPage }) { b.WidthRequest = b.HeightRequest = 32; b.Padding = 8; }
        _pageLabel.FontSize = 12;
        var info = new Grid
        {
            Padding = new Thickness(12, 4),
            ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) },
        };
        info.Add(_stats, 0, 0);
        info.Add(new HorizontalStackLayout { Spacing = 6, Children = { _prevPage, _pageLabel, _nextPage } }, 1, 0);

        var buttons = new[] { _micButton, _cameraButton, _shareButton, _recordButton, _leaveButton };
        var controlsGrid = new Grid();
        for (int i = 0; i < buttons.Length; i++)
        {
            buttons[i].SetSize(44, 11);
            controlsGrid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
            controlsGrid.Add(buttons[i], i, 0);
        }
        var controls = Card(controlsGrid, 28, new Thickness(6, 8, 6, 6));
        controls.Margin = new Thickness(8, 0, 8, 8);

        var root = new Grid
        {
            RowDefinitions =
            {
                new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Star),
                new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Auto),
            },
        };
        _bannerBox.Margin = new Thickness(8, 6);
        root.Add(_bannerBox, 0, 0);
        root.Add(tabs, 0, 1);
        root.Add(content, 0, 2);
        root.Add(info, 0, 3);
        root.Add(controls, 0, 4);

        ShowTab(_videoArea);
        return root;
    }

    private void ShowTab(View selected)
    {
        _videoArea.IsVisible = selected == _videoArea;
        if (_peoplePanel != null) _peoplePanel.IsVisible = selected == _peoplePanel;
        if (_chatPanel != null) _chatPanel.IsVisible = selected == _chatPanel;
        if (selected == _chatPanel) _unreadChat = false;

        foreach (var (tab, panel) in new (Button, View?)[] { (_tabVideo, _videoArea), (_tabPeople, _peoplePanel), (_tabChat, _chatPanel) })
            tab.TextColor = panel == selected ? Theme.Accent : Theme.TextMuted;
        UpdateHeaders();
    }

    protected override void OnSizeAllocated(double width, double height)
    {
        base.OnSizeAllocated(width, height);
        // Phone rotated: switch between the upright (1-2 column) and landscape grid.
        bool landscape = width > height;
        if (_phone && width > 0 && landscape != _landscape)
        {
            _landscape = landscape;
            RebuildLayout();
        }
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        App.SetWindowTitle($"Parallel • Meeting • {_session.RoomId}");
        if (_phone) DeviceDisplay.Current.KeepScreenOn = true;   // no screen timeout mid-meeting
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        if (_phone) DeviceDisplay.Current.KeepScreenOn = false;
    }

    /// <summary>Android Back: confirm, then leave properly (stops devices, finalizes any recording).</summary>
    protected override bool OnBackButtonPressed()
    {
        Dispatcher.Dispatch(async () =>
        {
            if (await DisplayAlertAsync("Leave meeting?", "You will disconnect from the meeting.", "Leave", "Stay"))
                Run(LeaveAsync);
        });
        return true;
    }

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
        double spacing = _phone ? 6 : 16;

        if (sharer != null)
        {
            // Stage + filmstrip.
            _videoArea.RowSpacing = spacing;
            _videoArea.ColumnSpacing = 0;
            _videoArea.RowDefinitions.Add(new RowDefinition(GridLength.Star));
            _videoArea.RowDefinitions.Add(new RowDefinition(_phone ? 110 : 150));
            _stage = new VideoView { Source = sharer.Screen, Fill = false, EmptyText = $"Waiting for {sharer.DisplayName}'s screen…" };
            var stageLabel = new Border
            {
                BackgroundColor = Theme.Overlay,
                StrokeThickness = 0,
                StrokeShape = new RoundRectangle { CornerRadius = 4 },
                Padding = new Thickness(10, 4),
                Margin = 8,
                HorizontalOptions = LayoutOptions.Start,
                VerticalOptions = LayoutOptions.Start,
                Content = new Label { Text = $"{sharer.DisplayName} is presenting", TextColor = Theme.Text, FontSize = 14 },
            };
            var stage = new Border
            {
                StrokeThickness = 0,
                StrokeShape = new RoundRectangle { CornerRadius = 8 },
                Content = new Grid { Children = { _stage, stageLabel } },
            };
            _videoArea.Add(stage, 0, 0);

            var strip = new Grid { ColumnSpacing = spacing };
            for (int i = 0; i < visible.Count; i++)
            {
                strip.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
                strip.Add(CreateTile(visible[i]), i, 0);
            }
            _videoArea.Add(strip, 0, 1);
        }
        else
        {
            int count = Math.Max(1, visible.Count);
            int cols = (int)Math.Ceiling(Math.Sqrt(count));
            // Upright phone: one column for 1-2 people, then 2 columns (2x2 per page).
            if (_phone && !(Width > Height)) cols = count <= 2 ? 1 : 2;
            int rows = (int)Math.Ceiling(count / (double)cols);
            for (int c = 0; c < cols; c++) _videoArea.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
            for (int r = 0; r < rows; r++) _videoArea.RowDefinitions.Add(new RowDefinition(GridLength.Star));
            _videoArea.ColumnSpacing = _videoArea.RowSpacing = spacing;
            for (int i = 0; i < visible.Count; i++) _videoArea.Add(CreateTile(visible[i]), i % cols, i / cols);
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
        _tabPeople.Text = $"People ({_session.Participants.Count})";
        _tabChat.Text = _unreadChat ? "Chat ●" : "Chat";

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
            _session.IsMicrophoneOn ? "ic_mic.png" : "ic_mic_off.png",
            _session.IsMicrophoneOn ? "Mute" : "Unmute",
            _session.IsMicrophoneOn ? Theme.Accent : Theme.Inactive);
        _cameraButton.Update(
            _session.IsCameraOn ? "ic_videocam.png" : "ic_videocam_off.png",
            _session.IsCameraOn ? "Stop video" : "Camera",
            _session.IsCameraOn ? Theme.Accent : Theme.Inactive);
        _shareButton.Update(
            _session.IsSharingScreen ? "ic_screen_stop.png" : "ic_screen.png",
            _session.IsSharingScreen ? "Stop share" : "Screen",
            Theme.Accent);
        _recordButton.Update(
            _session.IsRecording ? "ic_stop.png" : "ic_record.png",
            _session.IsRecording ? "Stop rec" : "Record",
            _session.IsRecording ? Theme.Danger : Theme.Accent);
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
            var labels = monitors.Select(m => m.ToString()).ToArray();
            var choice = await DisplayActionSheetAsync("Share which screen?", "Cancel", null, labels);
            int index = Array.IndexOf(labels, choice);
            if (index < 0) return;
            monitor = monitors[index];
        }
        // Android: system consent dialog + foreground service. Windows: nothing to ask.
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
            string folder = System.IO.Path.GetDirectoryName(files[0])!;
            bool open = await DisplayAlertAsync("Recording saved",
                $"{files.Count} file(s) saved to:\n{folder}\n\n{string.Join("\n", files.Select(System.IO.Path.GetFileName))}",
                DeviceInfo.Platform == DevicePlatform.Android ? "Share" : "Open folder", "OK");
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

    private async Task LeaveAsync()
    {
        if (_leaving) return;
        _leaving = true;
        IReadOnlyList<string> files = _session.IsRecording ? await _session.StopRecordingAsync() : [];
        await CloseAsync();
        if (files.Count > 0)
            await Application.Current!.Windows[0].Page!.DisplayAlertAsync("Recording saved", string.Join("\n", files), "OK");
    }

    private async Task OnEndedAsync(string reason)
    {
        if (_leaving) return;
        _leaving = true;
        if (_session.IsRecording) await _session.StopRecordingAsync(sendState: false);
        await DisplayAlertAsync("Meeting ended", reason, "OK");
        await CloseAsync();
    }

    private async Task CloseAsync()
    {
        foreach (var tile in _tiles) tile.Detach();
        _stage?.Detach();
        _session.LayoutChanged -= RebuildLayout;
        _session.PropertyChanged -= OnSessionChanged;
        await _session.DisposeAsync();
        if (Navigation.NavigationStack.Count > 1) await Navigation.PopAsync();
    }

    private async void Run(Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            await DisplayAlertAsync("Something went wrong", ex.Message, "OK");
        }
        finally
        {
            UpdateButtons();
        }
    }

    // ------------------------------------------------------------------ building blocks

    private static Border Card(View content, double radius, Thickness padding) => new()
    {
        BackgroundColor = Theme.Panel,
        StrokeThickness = 0,
        StrokeShape = new RoundRectangle { CornerRadius = radius },
        Padding = padding,
        Content = content,
    };

    private static Label Header(string text) => new()
    {
        Text = text,
        TextColor = Theme.Text,
        FontSize = 16,
        FontAttributes = FontAttributes.Bold,
        Margin = new Thickness(0, 0, 0, 4),
    };

    private static ImageButton PagerButton(string icon, string description)
    {
        var button = new ImageButton
        {
            Source = icon,
            BackgroundColor = Theme.Control,
            CornerRadius = 8,
            Padding = 13,
            WidthRequest = 44,
            HeightRequest = 44,
            VerticalOptions = LayoutOptions.Center,
        };
        SemanticProperties.SetDescription(button, description);
        return button;
    }

    private static Button TabButton(string text) => new()
    {
        Text = text,
        BackgroundColor = Colors.Transparent,
        TextColor = Theme.TextMuted,
        FontAttributes = FontAttributes.Bold,
        CornerRadius = 0,
        Padding = new Thickness(0, 10),
    };
}
