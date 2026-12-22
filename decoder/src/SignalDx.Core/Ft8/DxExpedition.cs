using SignalDx.Models;

namespace SignalDx.Ft8;

/// <summary>
/// FT8 DXpedition (Fox / Hound) helpers matching WSJT-X and JTDX contest:
/// Fox TX 300–900 Hz, Hounds call 1000–4000 Hz, R+report on the Fox frequency.
/// </summary>
public static class DxExpedition
{
    public const string None = "None";
    public const string Hound = "Hound";
    public const string Fox = "Fox";

    public const int FoxTxMinHz = 300;
    public const int FoxTxMaxHz = 900;
    public const int FoxStreamSpacingHz = 60;
    public const int HoundCallMinHz = 1000;
    public const int HoundCallMaxHz = 4000;
    public const int MaxFoxStreams = 5;

    public static string Normalize(string? mode)
    {
        if (string.Equals(mode, Hound, StringComparison.OrdinalIgnoreCase)) return Hound;
        if (string.Equals(mode, Fox, StringComparison.OrdinalIgnoreCase)) return Fox;
        return None;
    }

    public static bool IsHound(StationSettings station) =>
        Normalize(station.DxExpeditionMode) == Hound;

    public static bool IsFox(StationSettings station) =>
        Normalize(station.DxExpeditionMode) == Fox;

    public static bool IsActive(StationSettings station) =>
        IsHound(station) || IsFox(station);

    public static int ClampFoxTxHz(int hz) =>
        Math.Clamp(hz, FoxTxMinHz, FoxTxMaxHz);

    public static int ClampHoundCallHz(int hz)
    {
        if (hz < HoundCallMinHz) return 1500;
        return Math.Clamp(hz, HoundCallMinHz, HoundCallMaxHz);
    }

    public static int FoxStreamHz(int baseHz, int streamIndex)
    {
        int hz = ClampFoxTxHz(baseHz) + Math.Max(0, streamIndex) * FoxStreamSpacingHz;
        return Math.Clamp(hz, FoxTxMinHz, FoxTxMaxHz);
    }

    public static int ClampFoxStreams(int n) => Math.Clamp(n, 1, MaxFoxStreams);
}