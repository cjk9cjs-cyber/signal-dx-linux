namespace SignalDx.Geo;

/// <summary>
/// Band Activity country and state. A CALL3 or decoded Maidenhead grid that
/// lands in a US state wins over a US/territory callsign prefix, so a moved
/// operator (for example KH6M in Florida) is labeled from the grid. The prefix
/// is used only when no US grid resolves. Foreign prefixes stay on the prefix.
/// </summary>
public static class StationLocation
{
    public static (string? Country, string? State) FromCallAndGrid(string? callsign, string? decodedGrid)
    {
        string? prefixCountry = CallsignCountry.FromCall(callsign);
        string? state = UsState.Resolve(prefixCountry, decodedGrid, callsign);
        return (CountryForDisplay(prefixCountry, state), state);
    }

    /// <summary>
    /// Relabel US-issued prefixes from the resolved state: mainland uses USA,
    /// HI/AK/PR stay the territory names DecodeHit already expects.
    /// </summary>
    public static string? CountryForDisplay(string? prefixCountry, string? state)
    {
        if (string.IsNullOrEmpty(state))
            return prefixCountry;
        if (prefixCountry is not null && !UsState.IsUsPrefixCountry(prefixCountry))
            return prefixCountry;

        return state.Trim().ToUpperInvariant() switch
        {
            "HI" => "Hawaii",
            "AK" => "Alaska",
            "PR" => "Puerto Rico",
            "VI" => "USVI",
            "GU" => "Guam",
            _ => "USA"
        };
    }
}