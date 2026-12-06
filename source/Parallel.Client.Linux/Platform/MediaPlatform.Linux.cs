using System.Diagnostics;
using Parallel.Client.Audio;
using Parallel.Client.Linux.Platform;

namespace Parallel.Client.Capture;

/// <summary>Linux implementations of the shared media entry points (see Capture/MediaPlatform.cs).</summary>
public static partial class MediaPlatform
{
    /// <summary>
    /// Wayland sessions (Ubuntu's default) don't let apps read the screen: sharing goes through the
    /// xdg-desktop-portal dialog and PipeWire. X11 sessions are captured directly.
    /// </summary>
    public static bool IsWayland =>
        Environment.GetEnvironmentVariable("XDG_SESSION_TYPE") == "wayland" ||
        !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"));

    public static partial ICameraCapture CreateCamera() => new GstCameraCapture();
    public static partial IScreenCapture CreateScreenCapture() => IsWayland ? new PortalScreenCapture() : new X11ScreenCapture();
    public static partial IAudioEngine CreateAudioEngine() => new PulseAudioEngine();
    public static partial IReadOnlyList<string> GetMicrophones() => PulseAudioEngine.GetMicrophones().Select(m => m.Name).ToList();

    // Linux has no per-app camera/microphone prompts: device access follows the logged-in user.
    public static partial Task<bool> RequestCameraAccessAsync() => Task.FromResult(true);
    public static partial Task<bool> RequestMicrophoneAccessAsync() => Task.FromResult(true);

    public static partial Task<bool> PrepareScreenCaptureAsync() => IsWayland ? PortalScreenCast.StartAsync() : Task.FromResult(true);
    public static partial void OnScreenShareStopped() => PortalScreenCast.Current?.Dispose();

    public static partial string GetDefaultRecordingFolder()
    {
        // .NET reads XDG_VIDEOS_DIR from ~/.config/user-dirs.dirs.
        string videos = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
        if (string.IsNullOrEmpty(videos))
            videos = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Videos");
        return Path.Combine(videos, "Parallel Recordings");
    }

    public static partial Task RevealRecordingsAsync(IReadOnlyList<string> files)
    {
        if (files.Count > 0)
        {
            try { Process.Start(new ProcessStartInfo("xdg-open", $"\"{Path.GetDirectoryName(files[0])}\"") { UseShellExecute = false }); }
            catch (Exception ex) { Trace.WriteLine($"Cannot open the folder: {ex.Message}"); }
        }
        return Task.CompletedTask;
    }
}
