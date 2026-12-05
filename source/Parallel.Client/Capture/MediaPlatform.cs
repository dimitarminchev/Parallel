using Parallel.Client.Audio;

namespace Parallel.Client.Capture;

/// <summary>
/// Entry point to platform media services. Each platform implements these in
/// Platforms/&lt;platform&gt;/MediaPlatform.*.cs.
/// </summary>
public static partial class MediaPlatform
{
    public static partial ICameraCapture CreateCamera();
    public static partial IScreenCapture CreateScreenCapture();
    public static partial IAudioEngine CreateAudioEngine();
    public static partial IReadOnlyList<string> GetMicrophones();

    /// <summary>Runtime permission for the camera (always true on Windows: privacy settings apply instead).</summary>
    public static partial Task<bool> RequestCameraAccessAsync();

    /// <summary>Runtime permission for the microphone.</summary>
    public static partial Task<bool> RequestMicrophoneAccessAsync();

    /// <summary>
    /// Everything the OS needs before screen capture can start. On Android this shows the system
    /// "start recording/casting" consent and starts the required foreground service.
    /// Returns false if the user declined.
    /// </summary>
    public static partial Task<bool> PrepareScreenCaptureAsync();

    /// <summary>Releases what <see cref="PrepareScreenCaptureAsync"/> set up.</summary>
    public static partial void OnScreenShareStopped();

    public static partial string GetDefaultRecordingFolder();

    /// <summary>Lets the user get at finished recordings (Explorer on Windows, share sheet on Android).</summary>
    public static partial Task RevealRecordingsAsync(IReadOnlyList<string> files);
}
