using SignalDx.Logging;
using SignalDx.Models;
using Xunit;

namespace SignalDx.Tests;

public class WantedStoreTests
{
    static DecodeHit Hit(string? call, string? country, string? state = null) => new()
    {
        Utc = DateTime.UtcNow,
        Mode = "FT8",
        Hz = 1500,
        SnrDb = -10,
        Dt = 0,
        Message = call is null ? "CQ TEST" : $"CQ {call} FN42",
        DxCall = call,
        Country = country,
        State = state
    };

    [Fact]
    public void CountryIso_AuMatchesAustralia_NotAustria()
    {
        string path = Path.Combine(Path.GetTempPath(), $"signaldx-wanted-{Guid.NewGuid():N}.json");
        try
        {
            var store = new WantedStore(path);
            Assert.True(store.Add(WantedEntry.TryCreate(WantedKind.Country, "AU")!));

            Assert.Equal("country AU", store.Match(Hit("VK1ABC", "Australia")));
            Assert.Null(store.Match(Hit("OE1ABC", "Austria")));
        }
        finally
        {
            TryDelete(path);
        }
    }

    [Fact]
    public void CountryName_AustriaExact_DoesNotMatchAustralia()
    {
        string path = Path.Combine(Path.GetTempPath(), $"signaldx-wanted-{Guid.NewGuid():N}.json");
        try
        {
            var store = new WantedStore(path);
            Assert.True(store.Add(WantedEntry.TryCreate(WantedKind.Country, "Austria")!));

            Assert.Equal("country Austria", store.Match(Hit("OE1ABC", "Austria")));
            Assert.Null(store.Match(Hit("VK1ABC", "Australia")));
        }
        finally
        {
            TryDelete(path);
        }
    }

    [Fact]
    public void CountryIso_AtMatchesAustria()
    {
        string path = Path.Combine(Path.GetTempPath(), $"signaldx-wanted-{Guid.NewGuid():N}.json");
        try
        {
            var store = new WantedStore(path);
            Assert.True(store.Add(WantedEntry.TryCreate(WantedKind.Country, "at")!));

            Assert.Equal("country AT", store.Match(Hit("OE1ABC", "Austria")));
            Assert.Null(store.Match(Hit("VK1ABC", "Australia")));
        }
        finally
        {
            TryDelete(path);
        }
    }

    static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { /* ignore */ }
    }
}