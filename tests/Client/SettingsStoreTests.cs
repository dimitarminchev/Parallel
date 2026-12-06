using Parallel.Client.Linux.Platform;
using Parallel.Client.Session;

namespace Parallel.Tests;

/// <summary>The settings stores behind <see cref="ClientPlatform.Settings"/>: in-memory and the Linux client's JSON file.</summary>
public sealed class SettingsStoreTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "parallel-settings-" + Guid.NewGuid().ToString("N"));
    private string FilePath => Path.Combine(_folder, "parallel", "settings.json");

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public void Memory_store_returns_defaults_then_saved_values()
    {
        var store = new MemorySettingsStore();
        Assert.Equal("x", store.Get("Host", "x"));
        store.Set("Host", "10.0.0.5");
        store.Set("Port", 6000);
        Assert.Equal("10.0.0.5", store.Get("Host", "x"));
        Assert.Equal(6000, store.Get("Port", 5050));
    }

    [Fact]
    public void Json_store_creates_the_folder_and_reads_back_every_supported_type()
    {
        var store = new JsonSettingsStore(FilePath);
        store.Set("Host", "192.168.1.20");
        store.Set("Port", 5051);
        store.Set("Muted", true);
        store.Set<string?>("CameraDeviceId", null);

        Assert.True(File.Exists(FilePath));
        Assert.False(File.Exists(FilePath + ".tmp"));

        var reopened = new JsonSettingsStore(FilePath);
        Assert.Equal("192.168.1.20", reopened.Get("Host", "127.0.0.1"));
        Assert.Equal(5051, reopened.Get("Port", 5050));
        Assert.True(reopened.Get("Muted", false));
        Assert.Null(reopened.Get<string?>("CameraDeviceId", null));
        Assert.Equal("team", reopened.Get("Room", "team"));
    }

    [Fact]
    public void Json_store_falls_back_to_defaults_for_a_wrong_type()
    {
        var store = new JsonSettingsStore(FilePath);
        store.Set("Port", "not a number");
        Assert.Equal(5050, new JsonSettingsStore(FilePath).Get("Port", 5050));
    }

    [Fact]
    public void Json_store_ignores_a_damaged_file_and_replaces_it_on_save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, "{ this is not json");

        var store = new JsonSettingsStore(FilePath);
        Assert.Equal("team", store.Get("Room", "team"));
        store.Set("Room", "design");
        Assert.Equal("design", new JsonSettingsStore(FilePath).Get("Room", "team"));
    }

    [Fact]
    public void Json_store_rejects_types_it_cannot_store()
    {
        var store = new JsonSettingsStore(FilePath);
        Assert.Throws<NotSupportedException>(() => store.Set("When", DateTime.Now));
    }

    [Fact]
    public void Default_path_follows_xdg_config_home()
    {
        string? saved = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
        try
        {
            Environment.SetEnvironmentVariable("XDG_CONFIG_HOME", _folder);
            Assert.Equal(FilePath, JsonSettingsStore.DefaultPath());
        }
        finally
        {
            Environment.SetEnvironmentVariable("XDG_CONFIG_HOME", saved);
        }
    }
}
