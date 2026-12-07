using System.Runtime.InteropServices;
using SignalDx.Services;

namespace SignalDx.Ft8;

public static class JtdxPaths
{
    public static string? FindJt9(string? preferred = null)
    {
        var candidates = new List<string>();

        if (!string.IsNullOrWhiteSpace(preferred))
        {
            if (File.Exists(preferred))
                return preferred;
            string? dir = Directory.Exists(preferred) ? preferred : Path.GetDirectoryName(preferred);
            if (!string.IsNullOrWhiteSpace(dir))
            {
                ToolSearch.AddNamed(candidates, dir, "jtdxjt9.exe");
                ToolSearch.AddNamed(candidates, dir, "jt9.exe");
            }
        }

        // Installer-bundled decoder (complete package).
        if (BundledTools.JtdxJt9Path is string bundled)
            candidates.Add(bundled);

        // Prefer contest / builds that expose -8 / -4 FT8/FT4 file mode.
        candidates.Add(@"C:\JTDX_contest\bin\jtdxjt9.exe");
        candidates.Add(@"C:\JTDX64\159\bin\jtdxjt9.exe");

        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            foreach (var root in new[]
                     {
                         @"C:\",
                         Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                         Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                         Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
                     })
            {
                if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) continue;
                try
                {
                    foreach (var dir in Directory.EnumerateDirectories(root, "JTDX*", SearchOption.TopDirectoryOnly))
                    {
                        candidates.Add(Path.Combine(dir, "bin", "jtdxjt9.exe"));
                        candidates.Add(Path.Combine(dir, "jtdxjt9.exe"));
                        try
                        {
                            foreach (var sub in Directory.EnumerateDirectories(dir, "*", SearchOption.TopDirectoryOnly))
                                candidates.Add(Path.Combine(sub, "bin", "jtdxjt9.exe"));
                        }
                        catch
                        {
                            // ignore
                        }
                    }
                }
                catch
                {
                    // ignore permission issues
                }
            }
        }

        string? pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrWhiteSpace(pathEnv))
        {
            foreach (var part in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                string d = part.Trim().Trim('"');
                ToolSearch.AddNamed(candidates, d, "jtdxjt9.exe");
                ToolSearch.AddNamed(candidates, d, "jt9.exe");
            }
        }

        ToolSearch.AddPathAndUnixRoots(candidates, "jtdxjt9.exe");
        ToolSearch.AddPathAndUnixRoots(candidates, "jt9.exe");

        return candidates
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault(File.Exists);
    }
}
