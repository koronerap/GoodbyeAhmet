using System.Net;

namespace GoodbyeAhmet.Mobile.Core;

/// <summary>What to do with the first bytes of a connection, where the site's name is readable.</summary>
public enum HelloTrick
{
    /// <summary>Leave connections alone; only DNS is changed.</summary>
    None,
    /// <summary>Cut the site's name in half across two TCP segments.</summary>
    Split,
    /// <summary>Also cut right after the TLS record header.</summary>
    SplitTwice,
    /// <summary>Send the first half so that it arrives after the second.</summary>
    Disorder,
    /// <summary>Cut the handshake into two TLS records, for filters that reassemble TCP.</summary>
    RecordSplit,
}

public sealed record BypassProfile(string Key, string Name, HelloTrick Trick)
{
    public override string ToString() => Name;

    // Gentlest first: the finder keeps the earliest profile among equals.
    public static IReadOnlyList<BypassProfile> All { get; } =
    [
        new("dns", "DNS only", HelloTrick.None),
        new("split", "Split name", HelloTrick.Split),
        new("split2", "Split twice", HelloTrick.SplitTwice),
        new("disorder", "Reverse order", HelloTrick.Disorder),
        new("record", "TLS records", HelloTrick.RecordSplit),
    ];

    public static BypassProfile Get(string? key) => All.FirstOrDefault(p => p.Key == key) ?? All[0];
}

public sealed class BypassOptions
{
    // Providers intercept port 53, so the defaults listen elsewhere.
    public static readonly IPEndPoint[] CleanDns = [new(IPAddress.Parse("9.9.9.9"), 9953), new(IPAddress.Parse("149.112.112.112"), 9953)];
    public static readonly IPEndPoint[] AdBlockDns = [new(IPAddress.Parse("94.140.14.14"), 5353), new(IPAddress.Parse("94.140.15.15"), 5353)];

    public HelloTrick Trick { get; init; }
    public IPEndPoint[] Dns { get; init; } = CleanDns;
    /// <summary>When set, the trick is used only for these sites and their subdomains.</summary>
    public IReadOnlySet<string>? OnlySites { get; init; }
    public Func<string, bool>? IsBlocked { get; init; }

    public HelloTrick TrickFor(string? host) =>
        OnlySites == null || (host != null && MatchesDomain(OnlySites, host)) ? Trick : HelloTrick.None;

    /// <summary>True when the set holds the host or any domain above it.</summary>
    public static bool MatchesDomain(IReadOnlySet<string> set, string host)
    {
        host = host.TrimEnd('.').ToLowerInvariant();
        while (true)
        {
            if (set.Contains(host)) return true;
            var dot = host.IndexOf('.');
            if (dot < 0) return false;
            host = host[(dot + 1)..];
        }
    }
}
