using SignalDx.Ft8;
using SignalDx.Models;
using Xunit;

namespace SignalDx.Tests;

public class AutoSequencerHoundTests
{
    static StationSettings HoundStation() => new()
    {
        MyCall = "K9CJS",
        MyGrid = "EN52",
        DxExpeditionMode = DxExpedition.Hound
    };

    [Fact]
    public void AfterCallingFox_ReportAdvancesToRReport()
    {
        var station = HoundStation();
        var seq = new AutoSequencer();
        seq.StartWorking("KH1DX", "BL11", "-08");
        Assert.True(seq.TryAdvanceFromDecode("K9CJS KH1DX -12", station));
        Assert.Equal(QsoPhase.SentRogerReport, seq.Phase);
        Assert.Equal("KH1DX K9CJS R-12", seq.NextTxMessage(station));
    }

    [Fact]
    public void FoxRr73_QueuesPlain73InsteadOfComplete()
    {
        var station = HoundStation();
        var seq = new AutoSequencer();
        seq.StartWorking("KH1DX", "BL11", "-08");
        seq.TryAdvanceFromDecode("K9CJS KH1DX -12", station);
        Assert.True(seq.TryAdvanceFromDecode("K9CJS KH1DX RR73", station));
        Assert.Equal(QsoPhase.SendingSeventyThree, seq.Phase);
        Assert.Equal("KH1DX K9CJS 73", seq.NextTxMessage(station));
    }

    [Fact]
    public void StandardQso_FoxRr73StillCompletes()
    {
        var station = new StationSettings { MyCall = "K9CJS", MyGrid = "EN52" };
        var seq = new AutoSequencer();
        seq.StartWorking("W1ABC", "FN42", "-08");
        seq.TryAdvanceFromDecode("K9CJS W1ABC -12", station);
        Assert.True(seq.TryAdvanceFromDecode("K9CJS W1ABC RR73", station));
        Assert.Equal(QsoPhase.Complete, seq.Phase);
    }
}
