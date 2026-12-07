using SignalDx.Logging;
using SignalDx.Models;
using Xunit;

namespace SignalDx.Tests;

public class TxtExporterTests
{
    [Fact]
    public void ToText_WritesOneLinePerQsoInTheOrderGiven()
    {
        var first = new QsoEntry
        {
            UtcStart = new DateTime(2026, 11, 14, 12, 30, 0, DateTimeKind.Utc),
            DxCall = "K1ABC",
            DxGrid = "FN42",
            Mode = "FT8",
            Band = "20m",
            DialMhz = 14.074,
            MyCall = "W1XYZ",
            MyGrid = "FN31",
            SentRst = "-10",
            RcvdRst = "-12",
            Comment = "Distance: 1000 mi"
        };
        var second = new QsoEntry
        {
            UtcStart = new DateTime(2026, 11, 15, 1, 5, 0, DateTimeKind.Utc),
            DxCall = "G7UTB",
            Mode = "FT4",
            Band = "40m",
            DialMhz = 7.047,
            MyCall = "W1XYZ"
        };

        string txt = TxtExporter.ToText([first, second]);
        var lines = txt.Split('\n', StringSplitOptions.RemoveEmptyEntries);

        Assert.Equal(4, lines.Length);
        Assert.StartsWith("2026-11-14 12:30", lines[2]);
        Assert.Contains("K1ABC", lines[2]);
        Assert.Contains("14.074000", lines[2]);
        Assert.StartsWith("2026-11-15 01:05", lines[3]);
        Assert.Contains("G7UTB", lines[3]);
    }
}
