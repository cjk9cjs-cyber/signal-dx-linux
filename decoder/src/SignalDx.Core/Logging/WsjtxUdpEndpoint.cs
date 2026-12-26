using System.Net;
using System.Net.Sockets;

namespace SignalDx.Logging;

/// <summary>Resolves the IP or hostname an operator types for WSJT-X UDP / GridTracker.</summary>
public static class WsjtxUdpEndpoint
{
    public static IPAddress Resolve(string? host)
    {
        string text = (host ?? "").Trim();
        if (text.Length == 0)
            return IPAddress.Loopback;
        if (IPAddress.TryParse(text, out IPAddress? parsed))
            return parsed;

        IPAddress[] found = Dns.GetHostAddresses(text);
        foreach (IPAddress addr in found)
        {
            if (addr.AddressFamily == AddressFamily.InterNetwork)
                return addr;
        }
        if (found.Length > 0)
            return found[0];
        throw new InvalidOperationException($"Could not resolve UDP host '{text}'.");
    }

    /// <summary>Bind address for a Reply listener. * or 0.0.0.0 means every interface. Blank stays on this PC.</summary>
    public static IPAddress ResolveBind(string? host)
    {
        string text = (host ?? "").Trim();
        if (text.Length == 0)
            return IPAddress.Loopback;
        if (text == "*" || text == "0.0.0.0")
            return IPAddress.Any;
        return Resolve(text);
    }

    public static bool IsMulticast(IPAddress address)
    {
        if (address.AddressFamily != AddressFamily.InterNetwork)
            return false;
        byte first = address.GetAddressBytes()[0];
        return first >= 224 && first <= 239;
    }
}
