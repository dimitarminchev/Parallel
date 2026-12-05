namespace Parallel.Client.Session;

/// <summary>User settings, persisted with MAUI Preferences.</summary>
public sealed class ClientSettings
{
    public string Host { get; set; } = "127.0.0.1";
    public int Port { get; set; } = 5050;
    public string Room { get; set; } = "team";
    /// <summary>Windows: the login name. Android: the phone name (e.g. "Galaxy S25"), not the internal Linux user.</summary>
    public string DisplayName { get; set; } = DeviceInfo.Platform == DevicePlatform.Android ? DeviceInfo.Current.Name : Environment.UserName;

    public string? CameraDeviceId { get; set; }
    public int MicrophoneIndex { get; set; }

    /// <summary>Camera send height: 360, 540, 720 or 1080 (width is 16:9).</summary>
    public int CameraHeight { get; set; } = 540;
    public int CameraFps { get; set; } = 24;
    public int CameraQuality { get; set; } = 70;

    /// <summary>Screen share is always sent at the monitor's native resolution.</summary>
    public int ScreenFps { get; set; } = 30;
    public int ScreenQuality { get; set; } = 80;

    public int RecordingHeight { get; set; } = DeviceInfo.Idiom == DeviceIdiom.Phone ? 720 : 1080;
    public int RecordingFps { get; set; } = DeviceInfo.Idiom == DeviceIdiom.Phone ? 15 : 30;
    public string RecordingFolder { get; set; } = Capture.MediaPlatform.GetDefaultRecordingFolder();

    public int CameraWidth => CameraHeight * 16 / 9;

    public static ClientSettings Load()
    {
        var d = new ClientSettings();
        return new ClientSettings
        {
            Host = Preferences.Get(nameof(Host), d.Host),
            Port = Preferences.Get(nameof(Port), d.Port),
            Room = Preferences.Get(nameof(Room), d.Room),
            DisplayName = Preferences.Get(nameof(DisplayName), d.DisplayName),
            CameraDeviceId = Preferences.Get(nameof(CameraDeviceId), (string?)null),
            MicrophoneIndex = Preferences.Get(nameof(MicrophoneIndex), d.MicrophoneIndex),
            CameraHeight = Preferences.Get(nameof(CameraHeight), d.CameraHeight),
            CameraFps = Preferences.Get(nameof(CameraFps), d.CameraFps),
            CameraQuality = Preferences.Get(nameof(CameraQuality), d.CameraQuality),
            ScreenFps = Preferences.Get(nameof(ScreenFps), d.ScreenFps),
            ScreenQuality = Preferences.Get(nameof(ScreenQuality), d.ScreenQuality),
            RecordingHeight = Preferences.Get(nameof(RecordingHeight), d.RecordingHeight),
            RecordingFps = Preferences.Get(nameof(RecordingFps), d.RecordingFps),
            RecordingFolder = Preferences.Get(nameof(RecordingFolder), d.RecordingFolder),
        };
    }

    public void Save()
    {
        Preferences.Set(nameof(Host), Host);
        Preferences.Set(nameof(Port), Port);
        Preferences.Set(nameof(Room), Room);
        Preferences.Set(nameof(DisplayName), DisplayName);
        Preferences.Set(nameof(CameraDeviceId), CameraDeviceId);
        Preferences.Set(nameof(MicrophoneIndex), MicrophoneIndex);
        Preferences.Set(nameof(CameraHeight), CameraHeight);
        Preferences.Set(nameof(CameraFps), CameraFps);
        Preferences.Set(nameof(CameraQuality), CameraQuality);
        Preferences.Set(nameof(ScreenFps), ScreenFps);
        Preferences.Set(nameof(ScreenQuality), ScreenQuality);
        Preferences.Set(nameof(RecordingHeight), RecordingHeight);
        Preferences.Set(nameof(RecordingFps), RecordingFps);
        Preferences.Set(nameof(RecordingFolder), RecordingFolder);
    }
}
