using SignalDx.Models;

namespace SignalDx.Ft8;

/// <summary>
/// Fox (DXpedition) caller queue: work several Hounds at once, each with a
/// report then RR73, plus an optional CQ on the remaining stream.
/// </summary>
public sealed class DxFoxQueue
{
    public sealed class Caller
    {
        public required string Call { get; init; }
        public string Grid { get; set; } = "";
        public string Report { get; set; } = "-10";
        public QsoPhase Phase { get; set; } = QsoPhase.SentReport;
        public int Hz { get; set; }
        public DateTime LastUtc { get; set; }
    }

    readonly List<Caller> _callers = [];

    public IReadOnlyList<Caller> Callers => _callers;

    public int ActiveCount => _callers.Count(c => c.Phase is not QsoPhase.Complete);

    public void Clear() => _callers.Clear();

    /// <summary>
    /// Record a decode addressed to us. Returns true when the Fox should reply
    /// to this Hound on the next TX period.
    /// </summary>
    public bool TryObserve(DecodeHit hit, StationSettings station, out string? logCall)
    {
        logCall = null;
        if (hit is null || !hit.IsToMe) return false;

        string message = Ft8MessageBuilder.UnwrapHashedTokens(
            Ft8MessageBuilder.StripDecodeDecorations(hit.Message));
        var parts = message.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2) return false;

        string my = station.MyCall.Trim().ToUpperInvariant();
        string first = (Ft8MessageBuilder.UnwrapHashed(parts[0]) ?? parts[0]).Trim();
        if (!first.Equals(my, StringComparison.OrdinalIgnoreCase))
            return false;

        string transmitter = (Ft8MessageBuilder.UnwrapHashed(parts[1]) ?? parts[1])
            .Trim().ToUpperInvariant();
        if (string.IsNullOrWhiteSpace(transmitter) ||
            transmitter.Equals(my, StringComparison.OrdinalIgnoreCase) ||
            transmitter.StartsWith('<') ||
            transmitter == "..." ||
            !Ft8MessageBuilder.LooksLikeCall(transmitter))
            return false;

        var token = AutoSequencer.ExtractQsoToken(message);
        var caller = Find(transmitter);

        if (token is Ft8QsoToken.SeventyThree or Ft8QsoToken.Rr73)
        {
            if (caller is null) return false;
            caller.LastUtc = hit.Utc;
            caller.Hz = hit.Hz;
            if (caller.Phase is QsoPhase.Sent73 or QsoPhase.SendingSeventyThree or QsoPhase.Complete)
            {
                caller.Phase = QsoPhase.Complete;
                logCall = caller.Call;
                _callers.Remove(caller);
                return true;
            }
            return false;
        }

        if (caller is null)
        {
            caller = new Caller { Call = transmitter };
            _callers.Add(caller);
        }

        caller.LastUtc = hit.Utc;
        caller.Hz = hit.Hz;
        if (!string.IsNullOrWhiteSpace(hit.DxGrid))
            caller.Grid = hit.DxGrid.Trim().ToUpperInvariant();
        else if (token == Ft8QsoToken.Grid && parts.Length >= 3)
            caller.Grid = parts[^1].ToUpperInvariant();

        switch (token)
        {
            case Ft8QsoToken.Grid:
                caller.Phase = QsoPhase.SentReport;
                caller.Report = FormatSnr(hit.SnrDb);
                return true;
            case Ft8QsoToken.Report:
                caller.Phase = QsoPhase.Sent73;
                caller.Report = FormatSnr(hit.SnrDb);
                return true;
            case Ft8QsoToken.RogerReport:
            case Ft8QsoToken.Rrr:
                caller.Phase = QsoPhase.Sent73;
                return true;
            default:
                if (parts.Length == 2)
                {
                    caller.Phase = QsoPhase.SentReport;
                    caller.Report = FormatSnr(hit.SnrDb);
                    return true;
                }
                return false;
        }
    }

    /// <summary>
    /// Build simultaneous Fox streams. Active QSOs take priority; CQ fills a leftover slot
    /// (or the only slot when nobody is calling).
    /// </summary>
    public IReadOnlyList<(string Message, int Hz)> BuildStreams(
        StationSettings station,
        int baseHz,
        int maxStreams,
        string cqMessage)
    {
        int n = DxExpedition.ClampFoxStreams(maxStreams);
        int foxHz = DxExpedition.ClampFoxTxHz(baseHz);
        var active = _callers
            .Where(c => c.Phase is QsoPhase.SentReport or QsoPhase.Sent73)
            .OrderBy(c => c.LastUtc)
            .ToList();

        var streams = new List<(string Message, int Hz)>();
        bool includeCq = active.Count == 0 || active.Count < n;
        int qsoSlots = includeCq && active.Count > 0 ? n - 1 : n;

        foreach (var caller in active.Take(qsoSlots))
        {
            string msg = caller.Phase == QsoPhase.Sent73
                ? Ft8MessageBuilder.Build("{dxcall} {mycall} RR73", station, caller.Call, caller.Report)
                : Ft8MessageBuilder.Build("{dxcall} {mycall} {snr}", station, caller.Call, caller.Report);
            streams.Add((msg, DxExpedition.FoxStreamHz(foxHz, streams.Count)));
        }

        if (includeCq && streams.Count < n && !string.IsNullOrWhiteSpace(cqMessage))
            streams.Add((cqMessage.Trim(), DxExpedition.FoxStreamHz(foxHz, streams.Count)));

        return streams;
    }

    public void RecordTransmitted(IReadOnlyList<(string Message, int Hz)> streams)
    {
        foreach (var (message, _) in streams)
        {
            var token = AutoSequencer.ExtractQsoToken(message);
            if (token != Ft8QsoToken.Rr73) continue;
            var parts = Ft8MessageBuilder.UnwrapHashedTokens(message)
                .Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 1) continue;
            var caller = Find(parts[0]);
            if (caller is not null)
                caller.Phase = QsoPhase.SendingSeventyThree;
        }

        // Drop callers that never came back after we sent RR73 for several slots.
        var stale = _callers
            .Where(c => c.Phase is QsoPhase.SendingSeventyThree &&
                        (DateTime.UtcNow - c.LastUtc).TotalMinutes > 2)
            .ToList();
        foreach (var c in stale)
            _callers.Remove(c);
    }

    Caller? Find(string call) =>
        _callers.FirstOrDefault(c => c.Call.Equals(call, StringComparison.OrdinalIgnoreCase));

    static string FormatSnr(double snrDb)
    {
        int v = (int)Math.Round(snrDb);
        v = Math.Clamp(v, -50, 49);
        return v >= 0 ? $"+{v:00}" : $"-{Math.Abs(v):00}";
    }
}
