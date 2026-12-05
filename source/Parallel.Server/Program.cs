using Parallel.Server;

var options = ServerOptions.Parse(args);
if (options is null)
{
    Console.WriteLine("""
        Parallel.Server

        Usage: Parallel.Server [--port 5050] [--bind 0.0.0.0] [--speakers 4]

          --port      TCP port to listen on (default 5050)
          --bind      Local address to bind (default 0.0.0.0 = all interfaces)
          --speakers  Max simultaneous audio speakers forwarded per room (default 4)
        """);
    return 1;
}

using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };

var server = new ConferenceServer(options);
try
{
    await server.RunAsync(cts.Token);
}
catch (OperationCanceledException) when (cts.IsCancellationRequested)
{
}
Log.Info("Server stopped.");
return 0;
