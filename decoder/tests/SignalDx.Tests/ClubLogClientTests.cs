using SignalDx.Logging;
using SignalDx.Models;
using Xunit;

namespace SignalDx.Tests;

public class ClubLogClientTests
{
    static QsoEntry SampleQso() => new()
    {
        UtcStart = new DateTime(2026, 1, 2, 14, 3, 0, DateTimeKind.Utc),
        UtcEnd = new DateTime(2026, 1, 2, 14, 4, 0, DateTimeKind.Utc),
        DxCall = "ZS6MGM",
        DxGrid = "KG43CV",
        Mode = "FT8",
        Band = "20m",
        DialMhz = 14.074,
        MyCall = "K9CJS",
        MyGrid = "EN52XW",
        SentRst = "-10",
        RcvdRst = "-12"
    };

    [Fact]
    public void BuildPayload_UsesRestFieldNames()
    {
        string json = ClubLogClient.BuildPayload(SampleQso(), "K9CJS");
        Assert.Contains("\"call\":\"K9CJS\"", json);
        Assert.Contains("\"dxcall\":\"ZS6MGM\"", json);
        Assert.Contains("\"datetime\":\"2026-01-02T14:03:00Z\"", json);
        Assert.Contains("\"band\":\"20m\"", json);
        Assert.Contains("\"mode\":\"FT8\"", json);
        Assert.Contains("\"grid\":\"KG43CV\"", json);
        Assert.Contains("\"datetime_off\":\"2026-01-02T14:04:00Z\"", json);
        Assert.DoesNotContain("password", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("email", json, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void UserAgent_IncludesCallsign()
    {
        string ua = ClubLogClient.UserAgent("K9CJS");
        Assert.StartsWith("SignalDx/", ua);
        Assert.EndsWith("(K9CJS)", ua);
    }

    [Fact]
    public void InterpretResponse_AcceptsCreated()
    {
        var (ok, msg) = ClubLogClient.InterpretResponse(201,
            "{\"status\":\"created\",\"qsoid\":123,\"message\":\"QSO created\"}");
        Assert.True(ok);
        Assert.Contains("OK", msg, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void InterpretResponse_AcceptsDuplicate()
    {
        var (ok, msg) = ClubLogClient.InterpretResponse(200,
            "{\"status\":\"duplicate\",\"message\":\"duplicate\"}");
        Assert.True(ok);
        Assert.Contains("duplicate", msg, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void InterpretResponse_RejectsUnauthorized()
    {
        var (ok, msg) = ClubLogClient.InterpretResponse(401,
            "{\"error\":{\"code\":\"unauthorized\",\"message\":\"bad token\"}}");
        Assert.False(ok);
        Assert.Contains("token", msg, StringComparison.OrdinalIgnoreCase);
    }
}
