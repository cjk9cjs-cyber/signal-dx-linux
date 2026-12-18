using SignalDx.Geo;
using Xunit;

namespace SignalDx.Tests;

public class ContinentMapTests
{
    [Theory]
    [InlineData("USA", "NA")]
    [InlineData("Canada", "NA")]
    [InlineData("Brazil", "SA")]
    [InlineData("England", "EU")]
    [InlineData("Germany", "EU")]
    [InlineData("Japan", "AS")]
    [InlineData("Australia", "OC")]
    [InlineData("South Africa", "AF")]
    [InlineData("Antarctica", "AN")]
    public void FromCountry_MapsKnownLabels(string country, string continent)
    {
        Assert.Equal(continent, ContinentMap.FromCountry(country));
    }

    [Fact]
    public void FromCall_UsesPrefixCountry()
    {
        Assert.Equal("NA", ContinentMap.FromCall("K9CJS"));
        Assert.Equal("EU", ContinentMap.FromCall("G4ABC"));
        Assert.Equal("AS", ContinentMap.FromCall("JA1ABC"));
    }

    [Fact]
    public void IsBlocked_MatchesCheckedContinent()
    {
        string[] blocked = ["EU", "AS"];
        Assert.True(ContinentMap.IsBlocked(blocked, "Germany"));
        Assert.True(ContinentMap.IsCallBlocked(blocked, "DL1ABC"));
        Assert.False(ContinentMap.IsBlocked(blocked, "USA"));
        Assert.False(ContinentMap.IsCallBlocked(blocked, "W1AW"));
    }
}