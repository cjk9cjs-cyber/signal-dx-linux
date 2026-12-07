using SignalDx.Ft8;
using SignalDx.Models;
using Xunit;

namespace SignalDx.Tests;

public class HashedCallHintTests
{
    static DecodeHit Hit(int hz, string message, string mode = "FT8") => new()
    {
        Utc = DateTime.UtcNow,
        Mode = mode,
        Hz = hz,
        SnrDb = -10,
        Dt = 0,
        Message = message,
    };

    [Fact]
    public void Suggest_ReturnsResolvedCallsOnSameFrequency_NewestFirst()
    {
        var target = Hit(1523, "K9CJS <...> -10");
        var recent = new[]
        {
            Hit(1522, "K9CJS <W1ABC/P> -08"),
            Hit(1524, "CQ W2XYZ/MM FN31"),
            Hit(1500, "CQ FAR1AWAY FN31"),
            Hit(1523, "CQ <...> FN42"),
            Hit(1523, "CQ W1ABC/P FN42"),
        };

        var result = HashedCallHint.Suggest(target, recent, "K9CJS");

        Assert.Equal(new[] { "W1ABC/P", "W2XYZ/MM" }, result);
    }

    [Fact]
    public void Suggest_ExcludesMyCallAndUnresolvedCalls()
    {
        var target = Hit(1523, "K9CJS <...> -10");
        var recent = new[]
        {
            Hit(1523, "CQ K9CJS EN52"),
            Hit(1523, "K9CJS <...> -10"),
        };

        Assert.Empty(HashedCallHint.Suggest(target, recent, "K9CJS"));
    }

    [Fact]
    public void Suggest_IgnoresOtherModes()
    {
        var target = Hit(1523, "K9CJS <...> -10", "FT8");
        var recent = new[] { Hit(1523, "CQ W1ABC FN42", "FT4") };

        Assert.Empty(HashedCallHint.Suggest(target, recent, "K9CJS"));
    }

    [Fact]
    public void IsUnresolved_OnlyMatchesUnknownHash()
    {
        Assert.True(HashedCallHint.IsUnresolved(Hit(1500, "K9CJS <...> -10")));
        Assert.False(HashedCallHint.IsUnresolved(Hit(1500, "K9CJS <W1ABC/P> -10")));
    }

    [Fact]
    public void ResolveForTx_UsesUniqueSuggestion()
    {
        var target = Hit(1523, "CQ <...> FN42");
        var recent = new[] { Hit(1523, "CQ W1ABC/P FN42"), Hit(1523, "K9CJS <...> -10") };

        Assert.Equal("W1ABC/P", HashedCallHint.ResolveForTx(target, recent, "K9CJS", typedDxCall: null));
    }

    [Fact]
    public void ResolveForTx_AcceptsTypedCallWhenNoSuggestions()
    {
        var target = Hit(1523, "CQ <...> FN42");

        Assert.Equal("W1ABC/7", HashedCallHint.ResolveForTx(target, Array.Empty<DecodeHit>(), "K9CJS", "W1ABC/7"));
        Assert.Equal("W1ABC/7", HashedCallHint.ResolveForTx(target, Array.Empty<DecodeHit>(), "K9CJS", "<W1ABC/7>"));
    }

    [Fact]
    public void ResolveForTx_RequiresTypedCallToMatchWhenAmbiguous()
    {
        var target = Hit(1523, "CQ <...> FN42");
        var recent = new[]
        {
            Hit(1523, "CQ W1ABC/P FN42"),
            Hit(1522, "CQ W2XYZ/MM FN31"),
        };

        Assert.Null(HashedCallHint.ResolveForTx(target, recent, "K9CJS", typedDxCall: null));
        Assert.Equal("W2XYZ/MM", HashedCallHint.ResolveForTx(target, recent, "K9CJS", "W2XYZ/MM"));
        Assert.Null(HashedCallHint.ResolveForTx(target, recent, "K9CJS", "K1ABC"));
    }

    [Fact]
    public void ResolveForTx_UsesClearTransmitterWhenHashIsAddressee()
    {
        // Band Activity: station answering someone — "<...> EA5IXU -24" must arm EA5IXU.
        var target = Hit(1393, "<...> EA5IXU -24");
        Assert.Equal("EA5IXU", HashedCallHint.ResolveForTx(target, Array.Empty<DecodeHit>(), "K9CJS", null));
        Assert.Equal("EA5IXU", HashedCallHint.ClearTransmitterCall(target));

        Assert.Equal("IZ2BKU", HashedCallHint.ResolveForTx(Hit(1159, "<...> IZ2BKU R-25"), Array.Empty<DecodeHit>(), "K9CJS", null));
        Assert.Equal("IK0NGL", HashedCallHint.ResolveForTx(Hit(1856, "<...> IK0NGL JN62"), Array.Empty<DecodeHit>(), "K9CJS", null));
    }

    [Fact]
    public void ResolveForTx_DoesNotInventCallWhenTransmitterIsUnresolved()
    {
        // "WB0KWJ <...> -11" — transmitter hash unknown; need suggestion or typed call.
        var target = Hit(870, "WB0KWJ <...> -11");
        Assert.Null(HashedCallHint.ClearTransmitterCall(target));
        Assert.Null(HashedCallHint.ResolveForTx(target, Array.Empty<DecodeHit>(), "K9CJS", null));
        Assert.Equal("W1ABC/7", HashedCallHint.ResolveForTx(target, Array.Empty<DecodeHit>(), "K9CJS", "W1ABC/7"));
    }
}
