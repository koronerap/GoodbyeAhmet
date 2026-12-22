using System.Buffers.Binary;
using System.Net.Sockets;
using System.Text;

namespace GoodbyeAhmet.Mobile.Core;

/// <summary>Finds the site's name in the first bytes of a connection and sends them in disguise.</summary>
public static class Hello
{
    private const int MaxHello = 16 * 1024;
    private const int TlsHeader = 5;

    /// <summary>True while more bytes are needed to see a whole TLS ClientHello.</summary>
    /// <remarks>Browsers with post-quantum keys send hellos larger than one packet.</remarks>
    public static bool NeedsMore(ReadOnlySpan<byte> data)
    {
        if (data.Length == 0) return true;
        if (data[0] != 0x16) return false;
        if (data.Length < TlsHeader) return true;
        if (data[1] != 3) return false;
        var length = TlsHeader + BinaryPrimitives.ReadUInt16BigEndian(data[3..]);
        return length <= MaxHello && data.Length < length;
    }

    /// <summary>Locates the host name in a TLS ClientHello or a plain HTTP request.</summary>
    public static bool TryFindHost(ReadOnlySpan<byte> data, out int offset, out int length)
    {
        offset = length = 0;
        return data.Length > 0 && (data[0] == 0x16 ? TryFindSni(data, ref offset, ref length) : TryFindHttpHost(data, ref offset, ref length));
    }

    private static bool TryFindSni(ReadOnlySpan<byte> d, ref int offset, ref int length)
    {
        // Record header (5), handshake header (4), version (2), random (32).
        var i = 43;
        if (d.Length < i + 1 || d[5] != 1) return false;
        i += 1 + d[i];
        if (d.Length < i + 2) return false;
        i += 2 + BinaryPrimitives.ReadUInt16BigEndian(d[i..]);
        if (d.Length < i + 1) return false;
        i += 1 + d[i];
        if (d.Length < i + 2) return false;
        var end = Math.Min(d.Length, i + 2 + BinaryPrimitives.ReadUInt16BigEndian(d[i..]));
        i += 2;
        while (i + 4 <= end)
        {
            var type = BinaryPrimitives.ReadUInt16BigEndian(d[i..]);
            var size = BinaryPrimitives.ReadUInt16BigEndian(d[(i + 2)..]);
            i += 4;
            if (type == 0 && i + 5 <= end)
            {
                // List length (2), name type (1), name length (2).
                length = BinaryPrimitives.ReadUInt16BigEndian(d[(i + 3)..]);
                offset = i + 5;
                return length > 0 && offset + length <= end;
            }
            i += size;
        }
        return false;
    }

    private static bool TryFindHttpHost(ReadOnlySpan<byte> d, ref int offset, ref int length)
    {
        if (d[0] is < (byte)'A' or > (byte)'Z') return false;
        for (var i = 0; i + 7 < d.Length; i++)
        {
            if (d[i] != '\n' || !Ascii.EqualsIgnoreCase(d.Slice(i + 1, 5), "host:"u8)) continue;
            offset = i + 6;
            while (offset < d.Length && d[offset] == ' ') offset++;
            length = d[offset..].IndexOfAny((byte)'\r', (byte)':');
            return length > 0;
        }
        return false;
    }

    public static string? HostOf(ReadOnlySpan<byte> data) =>
        TryFindHost(data, out var offset, out var length) ? Encoding.ASCII.GetString(data.Slice(offset, length)) : null;

    /// <summary>Splits the bytes into the pieces to send, one TCP segment each.</summary>
    public static List<byte[]> Plan(ReadOnlySpan<byte> data, HelloTrick trick)
    {
        if (trick == HelloTrick.None || !TryFindHost(data, out var offset, out var length)) return [data.ToArray()];
        var middle = offset + length / 2;
        var tls = data[0] == 0x16;

        if (trick == HelloTrick.RecordSplit && tls)
        {
            // The split record must cover the data exactly.
            if (TlsHeader + BinaryPrimitives.ReadUInt16BigEndian(data[3..]) != data.Length) return [data[..middle].ToArray(), data[middle..].ToArray()];
            var output = new byte[data.Length + TlsHeader];
            data[..middle].CopyTo(output);
            BinaryPrimitives.WriteUInt16BigEndian(output.AsSpan(3), (ushort)(middle - TlsHeader));
            data[..3].CopyTo(output.AsSpan(middle));
            BinaryPrimitives.WriteUInt16BigEndian(output.AsSpan(middle + 3), (ushort)(data.Length - middle));
            data[middle..].CopyTo(output.AsSpan(middle + TlsHeader));
            return [output];
        }

        // Never cut inside the 5-byte record header: several bank and government
        // firewalls reset such connections.
        return trick == HelloTrick.SplitTwice && tls
            ? [data[..TlsHeader].ToArray(), data[TlsHeader..middle].ToArray(), data[middle..].ToArray()]
            : [data[..middle].ToArray(), data[middle..].ToArray()];
    }

    public static async ValueTask SendAsync(Socket socket, ReadOnlyMemory<byte> data, HelloTrick trick, CancellationToken ct = default)
    {
        var pieces = Plan(data.Span, trick);
        for (var i = 0; i < pieces.Count; i++)
        {
            // The first piece expires on the way. The system sends it again with
            // the normal lifetime, by which time the second piece has passed.
            var expire = trick == HelloTrick.Disorder && pieces.Count > 1 && i == 0;
            var ttl = expire ? socket.Ttl : (short)0;
            if (expire) socket.Ttl = 1;
            try { await SendAllAsync(socket, pieces[i], ct).ConfigureAwait(false); }
            finally { if (expire) socket.Ttl = ttl; }
        }
    }

    public static async ValueTask SendAllAsync(Socket socket, ReadOnlyMemory<byte> data, CancellationToken ct = default)
    {
        while (data.Length > 0) data = data[await socket.SendAsync(data, SocketFlags.None, ct).ConfigureAwait(false)..];
    }
}
