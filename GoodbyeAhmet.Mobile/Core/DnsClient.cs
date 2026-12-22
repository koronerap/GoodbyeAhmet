using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;

namespace GoodbyeAhmet.Mobile.Core;

/// <summary>Sends DNS queries to a list of servers.</summary>
public static class DnsClient
{
    private static readonly TimeSpan NextServerAfter = TimeSpan.FromMilliseconds(1200);
    private static readonly TimeSpan GiveUpAfter = TimeSpan.FromSeconds(6);

    /// <summary>
    /// Asks the first server and, when it is slow to answer, the next ones as
    /// well. Returns the first valid answer, or null.
    /// </summary>
    public static async Task<byte[]?> QueryAsync(byte[] query, IReadOnlyList<IPEndPoint> servers, CancellationToken ct = default)
    {
        if (query.Length < 12) return null;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(GiveUpAfter);
        var running = new List<Task<byte[]?>>();
        try
        {
            for (var next = 0; next < servers.Count || running.Count > 0;)
            {
                if (next < servers.Count) running.Add(AskAsync(query, servers[next++], cts.Token));
                var any = Task.WhenAny(running);
                if (next < servers.Count && await Task.WhenAny(any, Task.Delay(NextServerAfter, cts.Token)).ConfigureAwait(false) != any) continue;
                var done = await any.ConfigureAwait(false);
                running.Remove(done);
                if (await done.ConfigureAwait(false) is { } answer) return answer;
            }
            return null;
        }
        finally { cts.Cancel(); }
    }

    private static async Task<byte[]?> AskAsync(byte[] query, IPEndPoint server, CancellationToken ct)
    {
        try
        {
            using var socket = new Socket(server.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
            await socket.ConnectAsync(server, ct).ConfigureAwait(false);
            await socket.SendAsync(query, SocketFlags.None, ct).ConfigureAwait(false);
            var buffer = new byte[4096];
            while (true)
            {
                var n = await socket.ReceiveAsync(buffer, SocketFlags.None, ct).ConfigureAwait(false);
                if (n >= 12 && buffer[0] == query[0] && buffer[1] == query[1] && (buffer[2] & 0x80) != 0) return buffer[..n];
            }
        }
        catch (Exception e) when (e is SocketException or OperationCanceledException) { return null; }
    }

    /// <summary>Looks up the IPv4 addresses of a host.</summary>
    public static async Task<List<IPAddress>> ResolveAsync(string host, IReadOnlyList<IPEndPoint> servers, CancellationToken ct = default)
    {
        var addresses = new List<IPAddress>();
        if (await QueryAsync(BuildQuery(host), servers, ct).ConfigureAwait(false) is not { } r) return addresses;
        var count = BinaryPrimitives.ReadUInt16BigEndian(r.AsSpan(6));
        var i = SkipName(r, 12) + 4;
        for (var n = 0; n < count && i < r.Length; n++)
        {
            i = SkipName(r, i);
            if (i + 10 > r.Length) break;
            var type = BinaryPrimitives.ReadUInt16BigEndian(r.AsSpan(i));
            var size = BinaryPrimitives.ReadUInt16BigEndian(r.AsSpan(i + 8));
            i += 10;
            if (type == 1 && size == 4 && i + 4 <= r.Length) addresses.Add(new IPAddress(r.AsSpan(i, 4)));
            i += size;
        }
        return addresses;
    }

    private static byte[] BuildQuery(string host)
    {
        var q = new List<byte> { (byte)Random.Shared.Next(256), (byte)Random.Shared.Next(256), 1, 0, 0, 1, 0, 0, 0, 0, 0, 0 };
        foreach (var label in host.Split('.'))
        {
            q.Add((byte)label.Length);
            q.AddRange(System.Text.Encoding.ASCII.GetBytes(label));
        }
        q.AddRange([0, 0, 1, 0, 1]);
        return [.. q];
    }

    private static int SkipName(byte[] d, int i)
    {
        while (i < d.Length)
        {
            if (d[i] == 0) return i + 1;
            if ((d[i] & 0xC0) == 0xC0) return i + 2;
            i += 1 + d[i];
        }
        return i;
    }
}
