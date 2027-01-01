using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;

namespace GoodbyeAhmet.Mobile.Core;

/// <summary>
/// Reads the packets that apps send into the VPN and answers them. Android
/// routes only DNS here for the DNS profile, and all IPv4 traffic for the rest.
/// Packets for a room are passed on untouched.
/// </summary>
public sealed class TunEngine(ITun tun, BypassOptions options, Action<string>? log = null, RoomRoute? room = null)
{
    /// <summary>The DNS server that Android is told to use. It exists only inside the tunnel.</summary>
    public const string DnsAddress = "10.120.0.2";
    private static readonly uint DnsIp = Endpoint4.AddressOf(IPAddress.Parse(DnsAddress));
    private const long UdpIdle = 90_000;

    private readonly ConcurrentDictionary<(Endpoint4 App, Endpoint4 Server), TcpFlow> _tcp = new();
    private readonly ConcurrentDictionary<Endpoint4, UdpFlow> _udp = new();
    private readonly CancellationTokenSource _cts = new();
    private long _blocked;

    internal ITun Tun => tun;
    internal BypassOptions Options => options;
    public long BlockedQueries => Interlocked.Read(ref _blocked);

    /// <summary>Handles packets until the tunnel closes.</summary>
    public void Run()
    {
        using var timer = new Timer(_ => Tick(), null, 250, 250);
        var buffer = new byte[32 * 1024];
        try
        {
            int n;
            while ((n = tun.Read(buffer)) > 0)
            {
                try { if (room?.TrySend(buffer.AsSpan(0, n)) != true) Handle(buffer.AsSpan(0, n)); }
                catch (Exception e) { log?.Invoke($"Packet dropped: {e.Message}"); }
            }
        }
        finally
        {
            _cts.Cancel();
            foreach (var flow in _tcp.Values) flow.Close(reset: true);
            foreach (var flow in _udp.Values) flow.Socket.Dispose();
        }
    }

    private void Handle(ReadOnlySpan<byte> p)
    {
        if (p.Length < 20 || p[0] >> 4 != 4) return;
        var header = (p[0] & 15) * 4;
        var total = Math.Min(p.Length, BinaryPrimitives.ReadUInt16BigEndian(p[2..]));
        if ((BinaryPrimitives.ReadUInt16BigEndian(p[6..]) & 0x3FFF) != 0) return; // fragment
        if (header < 20 || total < header + 8) return;
        var body = p[header..total];
        var app = new Endpoint4(BinaryPrimitives.ReadUInt32BigEndian(p[12..]), BinaryPrimitives.ReadUInt16BigEndian(body));
        var server = new Endpoint4(BinaryPrimitives.ReadUInt32BigEndian(p[16..]), BinaryPrimitives.ReadUInt16BigEndian(body[2..]));

        if (p[9] == 6) HandleTcp(body, app, server);
        else if (p[9] == 17) HandleUdp(p[..total], body[8..], app, server);
    }

    private void HandleTcp(ReadOnlySpan<byte> t, Endpoint4 app, Endpoint4 server)
    {
        if (t.Length < 20) return;
        var header = (t[12] >> 4) * 4;
        if (header < 20 || header > t.Length) return;
        var seq = BinaryPrimitives.ReadUInt32BigEndian(t[4..]);
        var ack = BinaryPrimitives.ReadUInt32BigEndian(t[8..]);
        var flags = (TcpFlags)(t[13] & 31);
        var window = BinaryPrimitives.ReadUInt16BigEndian(t[14..]);
        var payload = t[header..];

        if (_tcp.TryGetValue((app, server), out var flow)) { flow.OnPacket(seq, ack, flags, window, payload); return; }
        if (flags.HasFlag(TcpFlags.Rst)) return;

        var toDns = server.Address == DnsIp;
        if ((flags & (TcpFlags.Syn | TcpFlags.Ack)) != TcpFlags.Syn || (toDns && server.Port != 53))
        {
            // Not a connection we know, or encrypted DNS that we do not offer.
            var length = (uint)payload.Length + (flags.HasFlag(TcpFlags.Syn) ? 1u : 0) + (flags.HasFlag(TcpFlags.Fin) ? 1u : 0);
            Packet.SendTcp(tun, server, app, flags.HasFlag(TcpFlags.Ack) ? ack : 0, seq + length, TcpFlags.Rst | TcpFlags.Ack, 0);
            return;
        }

        var dns = server.Port == 53;
        flow = new TcpFlow(this, app, server, dns ? options.Dns[0] : server.ToIPEndPoint(), !dns && options.Trick != HelloTrick.None, seq, window, t[20..header]);
        _tcp[(app, server)] = flow;
        _ = Task.Run(flow.RunAsync);
    }

    private void HandleUdp(ReadOnlySpan<byte> packet, ReadOnlySpan<byte> payload, Endpoint4 app, Endpoint4 server)
    {
        // Every DNS query is answered here, whichever server the app chose.
        if (server.Port == 53) { _ = AnswerDnsAsync(payload.ToArray(), app, server); return; }

        // QUIC hides the site's name from us but not from the filter. Refusing it
        // makes browsers use TCP, where the name can be split.
        if (server.Address == DnsIp || (server.Port == 443 && options.Trick != HelloTrick.None)) { Packet.SendPortUnreachable(tun, packet); return; }

        while (true)
        {
            var flow = _udp.GetOrAdd(app, static _ => new UdpFlow());
            if (flow.Start()) _ = ReceiveUdpAsync(flow, app);
            flow.LastActivity = Environment.TickCount64;
            try { flow.Socket.SendTo(payload, server.ToIPEndPoint()); return; }
            catch (ObjectDisposedException) { _udp.TryRemove(new(app, flow)); } // expired just now
            catch (SocketException) { return; } // UDP may be lost
        }
    }

    private async Task ReceiveUdpAsync(UdpFlow flow, Endpoint4 app)
    {
        var buffer = new byte[65535];
        var any = new IPEndPoint(IPAddress.Any, 0);
        try
        {
            while (true)
            {
                SocketReceiveFromResult r;
                try { r = await flow.Socket.ReceiveFromAsync(buffer, SocketFlags.None, any, _cts.Token).ConfigureAwait(false); }
                catch (SocketException e) when (e.SocketErrorCode is SocketError.ConnectionReset or SocketError.ConnectionRefused) { continue; }
                flow.LastActivity = Environment.TickCount64;
                var from = (IPEndPoint)r.RemoteEndPoint;
                Packet.SendUdp(tun, new Endpoint4(Endpoint4.AddressOf(from.Address), (ushort)from.Port), app, buffer.AsSpan(0, r.ReceivedBytes));
            }
        }
        catch (Exception e) when (e is SocketException or ObjectDisposedException or OperationCanceledException) { }
        finally
        {
            _udp.TryRemove(new(app, flow));
            flow.Socket.Dispose();
        }
    }

    private async Task AnswerDnsAsync(byte[] query, Endpoint4 app, Endpoint4 server)
    {
        try
        {
            byte[]? answer = null;
            if (options.IsBlocked is { } isBlocked && Services.DnsPacketHelper.ParseQueryDomain(query, query.Length) is { } name && isBlocked(name))
            {
                answer = Services.DnsPacketHelper.CraftBlockedResponse(query, query.Length);
                Interlocked.Increment(ref _blocked);
            }
            answer ??= await DnsClient.QueryAsync(query, options.Dns, _cts.Token).ConfigureAwait(false);
            if (answer != null) Packet.SendUdp(tun, server, app, answer);
        }
        catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException) { }
        catch (Exception e) { log?.Invoke($"DNS error: {e.Message}"); }
    }

    private void Tick()
    {
        var now = Environment.TickCount64;
        foreach (var flow in _tcp.Values) flow.Tick(now);
        foreach (var (_, flow) in _udp)
            if (now - flow.LastActivity > UdpIdle) flow.Socket.Dispose();
    }

    internal void Remove(Endpoint4 app, Endpoint4 server, TcpFlow flow) => _tcp.TryRemove(new((app, server), flow));

    /// <summary>All UDP traffic of one app socket. Replies from any address are delivered, as games and calls need.</summary>
    private sealed class UdpFlow
    {
        private int _started;
        public readonly Socket Socket = new(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        public long LastActivity = Environment.TickCount64;

        public bool Start()
        {
            if (Interlocked.Exchange(ref _started, 1) != 0) return false;
            Socket.Bind(new IPEndPoint(IPAddress.Any, 0));
            return true;
        }
    }
}
