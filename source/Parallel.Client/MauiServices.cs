using Parallel.Client.Session;

namespace Parallel.Client;

/// <summary>Connects the shared session code (<see cref="ClientPlatform"/>) to MAUI on Windows and Android.</summary>
public static class MauiServices
{
    public static void Configure()
    {
        ClientPlatform.IsPhone = DeviceInfo.Idiom == DeviceIdiom.Phone;
        // Android: the phone name (e.g. "Galaxy S25"), not the internal Linux user.
        ClientPlatform.DefaultDisplayName = DeviceInfo.Platform == DevicePlatform.Android ? DeviceInfo.Current.Name : Environment.UserName;
        ClientPlatform.Settings = new PreferencesStore();
    }
}

/// <summary>Posts to a MAUI <see cref="IDispatcher"/>.</summary>
public sealed class MauiUiDispatcher(IDispatcher dispatcher) : IUiDispatcher
{
    public void Post(Action action) => dispatcher.Dispatch(action);
}

/// <summary>Settings in MAUI <see cref="Preferences"/> (the registry-like app settings on each platform).</summary>
internal sealed class PreferencesStore : ISettingsStore
{
    public T Get<T>(string key, T defaultValue) => Preferences.Default.Get(key, defaultValue);
    public void Set<T>(string key, T value) => Preferences.Default.Set(key, value);
}
