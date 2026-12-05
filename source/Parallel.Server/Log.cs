namespace Parallel.Server;

internal static class Log
{
    private static readonly object Gate = new();

    public static void Info(string message) => Write(ConsoleColor.Gray, "INF", message);
    public static void Warn(string message) => Write(ConsoleColor.Yellow, "WRN", message);
    public static void Error(string message) => Write(ConsoleColor.Red, "ERR", message);

    private static void Write(ConsoleColor color, string level, string message)
    {
        lock (Gate)
        {
            Console.ForegroundColor = color;
            Console.WriteLine($"{DateTime.Now:HH:mm:ss.fff} {level} {message}");
            Console.ResetColor();
        }
    }
}
