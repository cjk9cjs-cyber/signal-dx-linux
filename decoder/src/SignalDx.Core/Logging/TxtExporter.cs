using System.Globalization;
using System.Text;
using SignalDx.Models;

namespace SignalDx.Logging;

public static class TxtExporter
{
    const string Header =
        "UTC Date/Time    Band   Mode   DX Call      DX Grid  Sent  Rcvd  Freq (MHz)   My Call    My Grid  Comment";

    public static string ToText(IEnumerable<QsoEntry> entries)
    {
        var sb = new StringBuilder();
        sb.AppendLine("Signal DX QSO export");
        sb.AppendLine(Header);
        foreach (var e in entries)
            sb.AppendLine(ToLine(e).TrimEnd());
        return sb.ToString();
    }

    public static void WriteAll(string path, IEnumerable<QsoEntry> entries) =>
        File.WriteAllText(path, ToText(entries), Encoding.UTF8);

    static string ToLine(QsoEntry e)
    {
        var inv = CultureInfo.InvariantCulture;
        var start = DateTime.SpecifyKind(e.UtcStart, DateTimeKind.Utc);
        return string.Join("  ",
            start.ToString("yyyy-MM-dd HH:mm", inv).PadRight(16),
            Cell(e.Band, 5),
            Cell(e.Mode, 6),
            Cell(e.DxCall, 11),
            Cell(e.DxGrid, 6),
            Cell(e.SentRst, 4),
            Cell(e.RcvdRst, 4),
            e.DialMhz.ToString("0.000000", inv).PadRight(11),
            Cell(e.MyCall, 10),
            Cell(e.MyGrid, 6),
            e.Comment ?? "");
    }

    static string Cell(string? value, int width) => (value ?? "").Trim().PadRight(width);
}
