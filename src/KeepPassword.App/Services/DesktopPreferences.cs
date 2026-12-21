using KeepPassword.Core.Paths;

namespace KeepPassword.App.Services;

internal static class DesktopPreferences
{
    public static CacheDirectory.DesktopOptions Current { get; private set; } = new();

    public static void Initialize() => Current = CacheDirectory.GetDesktopOptions(CacheDirectory.SettingsFile());

    public static void Save(CacheDirectory.DesktopOptions options)
    {
        if (options == Current) return;
        CacheDirectory.SetDesktopOptions(CacheDirectory.SettingsFile(), options);
        Current = options;
    }
}
