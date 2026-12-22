using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace GoodbyeAhmet.Mobile.Services;

/// <summary>
/// Finds new versions on GitHub Releases, downloads and verifies them. The repository also publishes Windows builds, so
/// the version is read from the asset name: GoodbyeAhmet-Android-vX.Y.Z.apk.
/// </summary>
public static partial class UpdateService
{
    private const string ReleasesUrl = "https://api.github.com/repos/koronerap/GoodbyeAhmet/releases?per_page=30";
    private const long MaxPackageBytes = 200L * 1024 * 1024;

    [GeneratedRegex(@"^GoodbyeAhmet-Android-v(\d+\.\d+\.\d+)\.apk$", RegexOptions.IgnoreCase)]
    private static partial Regex AssetName();

    public sealed record UpdateInfo(Version Version, string Url, string Sha256);

    public static Version CurrentVersion { get; } = new(AppInfo.Version.Major, Math.Max(AppInfo.Version.Minor, 0), Math.Max(AppInfo.Version.Build, 0));

    private static HttpClient CreateClient(TimeSpan timeout)
    {
        var http = new HttpClient { Timeout = timeout };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("GoodbyeAhmet-Android");
        return http;
    }

    public static async Task<UpdateInfo?> CheckAsync()
    {
        using var http = CreateClient(TimeSpan.FromSeconds(15));
        return SelectNewest(await http.GetStringAsync(ReleasesUrl).ConfigureAwait(false), CurrentVersion);
    }

    internal static UpdateInfo? SelectNewest(string json, Version current)
    {
        UpdateInfo? best = null;
        using var document = JsonDocument.Parse(json);
        foreach (var release in document.RootElement.EnumerateArray())
        {
            if (release.GetProperty("draft").GetBoolean() || release.GetProperty("prerelease").GetBoolean()) continue;
            foreach (var asset in release.GetProperty("assets").EnumerateArray())
            {
                var match = AssetName().Match(asset.GetProperty("name").GetString() ?? "");
                // Without a published digest the download cannot be verified.
                if (!match.Success || !asset.TryGetProperty("digest", out var d) || d.GetString() is not { } digest || !digest.StartsWith("sha256:")) continue;
                var version = Version.Parse(match.Groups[1].Value);
                if (version > current && (best == null || version > best.Version))
                    best = new UpdateInfo(version, asset.GetProperty("browser_download_url").GetString()!, digest[7..]);
            }
        }
        return best;
    }

    public static async Task<string> DownloadAsync(UpdateInfo update, IProgress<double> progress)
    {
        var path = Path.Combine(FileSystem.CacheDirectory, "update.apk");
        using var http = CreateClient(TimeSpan.FromMinutes(20));
        using var response = await http.GetAsync(update.Url, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var total = response.Content.Headers.ContentLength ?? 0;
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        await using (var source = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
        await using (var target = File.Create(path))
        {
            var buffer = new byte[128 * 1024];
            long done = 0;
            int read, last = -1;
            while ((read = await source.ReadAsync(buffer).ConfigureAwait(false)) > 0)
            {
                if ((done += read) > MaxPackageBytes) throw new InvalidDataException("The package is too large.");
                sha.AppendData(buffer, 0, read);
                await target.WriteAsync(buffer.AsMemory(0, read)).ConfigureAwait(false);
                var percent = total > 0 ? (int)(done * 100 / total) : 0;
                if (percent != last) progress.Report((last = percent) / 100.0);
            }
        }
        if (Convert.ToHexString(sha.GetHashAndReset()).Equals(update.Sha256, StringComparison.OrdinalIgnoreCase)) return path;
        File.Delete(path);
        throw new InvalidDataException("The package failed its SHA-256 check.");
    }
}
