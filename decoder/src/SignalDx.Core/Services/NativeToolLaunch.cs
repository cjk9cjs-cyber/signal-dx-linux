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
        EnsureExecutable(executablePath);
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

    /// <summary>
    /// Linux file managers often unzip tools as mode 644. The process then fails with
    /// "Permission denied" even though the file is present.
    /// </summary>
    public static void EnsureExecutable(string path)
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS()) return;
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;
        try
        {
            UnixFileMode mode = File.GetUnixFileMode(path);
            const UnixFileMode exec = UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;
            if ((mode & UnixFileMode.UserExecute) != 0) return;
            File.SetUnixFileMode(path, mode | exec);
        }
        catch
        {
            // Launch reports permission denied if the bit cannot be set.
        }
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
