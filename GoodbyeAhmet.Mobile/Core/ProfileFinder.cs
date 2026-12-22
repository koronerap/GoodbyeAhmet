using System.Net;
using System.Net.Security;
using System.Net.Sockets;

namespace GoodbyeAhmet.Mobile.Core;

/// <summary>
/// Tries each profile on the user's own line and picks the one that opens the
/// most sites. It connects directly, so the VPN need not be on.
/// </summary>
public static class ProfileFinder
{
    // Sites that providers filter, plus sites whose firewalls are known to
    // reject tampered handshakes. A good profile opens both kinds.
    private static readonly string[] Sites =
    [
        "discord.com", "www.roblox.com", "www.wattpad.com", "www.pastebin.com", "www.youtube.com",
        "www.isbank.com.tr", "www.ptt.gov.tr", "www.metu.edu.tr", "www.turkiye.gov.tr",
    ];

    private const int Rounds = 2;
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(5);

    public static int MaxScore => Sites.Length * Rounds;

    public static async Task<(BypassProfile Best, int Score)> FindAsync(IPEndPoint[] dns, IProgress<BypassProfile>? progress, Action<string>? log, CancellationToken ct = default)
    {
        var best = BypassProfile.All[0];
        var bestScore = -1;
        var failures = new List<(BypassProfile Profile, string[] Sites)>();
        foreach (var profile in BypassProfile.All)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report(profile);
            var score = 0;
            var missed = new HashSet<string>();
            for (var round = 0; round < Rounds; round++)
            {
                var results = await Task.WhenAll(Sites.Select(async s =>
                    // One lost packet should not rule a profile out.
                    await ProbeAsync(s, dns, profile.Trick, ct).ConfigureAwait(false) || await ProbeAsync(s, dns, profile.Trick, ct).ConfigureAwait(false))).ConfigureAwait(false);
                score += results.Count(ok => ok);
                missed.UnionWith(Sites.Where((_, n) => !results[n]));
                var failed = Sites.Where((_, n) => !results[n]).ToArray();
                if (failed.Length > 0) log?.Invoke($"[Finder] {profile.Name} failed: {string.Join(", ", failed)}");
            }
            log?.Invoke($"[Finder] {profile.Name}: {score}/{MaxScore}");
            if (score > bestScore) (best, bestScore) = (profile, score);
            if (score == MaxScore) break;
            failures.Add((profile, [.. missed]));
        }

        // A site may have been down only for a moment. Ask the gentler profiles
        // again about what they missed before settling for a stronger one.
        foreach (var (profile, sites) in failures.TakeWhile(f => f.Profile != best))
        {
            if (sites.Length > 3) continue;
            var again = await Task.WhenAll(sites.Select(s => ProbeAsync(s, dns, profile.Trick, ct))).ConfigureAwait(false);
            log?.Invoke($"[Finder] {profile.Name} second look: {again.Count(ok => ok)}/{sites.Length}");
            if (again.All(ok => ok)) return (profile, MaxScore);
        }
        return (best, bestScore);
    }

    /// <summary>
    /// Completes a TLS handshake with normal certificate validation, so a
    /// provider's block page counts as a failure.
    /// </summary>
    public static async Task<bool> ProbeAsync(string host, IPEndPoint[] dns, HelloTrick trick, CancellationToken ct = default)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(ProbeTimeout);
        try
        {
            var addresses = await DnsClient.ResolveAsync(host, dns, cts.Token).ConfigureAwait(false);
            if (addresses.Count == 0) return false;
            using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            await socket.ConnectAsync(new IPEndPoint(addresses[0], 443), cts.Token).ConfigureAwait(false);
            await using var tls = new SslStream(new DisguisedStream(socket, trick));
            await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = host }, cts.Token).ConfigureAwait(false);
            return true;
        }
        catch (Exception) when (!ct.IsCancellationRequested) { return false; }
    }

    /// <summary>Sends the first write through <see cref="Hello.SendAsync"/>, as the tunnel would.</summary>
    private sealed class DisguisedStream(Socket socket, HelloTrick trick) : NetworkStream(socket)
    {
        private bool _sent;

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_sent) { await base.WriteAsync(buffer, cancellationToken).ConfigureAwait(false); return; }
            _sent = true;
            await Hello.SendAsync(Socket, buffer, trick, cancellationToken).ConfigureAwait(false);
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
    }
}
