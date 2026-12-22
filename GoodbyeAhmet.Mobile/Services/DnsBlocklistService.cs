using GoodbyeAhmet.Mobile.Core;

namespace GoodbyeAhmet.Mobile.Services;

/// <summary>An optional list of blocked domains, downloaded from a URL the user chooses.</summary>
public sealed class DnsBlocklistService
{
    private const int MaxListBytes = 30 * 1024 * 1024;

    private volatile HashSet<string> _domains = [];

    private static string CachePath => Path.Combine(FileSystem.AppDataDirectory, "blocklist_cache.txt");

    public int DomainCount => _domains.Count;

    public bool IsBlocked(string domain) => _domains.Count > 0 && BypassOptions.MatchesDomain(_domains, domain);

    /// <summary>Downloads the list and replaces the current one. Throws when it cannot be used.</summary>
    public async Task<int> LoadFromUrlAsync(string url)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60), MaxResponseContentBufferSize = MaxListBytes };
        var text = await http.GetStringAsync(url).ConfigureAwait(false);
        var domains = await Task.Run(() => Parse(text)).ConfigureAwait(false);
        if (domains.Count == 0) throw new InvalidDataException("The list contains no domains.");
        await File.WriteAllLinesAsync(CachePath, domains).ConfigureAwait(false);
        _domains = domains;
        return domains.Count;
    }

    public void LoadFromCache()
    {
        if (_domains.Count > 0 || !File.Exists(CachePath)) return;
        try { _domains = Parse(File.ReadAllText(CachePath)); }
        catch (IOException e) { Log.Write($"Blocklist cache unreadable: {e.Message}"); }
    }

    public void Clear()
    {
        _domains = [];
        File.Delete(CachePath);
    }

    /// <summary>Accepts hosts files ("0.0.0.0 domain") and plain lists, one domain a line.</summary>
    internal static HashSet<string> Parse(string text)
    {
        var domains = new HashSet<string>(StringComparer.Ordinal);
        foreach (var raw in text.AsSpan().EnumerateLines())
        {
            var line = raw;
            var comment = line.IndexOf('#');
            if (comment >= 0) line = line[..comment];
            line = line.Trim();
            var gap = line.LastIndexOfAny(' ', '\t');
            if (gap >= 0) line = line[(gap + 1)..];
            var domain = line.TrimEnd('.').ToString().ToLowerInvariant();
            // A name without a dot would block a whole top-level domain.
            if (domain.Contains('.') && Uri.CheckHostName(domain) == UriHostNameType.Dns) domains.Add(domain);
        }
        return domains;
    }
}
