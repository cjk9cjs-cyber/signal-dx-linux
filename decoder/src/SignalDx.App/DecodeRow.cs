using Avalonia.Media;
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
    public required string Message { get; init; }
    public required IBrush Brush { get; init; }
    public required DecodeHit Hit { get; init; }

    public static DecodeRow From(DecodeHit hit)
    {
        string color = hit.IsToMe ? "#F2C14E" : hit.IsCq ? "#7DFFB3" : "#E7EEF6";
        return new DecodeRow
        {
            Time = hit.Utc.ToUniversalTime().ToString("HH:mm:ss"),
            Snr = hit.SnrDb.ToString("+0;-0;0"),
            Dt = hit.Dt.ToString("+0.0;-0.0;0.0"),
            Hz = hit.Hz.ToString(),
            Miles = hit.DistanceText,
            Country = hit.CountryText,
            Message = hit.Message,
            Brush = new SolidColorBrush(Color.Parse(color)),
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
    }

    public TxMacro Macro { get; }
    public string Label { get; }
    public string Preview { get; }
}
