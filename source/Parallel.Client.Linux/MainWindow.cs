using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Parallel.Client.Linux.Pages;
using Parallel.Client.Linux.Views;
using Parallel.Client.Session;

namespace Parallel.Client.Linux;

/// <summary>The one window: the lobby, then the meeting, then the lobby again.</summary>
public sealed class MainWindow : Window
{
    private MeetingView? _meeting;
    private bool _closeAfterLeaving;

    public MainWindow()
    {
        Title = "Parallel";
        Width = 1280;
        Height = 800;
        MinWidth = 900;
        MinHeight = 560;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = Palette.Background;
        using (var logo = AssetLoader.Open(new Uri("avares://Parallel.Client/Assets/logo.png")))
            Icon = new WindowIcon(new Bitmap(logo));
        ShowLobby();
    }

    public void ShowLobby()
    {
        _meeting = null;
        Title = "Parallel";
        Content = new LobbyView(this);
        if (_closeAfterLeaving) Close();
    }

    public void ShowMeeting(MeetingSession session)
    {
        _meeting = new MeetingView(this, session);
        Title = $"Parallel • Meeting • {session.RoomId}";
        Content = _meeting;
    }

    /// <summary>Closing during a meeting leaves it properly first (stops devices, finalizes a recording).</summary>
    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (_meeting != null)
        {
            e.Cancel = true;
            _closeAfterLeaving = true;
            _meeting.Leave();
        }
        base.OnClosing(e);
    }
}
