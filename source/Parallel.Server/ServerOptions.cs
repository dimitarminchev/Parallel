using System.Net;

namespace Parallel.Server;

public sealed class ServerOptions
{
    public int Port { get; init; } = 5050;
    public IPAddress BindAddress { get; init; } = IPAddress.Any;

    /// <summary>How many of the loudest participants per room have their audio forwarded.</summary>
    public int MaxActiveSpeakers { get; init; } = 4;

    /// <summary>A client that sends nothing (not even a ping) for this long is disconnected.</summary>
    public TimeSpan IdleTimeout { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>A single socket write that takes longer than this disconnects the client.</summary>
    public TimeSpan WriteTimeout { get; init; } = TimeSpan.FromSeconds(20);

    public static ServerOptions? Parse(string[] args)
    {
        int port = 5050, speakers = 4;
        IPAddress bind = IPAddress.Any;
        for (int i = 0; i < args.Length; i++)
        {
            string? Next() => i + 1 < args.Length ? args[++i] : null;
            switch (args[i])
            {
                case "--port" when int.TryParse(Next(), out var p) && p is >= 0 and < 65536: port = p; break;
                case "--bind" when IPAddress.TryParse(Next(), out var a): bind = a; break;
                case "--speakers" when int.TryParse(Next(), out var s) && s > 0: speakers = s; break;
                default: return null;
            }
        }
        return new ServerOptions { Port = port, BindAddress = bind, MaxActiveSpeakers = speakers };
    }
}
