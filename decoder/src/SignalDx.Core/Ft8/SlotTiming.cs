namespace SignalDx.Ft8;

public sealed class SlotTiming
{
    public string Mode { get; private set; } = "FT8";
    public double SlotSeconds { get; private set; } = 15;
    public DateTime UtcNow { get; private set; } = DateTime.UtcNow;
    public int SlotIndex { get; private set; }
    public double Progress { get; private set; }
    public double SecondsIntoSlot { get; private set; }
    public bool IsEvenSlot { get; private set; }
    public bool JustRolled { get; private set; }

    int _lastSlot = -1;

    public void SetMode(string mode)
    {
        Mode = string.IsNullOrWhiteSpace(mode) ? "FT8" : mode.Trim().ToUpperInvariant();
        SlotSeconds = Mode switch
        {
            "FT4" => Ft4ChannelEncoder.SlotSeconds, // 7.5 s — must not truncate to 7
            "WSPR2" or "WSPR" => 120,
            _ => 15
        };
        _lastSlot = -1;
    }

    public bool IsWspr =>
        Mode is "WSPR2" or "WSPR";

    public void Tick(DateTime utc)
    {
        UtcNow = utc;
        double totalSec = (utc.ToUniversalTime() - DateTime.UnixEpoch).TotalSeconds;
        double slotSec = SlotSeconds > 0 ? SlotSeconds : 15;
        SlotIndex = (int)Math.Floor(totalSec / slotSec);
        SecondsIntoSlot = totalSec - SlotIndex * slotSec;
        if (SecondsIntoSlot < 0) SecondsIntoSlot = 0;
        Progress = SecondsIntoSlot / slotSec;
        IsEvenSlot = (SlotIndex & 1) == 0;
        JustRolled = SlotIndex != _lastSlot && _lastSlot >= 0;
        _lastSlot = SlotIndex;
    }

    /// <summary>
    /// JTDX/WSJT print FT4 period starts truncated to whole seconds
    /// (<c>0, 7.5→7, 15, 22.5→22, …</c>). Those truncated odd starts still fall inside
    /// the previous even 7.5 s slot unless the missing half-second is restored — otherwise
    /// double-click / auto-seq always arms the odd reply period.
    /// </summary>
    public static DateTime SnapFt4DecodeUtc(DateTime utc)
    {
        if (utc.Kind == DateTimeKind.Unspecified)
            utc = DateTime.SpecifyKind(utc, DateTimeKind.Utc);
        utc = utc.ToUniversalTime();
        // Truncated odd FT4 starts: :07, :22, :37, :52 (all sec % 15 == 7).
        if (utc.Second % 15 == 7 && utc.Millisecond < 500)
            return utc.AddMilliseconds(500 - utc.Millisecond);
        return utc;
    }

    /// <summary>Even/odd for a decode timestamp, correcting FT4 HHMMSS truncation when needed.</summary>
    public static bool IsEvenPeriodAt(DateTime utc, double slotSeconds)
    {
        double slotSec = slotSeconds > 0 ? slotSeconds : 15;
        if (Math.Abs(slotSec - Ft4ChannelEncoder.SlotSeconds) < 0.01)
            utc = SnapFt4DecodeUtc(utc);
        double totalSec = (utc.ToUniversalTime() - DateTime.UnixEpoch).TotalSeconds;
        int slot = (int)Math.Floor(totalSec / slotSec);
        return (slot & 1) == 0;
    }
}
