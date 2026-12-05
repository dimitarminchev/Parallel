using System.Diagnostics;
using Parallel.Client.Audio;
using Parallel.Client.WinUI;

namespace Parallel.Client.Capture;

public static partial class MediaPlatform
{
    public static partial ICameraCapture CreateCamera() => new WindowsCameraCapture();
    public static partial IScreenCapture CreateScreenCapture() => new GdiScreenCapture();
    public static partial IAudioEngine CreateAudioEngine() => new AudioEngine();
    public static partial IReadOnlyList<string> GetMicrophones() => AudioEngine.GetMicrophones();

    public static partial Task<bool> RequestCameraAccessAsync() => Task.FromResult(true);
    public static partial Task<bool> RequestMicrophoneAccessAsync() => Task.FromResult(true);
    public static partial Task<bool> PrepareScreenCaptureAsync() => Task.FromResult(true);
    public static partial void OnScreenShareStopped() { }

    public static partial string GetDefaultRecordingFolder() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "Parallel Recordings");

    public static partial Task RevealRecordingsAsync(IReadOnlyList<string> files)
    {
        if (files.Count > 0)
        {
            string folder = Path.GetDirectoryName(files[0])!;
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true });
        }
        return Task.CompletedTask;
    }
}
