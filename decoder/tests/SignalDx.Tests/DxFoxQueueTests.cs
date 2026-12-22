using SignalDx.Ft8;
using SignalDx.Models;
using Xunit;

namespace SignalDx.Tests;

public class DxFoxQueueTests
{
    static StationSettings Station() => new() { MyCall = "K9CJS", MyGrid = "EN52" };

    static DecodeHit Hit(string message, int hz = 1500, double snr = -12) => new()
    {
        Utc = DateTime.UtcNow,
        Mode = "FT8",
        Hz = hz,
        SnrDb = snr,
        Dt = 0.1,
        Message = message,
        DxCall = message.Split(' ')[1],
        IsToMe = true
    };

    [Fact]
    public void GridCall_QueuesReportOnFirstStream()
    {
        var fox = new DxFoxQueue();
        var station = Station();
        Assert.True(fox.TryObserve(Hit("K9CJS W1ABC FN42"), station, out _));
        var streams = fox.BuildStreams(station, 300, 5, "CQ K9CJS EN52");
        Assert.Equal(2, streams.Count);
        Assert.Equal("W1ABC K9CJS -12", streams[0].Message);
        Assert.Equal(300, streams[0].Hz);
        Assert.Equal("CQ K9CJS EN52", streams[1].Message);
        Assert.Equal(360, streams[1].Hz);
    }

    [Fact]
    public void RogerReport_QueuesRr73()
    {
        var fox = new DxFoxQueue();
        var station = Station();
        fox.TryObserve(Hit("K9CJS W1ABC FN42"), station, out _);
        Assert.True(fox.TryObserve(Hit("K9CJS W1ABC R-08", snr: -8), station, out _));
        var streams = fox.BuildStreams(station, 400, 1, "CQ K9CJS EN52");
        Assert.Single(streams);
        Assert.Equal("W1ABC K9CJS RR73", streams[0].Message);
        Assert.Equal(400, streams[0].Hz);
    }

    [Fact]
    public void TwoCallers_GetSpacedStreams()
    {
        var fox = new DxFoxQueue();
        var station = Station();
        fox.TryObserve(Hit("K9CJS W1ABC FN42", 1200), station, out _);
        fox.TryObserve(Hit("K9CJS K2XYZ EM12", 1800, -5), station, out _);
        var streams = fox.BuildStreams(station, 300, 5, "CQ K9CJS EN52");
        Assert.Equal(3, streams.Count);
        Assert.Equal(300, streams[0].Hz);
        Assert.Equal(360, streams[1].Hz);
        Assert.Equal(420, streams[2].Hz);
        Assert.Contains(streams, s => s.Message.StartsWith("W1ABC "));
        Assert.Contains(streams, s => s.Message.StartsWith("K2XYZ "));
    }

    [Fact]
    public void Their73_AfterRr73_DropsCallerAndAsksLog()
    {
        var fox = new DxFoxQueue();
        var station = Station();
        fox.TryObserve(Hit("K9CJS W1ABC FN42"), station, out _);
        fox.TryObserve(Hit("K9CJS W1ABC R-08"), station, out _);
        fox.RecordTransmitted([("W1ABC K9CJS RR73", 300)]);
        Assert.True(fox.TryObserve(Hit("K9CJS W1ABC 73"), station, out string? logCall));
        Assert.Equal("W1ABC", logCall);
        Assert.Equal(0, fox.ActiveCount);
    }
}
