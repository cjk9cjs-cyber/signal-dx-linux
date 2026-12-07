namespace SignalDx.Logging;

public static class ExportPaths
{
    public static string DefaultFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Signal DX Exports");

    public static string Effective(string? configured) =>
        string.IsNullOrWhiteSpace(configured) ? DefaultFolder : configured.Trim();

    public static string Ensure(string? configured)
    {
        string dir = Effective(configured);
        Directory.CreateDirectory(dir);
        return dir;
    }
}
