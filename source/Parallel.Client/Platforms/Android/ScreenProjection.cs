using Android.App;
using Android.Content;
using Android.Media.Projection;
using Android.OS;

namespace Parallel.Client.Droid;

/// <summary>
/// Owns the MediaProjection for one screen-sharing session:
/// system consent dialog -> foreground service -> projection (the order Android 14 requires).
/// A projection can only be used once, so every share asks for consent again.
/// </summary>
internal static class ScreenProjection
{
    private const int ConsentRequestCode = 0x5C2;
    private static TaskCompletionSource<(Result Result, Intent? Data)>? _consent;
    private static volatile bool _active;

    public static MediaProjection? Current { get; private set; }

    /// <summary>False once the user (or the system) stopped the projection.</summary>
    public static bool IsActive => _active && Current != null;

    /// <summary>Must run on the UI thread.</summary>
    public static async Task<bool> PrepareAsync()
    {
        Release();
        var activity = Platform.CurrentActivity ?? throw new InvalidOperationException("No foreground activity.");

        // Android 13+: the sharing notification is only visible with notification permission (sharing works either way).
        if (OperatingSystem.IsAndroidVersionAtLeast(33))
            await Permissions.RequestAsync<Permissions.PostNotifications>();

        var manager = (MediaProjectionManager)activity.GetSystemService(Context.MediaProjectionService)!;
        _consent = new TaskCompletionSource<(Result, Intent?)>(TaskCreationOptions.RunContinuationsAsynchronously);
        activity.StartActivityForResult(manager.CreateScreenCaptureIntent(), ConsentRequestCode);
        var (result, data) = await _consent.Task;
        if (result != Result.Ok || data is null) return false;

        await ScreenCaptureService.StartAsync(activity);
        var projection = manager.GetMediaProjection((int)result, data);
        if (projection is null)
        {
            ScreenCaptureService.Stop(activity);
            return false;
        }

        // Android 14 requires a callback to be registered before creating the virtual display.
        projection.RegisterCallback(new StopCallback(), new Handler(Looper.MainLooper!));
        Current = projection;
        _active = true;
        return true;
    }

    /// <summary>Forwarded from MainActivity.OnActivityResult.</summary>
    public static void OnActivityResult(int requestCode, Result resultCode, Intent? data)
    {
        if (requestCode == ConsentRequestCode) _consent?.TrySetResult((resultCode, data));
    }

    public static void Release()
    {
        _active = false;
        var projection = Current;
        Current = null;
        try { projection?.Stop(); } catch { }
        ScreenCaptureService.Stop(Android.App.Application.Context);
    }

    private sealed class StopCallback : MediaProjection.Callback
    {
        // User tapped "Stop sharing" in the status bar / cast tile, or the system revoked it.
        public override void OnStop() => _active = false;
    }
}
