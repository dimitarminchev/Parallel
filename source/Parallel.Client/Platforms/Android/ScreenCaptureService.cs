using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;

namespace Parallel.Client.Droid;

/// <summary>
/// Foreground service required by Android 10+ for MediaProjection. It only shows the ongoing
/// "Parallel is sharing your screen" notification; capture itself runs in AndroidScreenCapture.
/// </summary>
[Service(Exported = false, ForegroundServiceType = ForegroundService.TypeMediaProjection)]
public sealed class ScreenCaptureService : Service
{
    private const string ChannelId = "screen_share";
    private const int NotificationId = 4201;
    private static TaskCompletionSource? _started;

    /// <summary>Starts the service and waits until it is in the foreground (required before getMediaProjection on Android 14).</summary>
    public static Task StartAsync(Context context)
    {
        _started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        context.StartForegroundService(new Intent(context, typeof(ScreenCaptureService)));
        return _started.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    public static void Stop(Context context) => context.StopService(new Intent(context, typeof(ScreenCaptureService)));

    public override IBinder? OnBind(Intent? intent) => null;

    public override StartCommandResult OnStartCommand(Intent? intent, StartCommandFlags flags, int startId)
    {
        var manager = (NotificationManager)GetSystemService(NotificationService)!;
        manager.CreateNotificationChannel(new NotificationChannel(ChannelId, "Screen sharing", NotificationImportance.Low));

        var launch = PackageManager!.GetLaunchIntentForPackage(PackageName!);
        var tap = PendingIntent.GetActivity(this, 0, launch, PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent);
        var notification = new Notification.Builder(this, ChannelId)
            .SetContentTitle("Parallel is sharing your screen")!
            .SetContentText("Tap to return to the meeting")!
            .SetSmallIcon(Resource.Drawable.ic_screen)!   // the Screen button's icon (Resources/Images/ic_screen.svg)
            .SetOngoing(true)!
            .SetContentIntent(tap)!
            .Build()!;

        if (OperatingSystem.IsAndroidVersionAtLeast(29))
            StartForeground(NotificationId, notification, ForegroundService.TypeMediaProjection);
        else
            StartForeground(NotificationId, notification);

        _started?.TrySetResult();
        return StartCommandResult.NotSticky;
    }

    public override void OnDestroy()
    {
        StopForeground(StopForegroundFlags.Remove);
        base.OnDestroy();
    }
}
