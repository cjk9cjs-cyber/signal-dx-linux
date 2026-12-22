using SignalDx.Geo;
using Xunit;

namespace SignalDx.Tests;

public class UsStateTests
{
    [Theory]
    [InlineData(39.5, -89.0, "IL")]
    [InlineData(43.07, -89.4, "WI")]
    [InlineData(44.5, -89.5, "WI")]
    [InlineData(40.2, -74.6, "NJ")]
    [InlineData(40.7, -74.0, "NY")]
    [InlineData(41.5, -81.7, "OH")]
    public void FromLatLon_ReturnsStateContainingPoint(double lat, double lon, string expected)
    {
        Assert.Equal(expected, UsState.FromLatLon(lat, lon));
    }

    [Fact]
    public void FromGrid_UsesSquareCenter()
    {
        Assert.Equal("IL", UsState.FromGrid("EM59"));
    }

    [Fact]
    public void FromGrid_EN52_IsWisconsin()
    {
        Assert.Equal("WI", UsState.FromGrid("EN52"));
    }

    [Fact]
    public void Resolve_Kh6PrefixUsesFloridaGridFromCall3()
    {
        // CALL3 has KH6M at EL96FG (SW Florida). Prefix alone would say Hawaii.
        Assert.Equal("EL96FG", CallGridDatabase.Lookup("KH6M"));
        Assert.Equal("FL", UsState.FromGrid("EL96FG"));
        Assert.Equal("FL", UsState.Resolve("Hawaii", null, "KH6M"));
        Assert.Equal("FL", UsState.Resolve("Hawaii", "EL96", "KH6M"));

        var loc = StationLocation.FromCallAndGrid("KH6M", null);
        Assert.Equal("USA", loc.Country);
        Assert.Equal("FL", loc.State);
    }

    [Fact]
    public void Resolve_HawaiiPrefixWithoutGridStaysHawaii()
    {
        Assert.Null(CallGridDatabase.Lookup("KH6ZZZZ"));
        Assert.Equal("HI", UsState.Resolve("Hawaii", null, "KH6ZZZZ"));

        var loc = StationLocation.FromCallAndGrid("KH6ZZZZ", null);
        Assert.Equal("Hawaii", loc.Country);
        Assert.Equal("HI", loc.State);
    }

    [Fact]
    public void Resolve_HawaiiGridStaysHawaii()
    {
        Assert.Equal("HI", UsState.FromGrid("BL11"));
        Assert.Equal("HI", UsState.Resolve("Hawaii", "BL11", "KH6ZZZZ"));

        var loc = StationLocation.FromCallAndGrid("KH6ZZZZ", "BL11");
        Assert.Equal("Hawaii", loc.Country);
        Assert.Equal("HI", loc.State);
    }

    [Fact]
    public void FromGrid_InvalidReturnsNull()
    {
        Assert.Null(UsState.FromGrid(""));
        Assert.Null(UsState.FromGrid("ZZ"));
    }

    [Fact]
    public void FromLatLon_LakeMichiganShoreResolvesToNearestState()
    {
        Assert.Equal("MI", UsState.FromLatLon(43.0, -86.6));
    }

    [Fact]
    public void FromLatLon_FarOffshoreReturnsNull()
    {
        Assert.Null(UsState.FromLatLon(30.0, -60.0));
    }
}
