using Windows.Foundation.Collections;
using Windows.Storage;

namespace MusicPlayer.Helpers;

/// <summary>
/// Pengaturan kecil yang diingat walaupun aplikasi ditutup (volume, shuffle, repeat).
/// Disimpan di LocalSettings milik aplikasi packaged ini.
/// </summary>
public static class AppSettings
{
#if APPMUS_PROFILE_SCAN
    private static readonly IPropertySet Values = new PropertySet
    {
        ["ExclusiveMode"] = false,
        ["CloseToTray"] = false,
        ["Autoplay"] = false,
    };
#else
    private static IPropertySet Values => ApplicationData.Current.LocalSettings.Values;
#endif

    public static T Get<T>(string key, T fallback) =>
        Values.TryGetValue(key, out object? value) && value is T typed ? typed : fallback;

    public static void Set<T>(string key, T value) where T : notnull => Values[key] = value;
}
