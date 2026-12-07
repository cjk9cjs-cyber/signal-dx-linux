namespace SignalDx.Services;

/// <summary>
/// Shared lookup for decoder, encoder, and CAT binaries.
/// Windows installs use the <c>.exe</c> name. Linux and macOS use the bare name on PATH
/// and in the usual /usr and home locations.
/// </summary>
public static class ToolSearch
{
    public static string UnixName(string windowsName) =>
        windowsName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? windowsName[..^4]
            : windowsName;

    public static void AddNamed(List<string> candidates, string? directory, string windowsName)
    {
        if (string.IsNullOrWhiteSpace(directory)) return;
        candidates.Add(Path.Combine(directory, windowsName));
        string unix = UnixName(windowsName);
        if (!unix.Equals(windowsName, StringComparison.OrdinalIgnoreCase))
            candidates.Add(Path.Combine(directory, unix));
    }

    public static void AddPathAndUnixRoots(List<string> candidates, string windowsName)
    {
        string? pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrWhiteSpace(pathEnv))
        {
            foreach (var part in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
                AddNamed(candidates, part.Trim().Trim('"'), windowsName);
        }

        if (OperatingSystem.IsWindows()) return;

        foreach (var root in new[] { "/usr/bin", "/usr/local/bin", "/opt/wsjtx/bin", "/opt/jtdx/bin" })
            AddNamed(candidates, root, windowsName);

        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (string.IsNullOrWhiteSpace(home)) return;
        AddNamed(candidates, Path.Combine(home, ".local", "bin"), windowsName);
        AddNamed(candidates, Path.Combine(home, "wsjtx", "bin"), windowsName);
        AddNamed(candidates, Path.Combine(home, "WSJT-X", "bin"), windowsName);
        AddNamed(candidates, Path.Combine(home, "JTDX", "bin"), windowsName);
    }

    public static string? FirstExisting(IEnumerable<string> candidates) =>
        candidates
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault(File.Exists);
}
