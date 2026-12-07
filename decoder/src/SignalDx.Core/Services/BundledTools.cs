namespace SignalDx.Services;

/// <summary>
/// Locates tools shipped under <c>{app}\Tools\</c> by the Windows installer
/// (JTDX decoder, WSJT-X ft8code and wsprd, Hamlib rigctld). HRD is not bundled.
/// </summary>
public static class BundledTools
{
    public static string Root =>
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "Tools"));

    public static string JtdxDir => Path.Combine(Root, "JTDX");
    public static string WsjtDir => Path.Combine(Root, "WSJT");
    public static string HamlibDir => Path.Combine(Root, "Hamlib");

    public static string? JtdxJt9Path => Bundled(JtdxDir, "jtdxjt9.exe");
    public static string? Ft8CodePath => Bundled(WsjtDir, "ft8code.exe");
    public static string? WsprdPath => Bundled(WsjtDir, "wsprd.exe");
    public static string? Ft4CodePath => Bundled(WsjtDir, "ft4code.exe");
    public static string? RigctldPath => Bundled(HamlibDir, "rigctld.exe");
    public static string? RigctlPath => Bundled(HamlibDir, "rigctl.exe");

    static string? Bundled(string dir, string windowsName)
    {
        var candidates = new List<string>();
        ToolSearch.AddNamed(candidates, dir, windowsName);
        return ToolSearch.FirstExisting(candidates);
    }
}
