using System.Net;
using System.Net.Sockets;
using System.Text;
using SignalDx.Logging;
using Xunit;

namespace SignalDx.Tests;

public class WsjtxUdpEndpointTests
{
    [Fact]
    public void Resolve_AcceptsLoopbackAndMulticast()
    {
        Assert.Equal(IPAddress.Loopback, WsjtxUdpEndpoint.Resolve("127.0.0.1"));
        Assert.True(WsjtxUdpEndpoint.IsMulticast(WsjtxUdpEndpoint.Resolve("224.0.0.73")));
        Assert.True(WsjtxUdpEndpoint.IsMulticast(WsjtxUdpEndpoint.Resolve("239.255.0.0")));
        Assert.False(WsjtxUdpEndpoint.IsMulticast(IPAddress.Loopback));
    }

    [Fact]
    public void ResolveBind_BlankStaysLoopback_AnyOpensLan()
    {
        Assert.Equal(IPAddress.Loopback, WsjtxUdpEndpoint.ResolveBind(""));
        Assert.Equal(IPAddress.Loopback, WsjtxUdpEndpoint.ResolveBind("127.0.0.1"));
        Assert.Equal(IPAddress.Any, WsjtxUdpEndpoint.ResolveBind("0.0.0.0"));
        Assert.Equal(IPAddress.Any, WsjtxUdpEndpoint.ResolveBind("*"));
    }

    [Fact]
    public async Task Logger_ReceivesGridTrackerReplyOnSendSocket()
    {
        using var gridTracker = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        int port = ((IPEndPoint)gridTracker.Client.LocalEndPoint!).Port;
        using var logger = new WsjtxUdpLogger("127.0.0.1", port, acceptReplies: true, replyBindHost: "127.0.0.1");
        var received = new TaskCompletionSource<WsjtxReply>(TaskCreationOptions.RunContinuationsAsynchronously);
        logger.ReplyReceived += r => received.TrySetResult(r);

        logger.SendHeartbeat();
        var heartbeat = await gridTracker.ReceiveAsync().WaitAsync(TimeSpan.FromSeconds(3));

        byte[] reply = BuildReply("GridTracker", 47115000, -7, 0.2, 1234, "~", "CQ K1ABC FN42");
        await gridTracker.SendAsync(reply, reply.Length, heartbeat.RemoteEndPoint);

        var got = await received.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal("GridTracker", got.Id);
        Assert.Equal("CQ K1ABC FN42", got.Message);
        Assert.Equal(1234u, got.Hz);
    }

    [Fact]
    public async Task CompanionLogger_ReceivesGridTrackerReplyOnSendSocket()
    {
        using var gridTracker = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        int port = ((IPEndPoint)gridTracker.Client.LocalEndPoint!).Port;
        using var companion = new WsjtxUdpLogger("127.0.0.1", port, acceptReplies: true, replyBindHost: "127.0.0.1");
        var received = new TaskCompletionSource<WsjtxReply>(TaskCreationOptions.RunContinuationsAsynchronously);
        companion.ReplyReceived += r => received.TrySetResult(r);

        companion.SendDecode(new SignalDx.Models.DecodeHit
        {
            Utc = new DateTime(2026, 12, 24, 17, 2, 0, DateTimeKind.Utc),
            Mode = "FT8",
            Hz = 1500,
            SnrDb = -11,
            Dt = 0.2,
            Message = "CQ K1ABC FN42",
            DxCall = "K1ABC",
            IsNew = true,
        });
        var decode = await gridTracker.ReceiveAsync().WaitAsync(TimeSpan.FromSeconds(3));

        byte[] reply = BuildReply("SignalDX", 61320000, -11, 0.2, 1500, "~", "CQ K1ABC FN42");
        await gridTracker.SendAsync(reply, reply.Length, decode.RemoteEndPoint);

        var got = await received.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal("CQ K1ABC FN42", got.Message);
        Assert.Equal(1500u, got.Hz);
    }

    static byte[] BuildReply(string id, uint timeMs, int snr, double dt, uint hz, string mode, string message)
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        WriteU32(w, WsjtxUdpLogger.Magic);
        WriteU32(w, WsjtxUdpLogger.Schema);
        WriteU32(w, 4);
        WriteUtf8(w, id);
        WriteU32(w, timeMs);
        WriteU32(w, unchecked((uint)snr));
        WriteF64(w, dt);
        WriteU32(w, hz);
        WriteUtf8(w, mode);
        WriteUtf8(w, message);
        w.Write((byte)0);
        w.Write((byte)0);
        return ms.ToArray();
    }

    static void WriteU32(BinaryWriter w, uint v)
    {
        Span<byte> b = stackalloc byte[4];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(b, v);
        w.Write(b);
    }

    static void WriteF64(BinaryWriter w, double v)
    {
        Span<byte> b = stackalloc byte[8];
        System.Buffers.Binary.BinaryPrimitives.WriteDoubleBigEndian(b, v);
        w.Write(b);
    }

    static void WriteUtf8(BinaryWriter w, string s)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(s);
        WriteU32(w, (uint)bytes.Length);
        w.Write(bytes);
    }
}
