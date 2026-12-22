using SignalDx.Ft8;
using SignalDx.Models;
using Xunit;

namespace SignalDx.Tests;

public class DxExpeditionTests
{
    [Theory]
    [InlineData(null, "None")]
    [InlineData("", "None")]
    [InlineData("hound", "Hound")]
    [InlineData("FOX", "Fox")]
    [InlineData("SuperFox", "None")]
    public void Normalize_MapsKnownModes(string? input, string expected)
    {
        Assert.Equal(expected, DxExpedition.Normalize(input));
    }

    [Fact]
    public void HoundCallHz_StaysAtOrAbove1000()
    {
        Assert.Equal(1500, DxExpedition.ClampHoundCallHz(600));
        Assert.Equal(1200, DxExpedition.ClampHoundCallHz(1200));
        Assert.Equal(4000, DxExpedition.ClampHoundCallHz(4500));
    }

    [Fact]
    public void FoxStreams_AreSpaced60HzInsideFoxWindow()
    {
        Assert.Equal(300, DxExpedition.FoxStreamHz(300, 0));
        Assert.Equal(360, DxExpedition.FoxStreamHz(300, 1));
        Assert.Equal(540, DxExpedition.FoxStreamHz(300, 4));
        Assert.Equal(900, DxExpedition.FoxStreamHz(880, 1));
    }
}