using System;
using System.IO;

namespace STS2Mobile.Android;

// PC stand-in for the Android app paths: everything lives in the mod's own folder, so the tests never touch the
// player's settings.save (the render_* options are read from launcher/settings.save next to the DLL)
public static class AppPaths
{
    private static string _dataDir;

    public static string DataDir => _dataDir ??= ResolveDataDir();

    public static string SettingsPath => Path.Combine(DataDir, "launcher", "settings.save");

    private static string ResolveDataDir()
    {
        var location = typeof(AppPaths).Assembly.Location;
        var dir = string.IsNullOrEmpty(location)
            ? Path.Combine(AppContext.BaseDirectory, "mods", "STS2PcSmoke")
            : Path.GetDirectoryName(location);
        Directory.CreateDirectory(Path.Combine(dir, "launcher"));
        return dir;
    }
}
