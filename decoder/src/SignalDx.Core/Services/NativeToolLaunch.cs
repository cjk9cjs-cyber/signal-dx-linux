using System.Diagnostics;

namespace SignalDx.Services;

/// <summary>
/// Bundled JTDX, WSJT-X, and Hamlib binaries keep their libraries beside the executable.
/// Windows searches that folder automatically. Linux and macOS need the library path set.
/// </summary>
public static class NativeToolLaunch
{
    public static void ApplySearchPath(ProcessStartInfo psi, string executablePath)
    {
        string? dir = Path.GetDirectoryName(executablePath);
        if (string.IsNullOrWhiteSpace(dir)) return;

        if (OperatingSystem.IsLinux())
            Prepend(psi, "LD_LIBRARY_PATH", dir);
        else if (OperatingSystem.IsMacOS())
            Prepend(psi, "DYLD_LIBRARY_PATH", dir);

        if (!OperatingSystem.IsLinux()) return;

        psi.Environment["QT_QPA_PLATFORM"] = "offscreen";
        string plugins = Path.Combine(dir, "plugins");
        if (Directory.Exists(plugins))
            psi.Environment["QT_PLUGIN_PATH"] = plugins;
    }

    static void Prepend(ProcessStartInfo psi, string key, string dir)
    {
        string existing = "";
        if (psi.Environment.TryGetValue(key, out string? current) && !string.IsNullOrEmpty(current))
            existing = current;
        else
            existing = Environment.GetEnvironmentVariable(key) ?? "";

        psi.Environment[key] = string.IsNullOrEmpty(existing)
            ? dir
            : dir + Path.PathSeparator + existing;
    }
}
