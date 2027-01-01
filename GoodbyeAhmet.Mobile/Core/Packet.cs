using System.Buffers;
using System.Buffers.Binary;

namespace GoodbyeAhmet.Mobile.Core;

/// <summary>The VPN interface: whole IP packets in, whole IP packets out.</summary>
public interface ITun
{
    /// <summary>Blocks until a packet arrives. Returns 0 once the tunnel is closing.</summary>
    int Read(byte[] buffer);
    void Write(ReadOnlySpan<byte> packet);
}

[Flags]
public enum TcpFlags : byte { Fin = 1, Syn = 2, Rst = 4, Psh = 8, Ack = 16 }

/// <summary>One side of a connection. The address is IPv4 in host byte order.</summary>
public readonly record struct Endpoint4(uint Address, ushort Port)
{
    public System.Net.IPEndPoint ToIPEndPoint()
    {
        Span<byte> b = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(b, Address);
        return new System.Net.IPEndPoint(new System.Net.IPAddress(b), Port);
    }

    public static uint AddressOf(System.Net.IPAddress ip) => BinaryPrimitives.ReadUInt32BigEndian(ip.GetAddressBytes());
}

/// <summary>Builds IPv4 packets addressed to apps on this device.</summary>
public static class Packet
{
    public const int Mtu = 1500;
    /// <summary>Room packets are wrapped once more on their way, so they must be smaller.</summary>
    public const int RoomMtu = 1380; // EasyTier's own default
    public const int MaxSize = 65535;
    public const int IpHeader = 20;

    public static void SendTcp(ITun tun, Endpoint4 from, Endpoint4 to, uint seq, uint ack, TcpFlags flags,
        int window, ReadOnlySpan<byte> payload = default, ReadOnlySpan<byte> options = default)
    {
        var header = 20 + options.Length;
        var total = IpHeader + header + payload.Length;
        Span<byte> p = stackalloc byte[total];
        WriteIp(p, 6, from.Address, to.Address);
        var t = p[IpHeader..];
        BinaryPrimitives.WriteUInt16BigEndian(t, from.Port);
        BinaryPrimitives.WriteUInt16BigEndian(t[2..], to.Port);
        BinaryPrimitives.WriteUInt32BigEndian(t[4..], seq);
        BinaryPrimitives.WriteUInt32BigEndian(t[8..], ack);
        t[12] = (byte)(header / 4 << 4);
        t[13] = (byte)flags;
        BinaryPrimitives.WriteUInt16BigEndian(t[14..], (ushort)Math.Min(window, 65535));
        BinaryPrimitives.WriteUInt32BigEndian(t[16..], 0);
        options.CopyTo(t[20..]);
        payload.CopyTo(t[header..]);
        BinaryPrimitives.WriteUInt16BigEndian(t[16..], TransportChecksum(t, 6, from.Address, to.Address));
        tun.Write(p);
    }

    public static void SendUdp(ITun tun, Endpoint4 from, Endpoint4 to, ReadOnlySpan<byte> payload)
    {
        var total = IpHeader + 8 + payload.Length;
        if (total > 65535) return;
        var rented = ArrayPool<byte>.Shared.Rent(total);
        try
        {
            var p = rented.AsSpan(0, total);
            WriteIp(p, 17, from.Address, to.Address);
            var u = p[IpHeader..];
            BinaryPrimitives.WriteUInt16BigEndian(u, from.Port);
            BinaryPrimitives.WriteUInt16BigEndian(u[2..], to.Port);
            BinaryPrimitives.WriteUInt16BigEndian(u[4..], (ushort)u.Length);
            BinaryPrimitives.WriteUInt16BigEndian(u[6..], 0);
            payload.CopyTo(u[8..]);
            var sum = TransportChecksum(u, 17, from.Address, to.Address);
            BinaryPrimitives.WriteUInt16BigEndian(u[6..], sum == 0 ? (ushort)0xFFFF : sum);
            tun.Write(p);
        }
        finally { ArrayPool<byte>.Shared.Return(rented); }
    }

    /// <summary>Tells the sender at once that nothing listens there, so it need not wait for a timeout.</summary>
    public static void SendPortUnreachable(ITun tun, ReadOnlySpan<byte> original)
    {
        var source = BinaryPrimitives.ReadUInt32BigEndian(original[12..]);
        var destination = BinaryPrimitives.ReadUInt32BigEndian(original[16..]);
        var quoted = original[..Math.Min(original.Length, (original[0] & 15) * 4 + 8)];
        Span<byte> p = stackalloc byte[IpHeader + 8 + quoted.Length];
        WriteIp(p, 1, destination, source);
        var icmp = p[IpHeader..];
        icmp[..8].Clear();
        icmp[0] = 3;
        icmp[1] = 3;
        quoted.CopyTo(icmp[8..]);
        BinaryPrimitives.WriteUInt16BigEndian(icmp[2..], Fold(Sum(icmp, 0)));
        tun.Write(p);
    }

    private static void WriteIp(Span<byte> p, byte protocol, uint source, uint destination)
    {
        p[..IpHeader].Clear();
        p[0] = 0x45;
        BinaryPrimitives.WriteUInt16BigEndian(p[2..], (ushort)p.Length);
        p[6] = 0x40; // don't fragment
        p[8] = 64;
        p[9] = protocol;
        BinaryPrimitives.WriteUInt32BigEndian(p[12..], source);
        BinaryPrimitives.WriteUInt32BigEndian(p[16..], destination);
        BinaryPrimitives.WriteUInt16BigEndian(p[10..], Fold(Sum(p[..IpHeader], 0)));
    }

    public static ushort TransportChecksum(ReadOnlySpan<byte> segment, byte protocol, uint source, uint destination) =>
        Fold(Sum(segment, (ulong)source + destination + protocol + (uint)segment.Length));

    private static ulong Sum(ReadOnlySpan<byte> data, ulong sum)
    {
        while (data.Length >= 4)
        {
            sum += BinaryPrimitives.ReadUInt32BigEndian(data);
            data = data[4..];
        }
        if (data.Length >= 2)
        {
            sum += (ulong)BinaryPrimitives.ReadUInt16BigEndian(data) << 16;
            data = data[2..];
            if (data.Length == 1) sum += (ulong)data[0] << 8;
        }
        else if (data.Length == 1) sum += (ulong)data[0] << 24;
        return sum;
    }

    private static ushort Fold(ulong sum)
    {
        while (sum >> 16 != 0) sum = (sum & 0xFFFF) + (sum >> 16);
        return (ushort)~sum;
    }
}
