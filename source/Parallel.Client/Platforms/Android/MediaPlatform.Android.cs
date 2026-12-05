using Parallel.Client.Audio;
using Parallel.Client.Droid;

namespace Parallel.Client.Capture;

public static partial class MediaPlatform
{
    public static partial ICameraCapture CreateCamera() => new AndroidCameraCapture();
    public static partial IScreenCapture CreateScreenCapture() => new AndroidScreenCapture();
    public static partial IAudioEngine CreateAudioEngine() => new AndroidAudioEngine();
    public static partial IReadOnlyList<string> GetMicrophones() => ["Phone microphone"];

    public static partial async Task<bool> RequestCameraAccessAsync() =>
        await MainThread.InvokeOnMainThreadAsync(async () =>
            await Permissions.RequestAsync<Permissions.Camera>() == PermissionStatus.Granted);

    public static partial async Task<bool> RequestMicrophoneAccessAsync() =>
        await MainThread.InvokeOnMainThreadAsync(async () =>
            await Permissions.RequestAsync<Permissions.Microphone>() == PermissionStatus.Granted);

    public static partial Task<bool> PrepareScreenCaptureAsync() => MainThread.InvokeOnMainThreadAsync(ScreenProjection.PrepareAsync);
    public static partial void OnScreenShareStopped() => ScreenProjection.Release();

    /// <summary>App-specific Movies folder: visible over USB at Android/data/com.parallel.client/files/Movies.</summary>
    public static partial string GetDefaultRecordingFolder()
    {
        var movies = Android.App.Application.Context.GetExternalFilesDir(Android.OS.Environment.DirectoryMovies);
        return Path.Combine(movies?.AbsolutePath ?? FileSystem.AppDataDirectory, "Parallel Recordings");
    }

    /// <summary>Opens the Android share sheet so recordings can be saved to Drive, sent, etc.</summary>
    public static partial async Task RevealRecordingsAsync(IReadOnlyList<string> files)
    {
        if (files.Count == 0) return;
        await Share.Default.RequestAsync(new ShareMultipleFilesRequest
        {
            Title = "Share meeting recording",
            Files = files.Select(f => new ShareFile(f, "video/x-msvideo")).ToList(),
        });
    }
}
