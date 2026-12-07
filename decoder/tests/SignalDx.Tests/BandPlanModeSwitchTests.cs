using SignalDx.Band;
using Xunit;

namespace SignalDx.Tests;

public class BandPlanModeSwitchTests
{
    [Fact]
    public void Ft8_to_wspr_moves_to_the_wspr_dial_on_the_same_band()
    {
        var p = BandPlan.PresetForModeSwitch(14.074, "WSPR2");
        Assert.NotNull(p);
        Assert.Equal("20m", p!.Band);
        Assert.Equal(14.0956, p.DialMhz, 4);
    }

    [Fact]
    public void Wspr_to_ft8_and_ft4_move_to_their_dials()
    {
        Assert.Equal(14.074, BandPlan.PresetForModeSwitch(14.0956, "FT8")!.DialMhz, 4);
        Assert.Equal(14.080, BandPlan.PresetForModeSwitch(14.0956, "FT4")!.DialMhz, 4);
        Assert.Equal(7.0386, BandPlan.PresetForModeSwitch(7.074, "WSPR2")!.DialMhz, 4);
    }

    [Fact]
    public void No_move_when_already_on_a_frequency_of_the_new_mode()
    {
        Assert.Null(BandPlan.PresetForModeSwitch(14.0956, "WSPR2"));
        Assert.Null(BandPlan.PresetForModeSwitch(14.071, "FT8"));
    }

    [Fact]
    public void No_move_when_the_band_has_no_preset_for_the_mode()
    {
        Assert.Null(BandPlan.PresetForModeSwitch(15.5, "WSPR2"));
        Assert.Null(BandPlan.PresetForModeSwitch(432.174, "WSPR2"));
    }
}
