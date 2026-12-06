namespace Parallel.Client.Session;

/// <summary>User settings, persisted with the app's <see cref="ClientPlatform.Settings"/> store.</summary>
public sealed class ClientSettings
{
    public string Host { get; set; } = "127.0.0.1";
    public int Port { get; set; } = 5050;
    public string Room { get; set; } = "team";
    /// <summary>Windows and Linux: the login name. Android: the phone name (e.g. "Galaxy S25"), not the internal Linux user.</summary>
    public string DisplayName { get; set; } = ClientPlatform.DefaultDisplayName;

    public string? CameraDeviceId { get; set; }
    public int MicrophoneIndex { get; set; }

    /// <summary>Camera send height: 360, 540, 720 or 1080 (width is 16:9).</summary>
    public int CameraHeight { get; set; } = 540;
    public int CameraFps { get; set; } = 24;
    public int CameraQuality { get; set; } = 70;

    /// <summary>Screen share is always sent at the monitor's native resolution.</summary>
    public int ScreenFps { get; set; } = 30;
    public int ScreenQuality { get; set; } = 80;

    public int RecordingHeight { get; set; } = ClientPlatform.IsPhone ? 720 : 1080;
    public int RecordingFps { get; set; } = ClientPlatform.IsPhone ? 15 : 30;
    public string RecordingFolder { get; set; } = Capture.MediaPlatform.GetDefaultRecordingFolder();

    public int CameraWidth => CameraHeight * 16 / 9;

    public static ClientSettings Load()
    {
        var store = ClientPlatform.Settings;
        var d = new ClientSettings();
        return new ClientSettings
        {
            Host = store.Get(nameof(Host), d.Host),
            Port = store.Get(nameof(Port), d.Port),
            Room = store.Get(nameof(Room), d.Room),
            DisplayName = store.Get(nameof(DisplayName), d.DisplayName),
            CameraDeviceId = store.Get(nameof(CameraDeviceId), (string?)null),
            MicrophoneIndex = store.Get(nameof(MicrophoneIndex), d.MicrophoneIndex),
            CameraHeight = store.Get(nameof(CameraHeight), d.CameraHeight),
            CameraFps = store.Get(nameof(CameraFps), d.CameraFps),
            CameraQuality = store.Get(nameof(CameraQuality), d.CameraQuality),
            ScreenFps = store.Get(nameof(ScreenFps), d.ScreenFps),
            ScreenQuality = store.Get(nameof(ScreenQuality), d.ScreenQuality),
            RecordingHeight = store.Get(nameof(RecordingHeight), d.RecordingHeight),
            RecordingFps = store.Get(nameof(RecordingFps), d.RecordingFps),
            RecordingFolder = store.Get(nameof(RecordingFolder), d.RecordingFolder),
        };
    }

    public void Save()
    {
        var store = ClientPlatform.Settings;
        store.Set(nameof(Host), Host);
        store.Set(nameof(Port), Port);
        store.Set(nameof(Room), Room);
        store.Set(nameof(DisplayName), DisplayName);
        store.Set(nameof(CameraDeviceId), CameraDeviceId);
        store.Set(nameof(MicrophoneIndex), MicrophoneIndex);
        store.Set(nameof(CameraHeight), CameraHeight);
        store.Set(nameof(CameraFps), CameraFps);
        store.Set(nameof(CameraQuality), CameraQuality);
        store.Set(nameof(ScreenFps), ScreenFps);
        store.Set(nameof(ScreenQuality), ScreenQuality);
        store.Set(nameof(RecordingHeight), RecordingHeight);
        store.Set(nameof(RecordingFps), RecordingFps);
        store.Set(nameof(RecordingFolder), RecordingFolder);
    }
}
