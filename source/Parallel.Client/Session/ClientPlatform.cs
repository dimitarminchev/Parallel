namespace Parallel.Client.Session;

/// <summary>Runs work on the UI thread. Each app (MAUI, Linux) supplies its own.</summary>
public interface IUiDispatcher
{
    void Post(Action action);
}

/// <summary>Persists the user's settings. Each app supplies its own store.</summary>
public interface ISettingsStore
{
    T Get<T>(string key, T defaultValue);
    void Set<T>(string key, T value);
}

/// <summary>
/// What the shared session code needs to know about the app it runs in. The MAUI app (Windows, Android)
/// and the Linux app set these at startup, before the first <see cref="ClientSettings"/> is created.
/// </summary>
public static class ClientPlatform
{
    /// <summary>Phones show fewer tiles per page and record at a lower default quality.</summary>
    public static bool IsPhone { get; set; }

    /// <summary>The name proposed in the lobby the first time.</summary>
    public static string DefaultDisplayName { get; set; } = Environment.UserName;

    public static ISettingsStore Settings { get; set; } = new MemorySettingsStore();
}

/// <summary>Keeps settings in memory only (tests, or before an app has configured a store).</summary>
public sealed class MemorySettingsStore : ISettingsStore
{
    private readonly Dictionary<string, object?> _values = new();

    public T Get<T>(string key, T defaultValue) =>
        _values.TryGetValue(key, out var value) && value is T typed ? typed : defaultValue;

    public void Set<T>(string key, T value) => _values[key] = value;
}
