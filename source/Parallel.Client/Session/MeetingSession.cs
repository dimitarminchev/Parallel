using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using SkiaSharp;
using Parallel.Client.Audio;
using Parallel.Client.Capture;
using Parallel.Client.Media;
using Parallel.Client.Networking;
using Parallel.Client.Recording;
using Parallel.Shared.Protocol;

namespace Parallel.Client.Session;

/// <summary>
/// Everything that happens in one meeting: the server connection, local devices, the participant
/// list and paging, camera subscriptions, screen sharing and recording.
/// Collections and properties are changed on the UI thread; media runs on background threads.
/// </summary>
public sealed class MeetingSession : INotifyPropertyChanged, IAsyncDisposable
{
    /// <summary>Tiles per page without a screen share (desktop 3x3, phone 2x2).</summary>
    public static int GridPageSize { get; } = DeviceInfo.Idiom == DeviceIdiom.Phone ? 4 : 9;
    /// <summary>Tiles per page next to a screen share.</summary>
    public static int StripPageSize { get; } = DeviceInfo.Idiom == DeviceIdiom.Phone ? 3 : 5;

    private readonly ClientSettings _settings;
    private readonly ConferenceClient _client;
    private readonly IAudioEngine _audio = MediaPlatform.CreateAudioEngine();
    private readonly ICameraCapture _camera = MediaPlatform.CreateCamera();
    private readonly ScreenEncoder _screenEncoder = new();
    private readonly ConcurrentDictionary<int, Participant> _byId = new();
    private readonly List<int> _order = new();   // remote ids, most recent speakers first, UI thread only
    private readonly IDispatcher _dispatcher;
    private readonly Stopwatch _clock = Stopwatch.StartNew();

    private MediaFlags _localFlags;
    private int _pageIndex;
    private Participant? _screenSharer;
    private int[] _subscribed = [];
    private CancellationTokenSource? _screenCts;
    private Thread? _screenThread;
    private MeetingRecorder? _recorder;
    private int _vadHangover;
    private IDispatcherTimer? _statsTimer;
    private string _statsText = "";

    // Camera encode state (camera callback thread).
    private SKBitmap? _cameraScaled;

    // Snapshots read by the recording compositor thread.
    private volatile Participant[] _visibleSnapshot = [];
    private volatile Participant? _sharerSnapshot;

    // Throughput counters.
    private long _screenBytes, _screenFrames, _cameraBytes;
    private int _screenWidth, _screenHeight;

    private MeetingSession(ClientSettings settings, ConferenceClient client, WelcomeMessage welcome, IDispatcher dispatcher)
    {
        _settings = settings;
        _client = client;
        _dispatcher = dispatcher;
        RoomId = welcome.RoomId;
        Self = Participant.CreateLocal(welcome.YourId, settings.DisplayName);
        Participants.Add(Self);
        foreach (var info in welcome.Participants) AddParticipant(info);
        _screenEncoder.Quality = settings.ScreenQuality;

        _client.ParticipantJoined += info => Ui(() => AddParticipant(info));
        _client.ParticipantLeft += id => Ui(() => RemoveParticipant(id));
        _client.MediaStateChanged += (id, flags) => Ui(() => ApplyMediaState(id, flags));
        _client.ActiveSpeakersChanged += ids => Ui(() => ApplySpeakers(ids));
        _client.ChatReceived += (id, text) => Ui(() =>
            Chat.Add(new ChatMessage(_byId.TryGetValue(id, out var p) ? p.DisplayName : $"#{id}", text, DateTime.Now, false)));
        _client.KeyFrameRequested += _screenEncoder.RequestKeyFrame;
        _client.CameraFrameReceived += packet =>
        {
            if (_byId.TryGetValue(packet.SourceId, out var p)) p.Media?.EnqueueCamera(packet);
        };
        _client.ScreenFrameReceived += packet =>
        {
            if (_byId.TryGetValue(packet.SourceId, out var p)) p.Media?.EnqueueScreen(packet);
        };
        _client.AudioReceived += packet =>
        {
            AudioCodec.Parse(packet.Body, out _, out _, out var pcm);
            _audio.PlayRemote(packet.SourceId, pcm);
        };
        _client.Disconnected += reason => Ui(() => Ended?.Invoke(reason ?? "Disconnected."));

        _audio.MicrophoneFrame += OnMicrophoneFrame;

        // If the OS revokes the camera (Android: app in background), show the avatar instead of a frozen frame.
        _camera.Interrupted += reason => Ui(async () =>
        {
            if (!IsCameraOn) return;
            Debug.WriteLine($"Camera interrupted: {reason}");
            try { await _camera.StopAsync(); } catch { }
            Self.Camera.Clear();
            SetFlag(MediaFlags.Camera, false);
        });
        RefreshLayout();
    }

    public static async Task<MeetingSession> JoinAsync(ClientSettings settings, IDispatcher dispatcher, CancellationToken ct)
    {
        var client = new ConferenceClient();
        try
        {
            var welcome = await client.ConnectAsync(settings.Host, settings.Port, settings.Room, settings.DisplayName, ct);
            var session = new MeetingSession(settings, client, welcome, dispatcher);
            session.Start();
            client.Start();
            return session;
        }
        catch
        {
            await client.DisposeAsync();
            throw;
        }
    }

    // ------------------------------------------------------------------ public state

    public string RoomId { get; }
    public Participant Self { get; }
    public ObservableCollection<Participant> Participants { get; } = new();
    public ObservableCollection<ChatMessage> Chat { get; } = new();

    /// <summary>The participant whose screen is on stage, if anyone is sharing.</summary>
    public Participant? ScreenSharer => _screenSharer;
    public bool IsSharingScreen => _localFlags.HasFlag(MediaFlags.ScreenShare);
    public bool IsMicrophoneOn => _localFlags.HasFlag(MediaFlags.Microphone);
    public bool IsCameraOn => _localFlags.HasFlag(MediaFlags.Camera);
    public bool IsRecording => _recorder != null;
    public TimeSpan RecordingElapsed => _recorder?.Elapsed ?? TimeSpan.Zero;

    public int PageSize => _screenSharer != null ? StripPageSize : GridPageSize;
    public int PageCount => Math.Max(1, (int)Math.Ceiling(Participants.Count / (double)PageSize));
    public int PageIndex => _pageIndex;

    /// <summary>Participants shown as tiles on the current page (local user always first on page 1).</summary>
    public IReadOnlyList<Participant> VisibleParticipants { get; private set; } = [];

    public string StatsText
    {
        get => _statsText;
        private set { _statsText = value; OnPropertyChanged(); }
    }

    /// <summary>Tiles, stage or paging changed: the page should rebuild its layout.</summary>
    public event Action? LayoutChanged;

    /// <summary>The meeting ended (connection lost or closed). Argument is a reason.</summary>
    public event Action<string>? Ended;

    public event PropertyChangedEventHandler? PropertyChanged;

    // ------------------------------------------------------------------ lifecycle

    private void Start()
    {
        try { _audio.StartPlayback(); }
        catch (Exception ex) { Debug.WriteLine($"Audio output unavailable: {ex.Message}"); }

        _statsTimer = _dispatcher.CreateTimer();
        _statsTimer.Interval = TimeSpan.FromSeconds(1);
        _statsTimer.Tick += (_, _) => UpdateStats();
        _statsTimer.Start();
    }

    public async ValueTask DisposeAsync()
    {
        _statsTimer?.Stop();
        StopScreenShare(sendState: false);
        await StopRecordingAsync(sendState: false);
        await _camera.DisposeAsync();
        _audio.Dispose();
        await _client.DisposeAsync();
        foreach (var p in _byId.Values) p.Media?.Dispose();
        _byId.Clear();
    }

    // ------------------------------------------------------------------ participants & layout

    private void AddParticipant(ParticipantInfo info)
    {
        if (info.Id == Self.Id || _byId.ContainsKey(info.Id)) return;
        var p = Participant.CreateRemote(info);
        _byId[info.Id] = p;
        _order.Add(info.Id);
        Participants.Add(p);
        if (p.IsSharing) _screenSharer = p;
        RefreshLayout();
    }

    private void RemoveParticipant(int id)
    {
        if (!_byId.TryRemove(id, out var p)) return;
        _order.Remove(id);
        Participants.Remove(p);
        _audio.RemoveParticipant(id);
        if (_screenSharer == p) _screenSharer = FindSharer();
        p.Media?.Dispose();
        RefreshLayout();
    }

    private void ApplyMediaState(int id, MediaFlags flags)
    {
        if (!_byId.TryGetValue(id, out var p)) return;
        bool wasSharing = p.IsSharing;
        p.Flags = flags;
        if (!flags.HasFlag(MediaFlags.Camera)) p.Media?.Camera.Clear();

        bool layoutChanged = false;
        if (p.IsSharing && !wasSharing)
        {
            _screenSharer = p;                 // newest sharer takes the stage
            layoutChanged = true;
        }
        else if (!p.IsSharing && wasSharing)
        {
            p.Media?.StopScreen();
            if (_screenSharer == p) _screenSharer = FindSharer();
            layoutChanged = true;
        }
        if (layoutChanged) RefreshLayout();
    }

    private Participant? FindSharer() => _byId.Values.FirstOrDefault(x => x.IsSharing);

    private void ApplySpeakers(int[] ids)
    {
        var set = ids.ToHashSet();
        Self.IsSpeaking = set.Contains(Self.Id);
        foreach (var p in _byId.Values) p.IsSpeaking = set.Contains(p.Id);

        // Bring speakers who are not on the first page to the front, like the "active speaker" view in other tools.
        bool moved = false;
        foreach (var id in ids)
        {
            int index = _order.IndexOf(id);
            if (index >= PageSize - 1)
            {
                _order.RemoveAt(index);
                _order.Insert(0, id);
                moved = true;
            }
        }
        if (moved) RefreshLayout();
    }

    public void NextPage() { if (_pageIndex < PageCount - 1) { _pageIndex++; RefreshLayout(); } }
    public void PreviousPage() { if (_pageIndex > 0) { _pageIndex--; RefreshLayout(); } }

    private void RefreshLayout()
    {
        var ordered = new List<Participant>(_order.Count + 1) { Self };
        foreach (var id in _order) if (_byId.TryGetValue(id, out var p)) ordered.Add(p);

        _pageIndex = Math.Clamp(_pageIndex, 0, PageCount - 1);
        VisibleParticipants = ordered.Skip(_pageIndex * PageSize).Take(PageSize).ToList();
        _visibleSnapshot = VisibleParticipants.ToArray();
        _sharerSnapshot = _screenSharer;

        // Only receive camera video for tiles that are actually visible: this is what keeps
        // bandwidth and CPU flat in very large meetings.
        var wanted = VisibleParticipants.Where(p => !p.IsLocal).Select(p => p.Id).Order().ToArray();
        if (!wanted.SequenceEqual(_subscribed))
        {
            _subscribed = wanted;
            _client.Send(Messages.IdList(PacketType.SubscribeCameras, wanted));
            foreach (var p in _byId.Values) if (!wanted.Contains(p.Id)) p.Media?.Camera.Clear();
        }

        OnPropertyChanged(nameof(PageIndex));
        OnPropertyChanged(nameof(PageCount));
        OnPropertyChanged(nameof(ScreenSharer));
        LayoutChanged?.Invoke();
    }

    // ------------------------------------------------------------------ chat

    public void SendChat(string text)
    {
        text = text.Trim();
        if (text.Length == 0) return;
        if (text.Length > 2000) text = text[..2000];
        _client.Send(Messages.Text(PacketType.Chat, text));
        Chat.Add(new ChatMessage(Self.DisplayName, text, DateTime.Now, true));
    }

    // ------------------------------------------------------------------ microphone

    public async Task ToggleMicrophoneAsync()
    {
        if (IsMicrophoneOn)
        {
            _audio.StopMicrophone();
            SetFlag(MediaFlags.Microphone, false);
        }
        else
        {
            if (!await MediaPlatform.RequestMicrophoneAccessAsync())
                throw new InvalidOperationException("Microphone permission was denied. Allow it in the system settings for Parallel.");
            _audio.StartMicrophone(_settings.MicrophoneIndex);
            SetFlag(MediaFlags.Microphone, true);
        }
    }

    private void OnMicrophoneFrame(byte[] pcm, byte level)
    {
        // Simple voice activity gate: don't upload silence, but keep sending briefly after speech ends.
        const byte SpeechLevel = 40;     // about -50 dBFS
        if (level >= SpeechLevel) _vadHangover = 25;   // 25 x 20 ms = 500 ms
        else if (_vadHangover > 0) _vadHangover--;
        else return;

        _client.Send(AudioCodec.Build(_clock.Elapsed.Ticks / 10, level, pcm));
    }

    // ------------------------------------------------------------------ camera

    public Task<IReadOnlyList<CaptureDevice>> GetCamerasAsync() => _camera.GetDevicesAsync();

    public async Task ToggleCameraAsync()
    {
        if (IsCameraOn)
        {
            await _camera.StopAsync();
            Self.Camera.Clear();
            SetFlag(MediaFlags.Camera, false);
        }
        else
        {
            if (!await MediaPlatform.RequestCameraAccessAsync())
                throw new InvalidOperationException("Camera permission was denied. Allow it in the system settings for Parallel.");
            await _camera.StartAsync(_settings.CameraDeviceId, _settings.CameraWidth, _settings.CameraHeight, _settings.CameraFps, OnCameraFrame);
            SetFlag(MediaFlags.Camera, true);
        }
    }

    private void OnCameraFrame(IntPtr pixels, int width, int height, int stride)
    {
        var sourceInfo = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using var source = new SKPixmap(sourceInfo, pixels, stride);

        // Downscale so the short side matches the configured quality (never upscale). The short side is
        // the height for landscape webcams and the width for a phone camera held upright.
        SKPixmap frame = source;
        SKPixmap? scaled = null;
        int shortSide = Math.Min(width, height);
        if (shortSide > _settings.CameraHeight)
        {
            double factor = _settings.CameraHeight / (double)shortSide;
            int targetW = (int)Math.Round(width * factor) & ~1;
            int targetH = (int)Math.Round(height * factor) & ~1;
            if (_cameraScaled is null || _cameraScaled.Width != targetW || _cameraScaled.Height != targetH)
            {
                _cameraScaled?.Dispose();
                _cameraScaled = new SKBitmap(new SKImageInfo(targetW, targetH, SKColorType.Bgra8888, SKAlphaType.Opaque));
            }
            scaled = _cameraScaled.PeekPixels();
            source.ScalePixels(scaled, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None));
            frame = scaled;
        }

        try
        {
            var jpeg = JpegCodec.EncodeBgra(frame.GetPixels(), frame.Width, frame.Height, frame.RowBytes, _settings.CameraQuality);
            Interlocked.Add(ref _cameraBytes, jpeg.Length);
            _client.Send(CameraFrameCodec.Build(_clock.Elapsed.Ticks / 10, frame.Width, frame.Height, jpeg));

            var preview = SKImage.FromPixelCopy(frame.Info, frame.GetPixels(), frame.RowBytes);
            if (preview != null) Self.Camera.Publish(preview);
        }
        finally
        {
            scaled?.Dispose();
        }
    }

    // ------------------------------------------------------------------ screen sharing

    public static IReadOnlyList<MonitorDescriptor> GetMonitors()
    {
        using var capture = MediaPlatform.CreateScreenCapture();
        return capture.GetMonitors();
    }

    public void StartScreenShare(MonitorDescriptor monitor)
    {
        if (IsSharingScreen) StopScreenShare(sendState: false);
        _screenCts = new CancellationTokenSource();
        var ct = _screenCts.Token;
        _screenEncoder.RequestKeyFrame();
        _screenThread = new Thread(() => ScreenLoop(monitor, ct))
        {
            IsBackground = true,
            Name = "Screen share",
            Priority = ThreadPriority.AboveNormal,
        };
        _screenThread.Start();
        SetFlag(MediaFlags.ScreenShare, true);
    }

    public void StopScreenShare(bool sendState = true)
    {
        var cts = _screenCts;
        if (cts == null) return;
        _screenCts = null;
        cts.Cancel();
        _screenThread?.Join(TimeSpan.FromSeconds(2));
        _screenThread = null;
        cts.Dispose();
        Self.Screen!.Clear();
        MediaPlatform.OnScreenShareStopped();
        if (sendState) SetFlag(MediaFlags.ScreenShare, false);
    }

    private void ScreenLoop(MonitorDescriptor monitor, CancellationToken ct)
    {
        try
        {
            using var capture = MediaPlatform.CreateScreenCapture();
            capture.Open(monitor);
            var interval = TimeSpan.FromSeconds(1.0 / Math.Clamp(_settings.ScreenFps, 1, 120));
            var sw = Stopwatch.StartNew();
            long tick = 0;
            var lastLocalCopy = TimeSpan.MinValue;

            while (!ct.IsCancellationRequested)
            {
                // Congestion control: if the link can't keep up, skip sending this frame. The encoder
                // diffs against the last frame it actually sent, so skipped frames lose nothing.
                bool send = _client.ScreenBacklog < 2;

                // While recording, the presenter's own screen must be in the recording too:
                // publish a local copy at the recording frame rate.
                var recordInterval = TimeSpan.FromSeconds(1.0 / Math.Max(1, _settings.RecordingFps));
                bool record = _recorder != null && sw.Elapsed - lastLocalCopy >= recordInterval;

                if ((send || record) && capture.CaptureFrame(out var pixels, out int w, out int h, out int stride))
                {
                    _screenWidth = w; _screenHeight = h;
                    if (send)
                    {
                        var packet = _screenEncoder.Encode(pixels, w, h, stride, _clock.Elapsed.Ticks / 10);
                        if (packet != null)
                        {
                            Interlocked.Add(ref _screenBytes, packet.Length);
                            Interlocked.Increment(ref _screenFrames);
                            _client.Send(packet);
                        }
                    }
                    if (record)
                    {
                        lastLocalCopy = sw.Elapsed;
                        var copy = SKImage.FromPixelCopy(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Opaque), pixels, stride);
                        if (copy != null) Self.Screen!.Publish(copy);
                    }
                }

                tick++;
                var wait = interval * tick - sw.Elapsed;
                if (wait > TimeSpan.Zero) ct.WaitHandle.WaitOne(wait);
                else tick = (long)(sw.Elapsed / interval);
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Screen sharing stopped: {ex}");
            Ui(() => { if (IsSharingScreen) StopScreenShare(); });
        }
    }

    // ------------------------------------------------------------------ recording

    public string StartRecording()
    {
        if (_recorder != null) return _recorder.Folder;
        int h = _settings.RecordingHeight;
        var recorder = new MeetingRecorder(_settings.RecordingFolder, h * 16 / 9, h, _settings.RecordingFps, 80, RenderRecording);
        recorder.Start();
        _recorder = recorder;
        _audio.RecordingSink = recorder.OnAudio;
        SetFlag(MediaFlags.Recording, true);
        return recorder.Folder;
    }

    public async Task<IReadOnlyList<string>> StopRecordingAsync(bool sendState = true)
    {
        var recorder = _recorder;
        if (recorder == null) return [];
        _recorder = null;
        _audio.RecordingSink = null;
        await Task.Run(recorder.Dispose);   // flushes and finalizes the AVI index
        if (sendState) SetFlag(MediaFlags.Recording, false);
        return recorder.Files;
    }

    /// <summary>Composes one recording frame (runs on the recorder's thread).</summary>
    private void RenderRecording(SKCanvas canvas, int width, int height)
    {
        var tiles = _visibleSnapshot;
        // A remote presenter is on stage; if we are the presenter, record our own screen.
        var sharer = _sharerSnapshot ?? (IsSharingScreen ? Self : null);
        float gap = height / 120f;
        var screen = sharer?.Screen?.Acquire();
        try
        {
            if (screen != null)
            {
                var stage = SKRect.Create(0, 0, width * 0.8f, height);
                FrameDrawing.DrawImage(canvas, screen.Image, SKRect.Inflate(stage, -gap, -gap), fill: false);
                FrameDrawing.DrawLabel(canvas, stage, $"{sharer!.DisplayName} is presenting", height / 45f);

                var column = SKRect.Create(stage.Right, 0, width - stage.Right, height);
                int count = Math.Min(tiles.Length, StripPageSize);
                float tileH = Math.Min((column.Height - gap * (count + 1)) / Math.Max(1, count), (column.Width - 2 * gap) * 9 / 16);
                for (int i = 0; i < count; i++)
                {
                    var rect = SKRect.Create(column.Left + gap, gap + i * (tileH + gap), column.Width - 2 * gap, tileH);
                    var p = tiles[i];
                    FrameDrawing.DrawTile(canvas, rect, p.Camera, p.Initials, p.Title, p.IsSpeaking);
                }
            }
            else
            {
                int i = 0;
                foreach (var rect in FrameDrawing.Grid(SKRect.Create(0, 0, width, height), tiles.Length, gap))
                {
                    var p = tiles[i++];
                    FrameDrawing.DrawTile(canvas, rect, p.Camera, p.Initials, p.Title, p.IsSpeaking);
                }
            }
        }
        finally
        {
            screen?.Release();
        }

        using var font = new SKFont(SKTypeface.Default, height / 50f);
        using var paint = new SKPaint { IsAntialias = true, Color = new SKColor(255, 255, 255, 200) };
        canvas.DrawText($"{RoomId} · {DateTime.Now:yyyy-MM-dd HH:mm:ss}", width - gap * 2, height / 50f + gap, SKTextAlign.Right, font, paint);
    }

    // ------------------------------------------------------------------ helpers

    private void SetFlag(MediaFlags flag, bool on)
    {
        _localFlags = on ? _localFlags | flag : _localFlags & ~flag;
        Self.Flags = _localFlags;
        _client.Send(Messages.MediaState(_localFlags));
        OnPropertyChanged(nameof(IsMicrophoneOn));
        OnPropertyChanged(nameof(IsCameraOn));
        OnPropertyChanged(nameof(IsSharingScreen));
        OnPropertyChanged(nameof(IsRecording));
    }

    private void UpdateStats()
    {
        long screenBytes = Interlocked.Exchange(ref _screenBytes, 0);
        long screenFrames = Interlocked.Exchange(ref _screenFrames, 0);
        long cameraBytes = Interlocked.Exchange(ref _cameraBytes, 0);
        var parts = new List<string> { $"RTT {_client.RoundTrip.TotalMilliseconds:F0} ms" };
        if (IsSharingScreen)
            parts.Add($"Screen {_screenWidth}x{_screenHeight} · {screenFrames} updates/s · {screenBytes * 8 / 1e6:F1} Mbit/s");
        if (IsCameraOn) parts.Add($"Camera {cameraBytes * 8 / 1e6:F1} Mbit/s");
        if (_recorder != null) parts.Add($"REC {_recorder.Elapsed:hh\\:mm\\:ss}");
        StatsText = string.Join("   |   ", parts);
    }

    private void Ui(Action action) => _dispatcher.Dispatch(action);

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
