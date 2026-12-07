using SignalDx.Models;

namespace SignalDx.Ft8;

/// <summary>
/// Suggests full callsigns for a hashed <c>&lt;...&gt;</c> decode by looking at resolved calls
/// heard on the same audio frequency. Suggestions are guesses; the operator confirms the call.
/// </summary>
public static class HashedCallHint
{
    public const int HzTolerance = 3;

    public static bool IsUnresolved(DecodeHit hit) =>
        hit.Message?.Contains("<...>", StringComparison.Ordinal) == true;

    /// <param name="recent">Recent decodes, newest first.</param>
    public static IReadOnlyList<string> Suggest(DecodeHit target, IEnumerable<DecodeHit> recent, string myCall, int max = 3)
    {
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var hit in recent)
        {
            if (hit.Message is null) continue;
            if (!string.Equals(hit.Mode, target.Mode, StringComparison.OrdinalIgnoreCase)) continue;
            if (Math.Abs(hit.Hz - target.Hz) > HzTolerance) continue;

            string? call = Ft8MessageBuilder.Parse(hit.Message).DxCall;
            if (string.IsNullOrWhiteSpace(call) || call.StartsWith('<') || call == "...") continue;
            if (call.Equals(myCall?.Trim(), StringComparison.OrdinalIgnoreCase)) continue;
            if (!seen.Add(call)) continue;

            result.Add(call.ToUpperInvariant());
            if (result.Count >= max) break;
        }
        return result;
    }

    /// <summary>
    /// Resolve an unresolved <c>&lt;...&gt;</c> decode to a callsign suitable for TX.
    /// Prefers a unique same-Hz suggestion; otherwise a clear transmitter on the same
    /// line (e.g. <c>&lt;...&gt; EA5IXU -24</c>); otherwise a typed DX call when unambiguous.
    /// </summary>
    public static string? ResolveForTx(
        DecodeHit hit,
        IEnumerable<DecodeHit> recent,
        string myCall,
        string? typedDxCall)
    {
        if (!IsUnresolved(hit)) return null;

        var suggestions = Suggest(hit, recent, myCall);
        if (suggestions.Count == 1)
            return suggestions[0];

        // "<...> CLEARCALL …" — hash is the addressee; the transmitter is already plain text.
        string? clearTx = ClearTransmitterCall(hit);
        if (!string.IsNullOrWhiteSpace(clearTx))
            return clearTx;

        string typed = (Ft8MessageBuilder.UnwrapHashed(typedDxCall) ?? "").Trim().ToUpperInvariant();
        if (string.IsNullOrWhiteSpace(typed) || typed == "...")
            return null;

        if (suggestions.Count == 0)
            return typed;

        return suggestions.FirstOrDefault(s => s.Equals(typed, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// When the unresolved hash is the called party, return the clear transmitter
    /// (second call / CQ call). Null when the transmitter itself is <c>&lt;...&gt;</c>.
    /// </summary>
    public static string? ClearTransmitterCall(DecodeHit hit)
    {
        if (hit.Message is null) return null;
        var (dxCall, _, _) = Ft8MessageBuilder.Parse(hit.Message);
        if (string.IsNullOrWhiteSpace(dxCall) || dxCall == "...")
            return null;
        return dxCall.Trim().ToUpperInvariant();
    }
}
