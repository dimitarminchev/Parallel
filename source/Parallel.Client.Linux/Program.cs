using System.Diagnostics;
using Avalonia;
using Avalonia.Threading;
using Parallel.Client.Linux.Platform;
using Parallel.Client.Session;

namespace Parallel.Client.Linux;

public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Contains("--version"))
        {
            Console.WriteLine($"Parallel client {typeof(Program).Assembly.GetName().Version?.ToString(2)}");
            return 0;
        }
        // PARALLEL_DEBUG=1 prints diagnostics (device errors, stream problems) to the terminal.
        if (Environment.GetEnvironmentVariable("PARALLEL_DEBUG") == "1") Trace.Listeners.Add(new ConsoleTraceListener(useErrorStream: true));

        ClientPlatform.IsPhone = false;
        ClientPlatform.DefaultDisplayName = Environment.UserName;
        ClientPlatform.Settings = new JsonSettingsStore();

        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .With(new X11PlatformOptions { WmClass = "parallel-client" })   // matches StartupWMClass in the .desktop file
            .LogToTrace();
}

/// <summary>Posts to Avalonia's UI thread.</summary>
internal sealed class AvaloniaUiDispatcher : IUiDispatcher
{
    public static readonly AvaloniaUiDispatcher Instance = new();
    public void Post(Action action) => Dispatcher.UIThread.Post(action);
}
