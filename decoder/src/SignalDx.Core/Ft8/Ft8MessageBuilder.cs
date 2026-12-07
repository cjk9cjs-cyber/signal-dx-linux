using SignalDx.Models;

namespace SignalDx.Ft8;

public static class Ft8MessageBuilder
{
    public static IReadOnlyList<TxMacro> DefaultMacros { get; } =
    [
        new() { Kind = TxMacroKind.Cq, Label = "CQ", Template = "CQ {mycall} {mygrid}" },
        new() { Kind = TxMacroKind.Report, Label = "Tx 1", Template = "{dxcall} {mycall} {mygrid}" },
        new() { Kind = TxMacroKind.RReport, Label = "Tx 2", Template = "{dxcall} {mycall} {snr}" },
        new() { Kind = TxMacroKind.Rrr, Label = "Tx 3", Template = "{dxcall} {mycall} R{snr}" },
        new() { Kind = TxMacroKind.SeventyThree, Label = "Tx 4", Template = "{dxcall} {mycall} RR73" },
        new() { Kind = TxMacroKind.FreeText, Label = "Tx 5", Template = "{dxcall} {mycall} 73" },
    ];

    /// <summary>Seed directed-CQ macros on first run (null CustomMacros in settings).</summary>
    public static IReadOnlyList<CustomMacroEntry> DefaultCustomMacros { get; } =
    [
        new() { Label = "CQ DX", Template = "CQ DX {mycall} {mygrid}" },
        new() { Label = "CQ EU", Template = "CQ EU {mycall} {mygrid}" },
    ];

    public static TxMacro ToTxMacro(CustomMacroEntry entry) =>
        new()
        {
            Kind = TxMacroKind.Custom,
            Label = string.IsNullOrWhiteSpace(entry.Label) ? "Custom" : entry.Label.Trim(),
            Template = (entry.Template ?? "").Trim(),
            CustomId = entry.Id
        };

    public static string Build(string template, StationSettings station, string dxCall, string snr)
    {
        // FT8/FT4 Type 1 packs only a 4-character Maidenhead; 6-char grids must be truncated.
        string grid = station.MyGrid.Trim().ToUpperInvariant();
        if (grid.Length > 4) grid = grid[..4];

        return template
            .Replace("{mycall}", station.MyCall.Trim().ToUpperInvariant(), StringComparison.OrdinalIgnoreCase)
            .Replace("{mygrid}", grid, StringComparison.OrdinalIgnoreCase)
            .Replace("{dxcall}", FormatTxDxCall(dxCall), StringComparison.OrdinalIgnoreCase)
            .Replace("{snr}", string.IsNullOrWhiteSpace(snr) ? "+00" : snr.Trim(), StringComparison.OrdinalIgnoreCase)
            .Trim();
    }

    /// <summary>
    /// Format a DX callsign for outbound FT8/FT4 messages. Standard calls (plus <c>/P</c> and <c>/R</c>)
    /// are sent verbatim; nonstandard/compound calls like <c>W1ABC/7</c>, <c>W1ABC/M</c>, or <c>EA8/W1ABC</c>
    /// must be hashed as <c>&lt;CALL&gt;</c> so <c>ft8code</c> encodes them as Type 1 without stripping the suffix.
    /// </summary>
    public static string FormatTxDxCall(string? dxCall)
    {
        if (string.IsNullOrWhiteSpace(dxCall)) return "DXCALL";
        string clean = (UnwrapHashed(dxCall) ?? "").Trim().ToUpperInvariant();
        if (string.IsNullOrEmpty(clean) || clean == "...") return "DXCALL";
        return IsStandardFt8Call(clean) ? clean : $"<{clean}>";
    }

    /// <summary>
    /// True if <paramref name="call"/> fits WSJT-X Pack77 standard callsign encoding (optional <c>/P</c> or <c>/R</c> only).
    /// Any other compound/slash or long callsign is nonstandard and must be wrapped in <c>&lt;...&gt;</c> when addressed.
    /// </summary>
    public static bool IsStandardFt8Call(string? call)
    {
        if (string.IsNullOrWhiteSpace(call)) return false;
        string s = call.Trim().ToUpperInvariant();
        if (s.EndsWith("/R", StringComparison.Ordinal) || s.EndsWith("/P", StringComparison.Ordinal))
            s = s[..^2];
        if (s.Length is < 3 or > 6) return false;

        int slash = s.IndexOf('/');
        if (slash >= 0) return false;

        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (!((c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9')))
                return false;
        }

        // Standard Pack77 layout: prefix (1-2 chars, at least 1 letter) + call-area digit + 1-3 suffix letters.
        int suffixStart = s.Length;
        while (suffixStart > 0 && s[suffixStart - 1] >= 'A' && s[suffixStart - 1] <= 'Z')
            suffixStart--;
        int suffixLen = s.Length - suffixStart;
        if (suffixLen is < 1 or > 3) return false;
        if (suffixStart < 2 || suffixStart > 3) return false;

        char digit = s[suffixStart - 1];
        if (digit < '0' || digit > '9') return false;

        int prefixLen = suffixStart - 1;
        if (prefixLen is < 1 or > 2) return false;
        bool hasPrefixLetter = false;
        for (int i = 0; i < prefixLen; i++)
        {
            if (s[i] >= 'A' && s[i] <= 'Z')
                hasPrefixLetter = true;
        }
        return hasPrefixLetter;
    }

    /// <summary>
    /// Parse FT8 text. DxCall is always the transmitting station (second callsign / CQ call),
    /// never the station being addressed — so Band Activity flags match the signal on air.
    /// CQ CALL GRID → CALL.  CALLED CALLER GRID/SNR → CALLER.
    /// </summary>
    /// <summary>
    /// Strip local TX arrow and leftover mode glyphs (<c>~</c>/<c>+</c>/…) so CQ / call parsing
    /// sees the real message tokens.
    /// </summary>
    public static string StripDecodeDecorations(string? message)
    {
        string msg = (message ?? "").Trim();
        if (msg.StartsWith('→') || msg.StartsWith("->", StringComparison.Ordinal))
            msg = msg.TrimStart('→', '-', '>', ' ').Trim();
        if (msg.Length >= 2 &&
            msg[0] is '~' or '+' or '#' or '@' or '$' or '&' or '*' or ':' &&
            char.IsWhiteSpace(msg[1]))
            msg = msg[1..].Trim();
        return msg;
    }

    public static (string? DxCall, string? DxGrid, bool IsCq) Parse(string message)
    {
        string msg = StripDecodeDecorations(message);

        var parts = msg.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0) return (null, null, false);

        bool isCq = parts[0] is "CQ" or "QRZ" or "DE";
        if (isCq)
        {
            string? call = parts.Length > 1 ? UnwrapHashed(parts[1]) : null;
            // Directed CQ: CQ DX K1ABC FN42
            if (parts.Length >= 4 && call is "DX" or "NA" or "EU" or "AS" or "SA" or "OC" or "AF" or "POTA" or "SOTA")
                call = UnwrapHashed(parts[2]);
            if (!LooksLikeCall(call))
                call = null;
            string? grid = LooksLikeGrid(parts[^1]) ? parts[^1] : null;
            return (call, grid, parts[0].Equals("CQ", StringComparison.OrdinalIgnoreCase));
        }

        // Standard QSO: CALLED CALLER [grid|report|…] — caller (2nd) is the transmitter.
        string? dx = UnwrapHashed(parts.Length >= 2 ? parts[1] : parts[0]);
        if (!LooksLikeCall(dx))
            dx = null;
        string? g = parts.Length >= 3 && LooksLikeGrid(parts[^1]) ? parts[^1] : null;
        return (dx, g, false);
    }

    /// <summary>"&lt;K1ABC&gt;" (hash resolved by the decoder) becomes "K1ABC"; "&lt;...&gt;" stays unresolved.</summary>
    public static string? UnwrapHashed(string? s)
    {
        if (s is null) return null;
        s = s.Trim();
        if (s.Length > 2 && s[0] == '<' && s[^1] == '>')
            return s[1..^1].Trim();
        return s;
    }

    /// <summary>Replaces every resolved <c>&lt;CALL&gt;</c> token with <c>CALL</c>; leaves <c>&lt;...&gt;</c> alone.</summary>
    public static string UnwrapHashedTokens(string? message)
    {
        if (string.IsNullOrEmpty(message) || !message.Contains('<')) return message ?? "";
        var parts = message.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        for (int i = 0; i < parts.Length; i++)
        {
            string p = parts[i];
            if (p.Length > 2 && p[0] == '<' && p[^1] == '>' && p != "<...>")
                parts[i] = p[1..^1];
        }
        return string.Join(' ', parts);
    }

    /// <summary>True if token looks like a callsign (not a report / 73 / grid).</summary>
    public static bool LooksLikeCall(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return false;
        s = s.Trim();
        if (s.Length is < 3 or > 18) return false;
        if (s.StartsWith('<')) return false; // hashed / unresolved
        if (s is "CQ" or "QRZ" or "DE" or "DX" or "RRR" or "RR73" or "73") return false;
        if (LooksLikeGrid(s)) return false;
        if (s[0] is '+' or '-') return false; // SNR report
        if (char.IsDigit(s[0]) && !s.Any(char.IsLetter)) return false; // bare number, not a call (5R8IC, 3Y0X, 9A1A are calls)
        if (s.StartsWith('R') && s.Length >= 2 && (s[1] is '+' or '-' || char.IsDigit(s[1])))
            return false;
        // Must contain a digit (standard call) or slash compound.
        return s.Any(char.IsDigit) || s.Contains('/');
    }

    static bool LooksLikeGrid(string s)
    {
        if (s.Length is not (4 or 6)) return false;
        if (s.Equals("RR73", StringComparison.OrdinalIgnoreCase))
            return false;
        return char.IsLetter(s[0]) && char.IsLetter(s[1])
               && char.IsDigit(s[2]) && char.IsDigit(s[3]);
    }
}
