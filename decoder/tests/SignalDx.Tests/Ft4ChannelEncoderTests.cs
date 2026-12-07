using SignalDx.Ft8;
using Xunit;

namespace SignalDx.Tests;

public class Ft4ChannelEncoderTests
{
    // Reference tones from kgoba/ft8_lib ft4_encode for the ft8code 77-bit
    // payload of "CQ K9CJS EN52".
    const string ExpectedTones =
        "001321033112330313110222233223033210231212310031231032000112012221023100233123012303232200332121201132010";

    const string Packed77 =
        "00000000000000000000000000100000010011110010010111110011100010000101101000001";

    [Fact]
    public void EncodeFromPacked77_MatchesFt8LibReferenceTones()
    {
        byte[] payload = Ft4ChannelEncoder.Packed77FromBitString(Packed77);
        int[] tones = Ft4ChannelEncoder.EncodeFromPacked77(payload);

        Assert.Equal(105, tones.Length);
        Assert.Equal(0, tones[0]);
        Assert.Equal(0, tones[^1]);
        Assert.All(tones, t => Assert.InRange(t, 0, 3));

        string actual = string.Concat(tones.Select(t => t.ToString()));
        Assert.Equal(ExpectedTones, actual);
    }

    [Fact]
    public void SlotTiming_Ft4UsesSevenPointFiveSecondPeriods()
    {
        var timing = new SlotTiming();
        timing.SetMode("FT4");
        Assert.Equal(7.5, timing.SlotSeconds);

        // 7.5 s slots align on half-second UTC boundaries from the Unix epoch.
        var t0 = DateTime.UnixEpoch.AddSeconds(7.5 * 100);
        timing.Tick(t0);
        Assert.Equal(0.0, timing.SecondsIntoSlot, 3);
        Assert.True(timing.IsEvenSlot);

        timing.Tick(t0.AddSeconds(3.0));
        Assert.Equal(3.0, timing.SecondsIntoSlot, 3);

        timing.Tick(t0.AddSeconds(7.5));
        Assert.Equal(0.0, timing.SecondsIntoSlot, 3);
        Assert.False(timing.IsEvenSlot);
        Assert.True(timing.JustRolled);
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(7, false)]   // truncated 7.5 → must classify as odd
    [InlineData(15, true)]
    [InlineData(22, false)]  // truncated 22.5
    [InlineData(30, true)]
    [InlineData(37, false)]
    [InlineData(45, true)]
    [InlineData(52, false)]
    public void IsEvenPeriodAt_Ft4_SnapsTruncatedOddStarts(int second, bool expectEven)
    {
        var utc = new DateTime(2026, 12, 2, 22, 53, second, DateTimeKind.Utc);
        Assert.Equal(expectEven, SlotTiming.IsEvenPeriodAt(utc, Ft4ChannelEncoder.SlotSeconds));
    }

    [Fact]
    public void SnapFt4DecodeUtc_RestoresHalfSecondOnOddStarts()
    {
        var truncated = new DateTime(2026, 12, 2, 22, 53, 37, DateTimeKind.Utc);
        var snapped = SlotTiming.SnapFt4DecodeUtc(truncated);
        Assert.Equal(500, snapped.Millisecond);
        Assert.False(SlotTiming.IsEvenPeriodAt(truncated, 7.5));
        Assert.False(SlotTiming.IsEvenPeriodAt(snapped, 7.5));
    }

    [Fact]
    public void EncodeSymbols_Ft4_WithoutFt4Code_Produces105Tones()
    {
        string? ft8 = Ft8CodePaths.FindFt8Code();
        if (ft8 is null)
            return; // CI / machines without WSJT-X

        // Force the managed path even if a future install gains ft4code beside ft8code.
        int[] symbols = Ft8CodeEncoder.EncodeSymbols("CQ K9CJS EN52", "FT4", ft8);
        Assert.Equal(105, symbols.Length);
        Assert.All(symbols, s => Assert.InRange(s, 0, 3));

        string actual = string.Concat(symbols.Select(t => t.ToString()));
        Assert.Equal(ExpectedTones, actual);
    }

    [Fact]
    public void ParsePacked77_ReadsFt8CodeBlock()
    {
        const string sample = """
            Message                               Decoded
            1. CQ K9CJS EN52                         CQ K9CJS EN52

            Source-encoded message, 77 bits:
            00000000000000000000000000100000010011110010010111110011100010000101101000001

            Channel symbols (79 tones):
            3140652 00000000100575567570512303226 3140652 41054460146170745766346543012 3140652
            """;

        byte[] payload = Ft8CodeEncoder.ParsePacked77(sample);
        Assert.Equal(Ft4ChannelEncoder.Packed77FromBitString(Packed77), payload);
    }
}
