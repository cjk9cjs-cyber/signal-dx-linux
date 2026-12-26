using Avalonia.Media;
using Avalonia.Media.Imaging;
using SignalDx.Models;

namespace SignalDx;

public sealed class DecodeRow
{
    public required string Time { get; init; }
    public required string Snr { get; init; }
    public required string Dt { get; init; }
    public required string Hz { get; init; }
    public required string Miles { get; init; }
    public required string Country { get; init; }
    public required string State { get; init; }
    public required string FlagBadge { get; init; }
    public required string Message { get; init; }
    public required IBrush Brush { get; init; }
    public Bitmap? Flag { get; init; }
    public bool IsWanted { get; init; }
    public bool IsPreviouslyWorked { get; init; }
    public required DecodeHit Hit { get; init; }

    public static DecodeRow From(DecodeHit hit)
    {
        bool light = ThemeService.IsLight;
        string color = hit.IsWanted ? (light ? "#B42318" : "#FF4545")
            : hit.IsToMe ? (light ? "#8A6800" : "#FFD400")
            : hit.IsWorking ? (light ? "#146B38" : "#4FCF8A")
            : hit.IsPreviouslyWorked ? (light ? "#5A6A7C" : "#6B7C92")
            : hit.IsCq ? (light ? "#1A7A42" : "#4FCF8A")
            : (light ? "#111111" : "#E7EEF8");
        return new DecodeRow
        {
            Time = hit.Utc.ToUniversalTime().ToString("HH:mm:ss"),
            Snr = hit.SnrDb.ToString("+0;-0;0"),
            Dt = hit.Dt.ToString("+0.0;-0.0;0.0"),
            Hz = hit.Hz.ToString(),
            Miles = hit.DistanceText,
            Country = hit.CountryText,
            State = hit.StateText,
            FlagBadge = hit.FlagStateBadge,
            Message = hit.Message,
            Brush = new SolidColorBrush(Color.Parse(color)),
            Flag = FlagImages.Get(hit.FlagImageKey),
            IsWanted = hit.IsWanted,
            IsPreviouslyWorked = hit.IsPreviouslyWorked,
            Hit = hit
        };
    }
}

public sealed class MacroLine
{
    public MacroLine(TxMacro macro, string preview)
    {
        Macro = macro;
        Label = macro.Label;
        Preview = preview;
        IsCustom = macro.Kind == TxMacroKind.Custom;
        CustomId = macro.CustomId;
    }

    public TxMacro Macro { get; }
    public string Label { get; }
    public string Preview { get; }
    public bool IsCustom { get; }
    public string? CustomId { get; }
}
