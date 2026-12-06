using System.Text.Json;
using System.Text.Json.Nodes;
using Parallel.Client.Session;

namespace Parallel.Client.Linux.Platform;

/// <summary>Settings as a small JSON file, by default $XDG_CONFIG_HOME/parallel/settings.json (~/.config/parallel).</summary>
public sealed class JsonSettingsStore : ISettingsStore
{
    private readonly string _path;
    private readonly JsonObject _values;

    public JsonSettingsStore(string? path = null)
    {
        _path = path ?? DefaultPath();
        _values = Load(_path);
    }

    public static string DefaultPath()
    {
        string? config = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
        if (string.IsNullOrEmpty(config))
            config = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");
        return Path.Combine(config, "parallel", "settings.json");
    }

    private static JsonObject Load(string path)
    {
        try
        {
            if (File.Exists(path) && JsonNode.Parse(File.ReadAllText(path)) is JsonObject values) return values;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // Unreadable or damaged: start from the defaults; the next save replaces the file.
        }
        return new JsonObject();
    }

    public T Get<T>(string key, T defaultValue)
    {
        if (!_values.TryGetPropertyValue(key, out var node) || node is null) return defaultValue;
        try
        {
            return node.GetValueKind() switch
            {
                JsonValueKind.String when typeof(T) == typeof(string) => (T)(object)node.GetValue<string>(),
                JsonValueKind.Number when typeof(T) == typeof(int) => (T)(object)node.GetValue<int>(),
                JsonValueKind.True or JsonValueKind.False when typeof(T) == typeof(bool) => (T)(object)node.GetValue<bool>(),
                _ => defaultValue,
            };
        }
        catch (Exception ex) when (ex is FormatException or InvalidOperationException)
        {
            return defaultValue;
        }
    }

    public void Set<T>(string key, T value)
    {
        _values[key] = value switch
        {
            null => null,
            string s => JsonValue.Create(s),
            int i => JsonValue.Create(i),
            bool b => JsonValue.Create(b),
            _ => throw new NotSupportedException($"Setting {key}: type {typeof(T).Name} is not supported."),
        };
        Save();
    }

    private void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        string temp = _path + ".tmp";
        File.WriteAllText(temp, _values.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temp, _path, overwrite: true);   // never leaves a half-written file
    }
}
