using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace GoodbyeAhmetWPF.Services
{
    /// <summary>
    /// Finds, downloads, verifies and installs new versions from GitHub Releases.
    ///
    /// The repository also publishes Android and legacy builds, so the Windows
    /// version is taken from the asset name (GoodbyeAhmet-WPF-vX.Y.Z-win-x64.zip,
    /// produced by publish.ps1) and not from the "latest" release.
    /// </summary>
    public static partial class UpdateService
    {
        private const string ReleasesUrl = "https://api.github.com/repos/koronerap/GoodbyeAhmet/releases?per_page=30";
        private const string ExeName = "GoodbyeAhmetWPF.exe";
        private const string BackupSuffix = ".gaold";
        private const long MaxPackageBytes = 500L * 1024 * 1024;

        public const string UpdatedArgument = "--updated";
        public const string ActivateArgument = "--activate";

        [GeneratedRegex(@"^GoodbyeAhmet-WPF-v(\d+\.\d+\.\d+)-win-x64\.zip$", RegexOptions.IgnoreCase)]
        private static partial Regex AssetName();

        public sealed record UpdateInfo(Version Version, string DownloadUrl, string Sha256);

        public static Version CurrentVersion { get; } =
            ThreePart(Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 0, 0));

        private static string StagingDirectory => Path.Combine(AppPaths.UserDataDirectory, "update");

        private static Version ThreePart(Version v) => new(v.Major, v.Minor, Math.Max(v.Build, 0));

        /// <summary>Returns the newest version above <paramref name="current"/>, or null.</summary>
        public static async Task<UpdateInfo?> CheckAsync(Version? current = null)
        {
            using var http = HttpClientFactory.Create(TimeSpan.FromSeconds(15));
            var json = await http.GetStringAsync(ReleasesUrl).ConfigureAwait(false);
            var best = SelectNewest(json, current ?? CurrentVersion);
            Logger.Info(best == null ? $"[Update] Up to date ({CurrentVersion})." : $"[Update] Found {best.Version}.");
            return best;
        }

        public static UpdateInfo? SelectNewest(string releasesJson, Version current)
        {
            var releases = JsonSerializer.Deserialize<List<GitHubRelease>>(releasesJson) ?? [];
            return releases
                .Where(r => !r.Draft && !r.Prerelease)
                .SelectMany(r => r.Assets ?? [])
                .Select(a => (Asset: a, Match: AssetName().Match(a.Name ?? "")))
                // Without a published digest the download cannot be verified.
                .Where(x => x.Match.Success && x.Asset.Digest?.StartsWith("sha256:") == true && x.Asset.Url != null)
                .Select(x => new UpdateInfo(Version.Parse(x.Match.Groups[1].Value), x.Asset.Url!, x.Asset.Digest![7..]))
                .Where(u => u.Version > current)
                .MaxBy(u => u.Version);
        }

        /// <summary>
        /// Downloads and unpacks the update. Returns the folder holding the new files.
        /// </summary>
        public static async Task<string> DownloadAsync(UpdateInfo update, IProgress<double>? progress = null)
        {
            if (Directory.Exists(StagingDirectory)) Directory.Delete(StagingDirectory, true);
            Directory.CreateDirectory(StagingDirectory);
            var zipPath = Path.Combine(StagingDirectory, "package.zip");

            using (var http = HttpClientFactory.Create(TimeSpan.FromMinutes(20)))
            using (var response = await http.GetAsync(update.DownloadUrl, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                var total = response.Content.Headers.ContentLength ?? 0;
                await using var source = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
                await using var target = File.Create(zipPath);
                using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                var buffer = new byte[128 * 1024];
                long done = 0;
                int read, lastPercent = -1;
                while ((read = await source.ReadAsync(buffer).ConfigureAwait(false)) > 0)
                {
                    done += read;
                    if (done > MaxPackageBytes) throw new InvalidDataException("Update package is too large.");
                    sha.AppendData(buffer, 0, read);
                    await target.WriteAsync(buffer.AsMemory(0, read)).ConfigureAwait(false);
                    var percent = total > 0 ? (int)(done * 100 / total) : 0;
                    if (percent != lastPercent) progress?.Report((lastPercent = percent) / 100.0);
                }

                var actual = Convert.ToHexString(sha.GetHashAndReset());
                if (!actual.Equals(update.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Update package failed its SHA-256 check.");
            }

            var unpacked = Path.Combine(StagingDirectory, "files");
            await Task.Run(() => ZipFile.ExtractToDirectory(zipPath, unpacked)).ConfigureAwait(false);
            File.Delete(zipPath);

            var exe = Directory.GetFiles(unpacked, ExeName, SearchOption.AllDirectories).FirstOrDefault()
                ?? throw new InvalidDataException($"Update package does not contain {ExeName}.");

            // A mislabelled release would otherwise reinstall itself on every start.
            var info = FileVersionInfo.GetVersionInfo(exe);
            var packaged = new Version(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart);
            if (packaged != update.Version)
                throw new InvalidDataException($"Release says {update.Version} but contains {packaged}.");

            Logger.Info($"[Update] {update.Version} downloaded and verified.");
            return Path.GetDirectoryName(exe)!;
        }

        /// <summary>True when running as the installed exe (not through "dotnet" or a debugger host).</summary>
        public static bool CanInstall =>
            string.Equals(Path.GetFileName(Environment.ProcessPath), ExeName, StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Swaps in the new files. Windows lets a running exe be renamed but not
        /// overwritten, so each replaced file is moved aside first; on any failure
        /// everything is put back. GoodbyeDPI must be stopped before this.
        /// </summary>
        public static void ReplaceFiles(string sourceDir, string targetDir)
        {
            var replaced = new List<(string Target, string? Backup)>();
            try
            {
                foreach (var source in Directory.GetFiles(sourceDir, "*", SearchOption.AllDirectories))
                {
                    var target = Path.Combine(targetDir, Path.GetRelativePath(sourceDir, source));
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);

                    string? backup = null;
                    if (File.Exists(target))
                    {
                        // Identical files are left alone; the driver may still be loaded.
                        if (SameContent(source, target)) continue;
                        backup = target + BackupSuffix;
                        File.Delete(backup);
                        File.Move(target, backup);
                    }
                    replaced.Add((target, backup));
                    File.Copy(source, target);
                }
                Logger.Info($"[Update] Replaced {replaced.Count} file(s).");
            }
            catch
            {
                for (var i = replaced.Count - 1; i >= 0; i--)
                {
                    var (target, backup) = replaced[i];
                    try
                    {
                        File.Delete(target);
                        if (backup != null) File.Move(backup, target);
                    }
                    catch (Exception ex) { Logger.Error($"[Update] Could not restore '{target}'.", ex); }
                }
                throw;
            }
        }

        private static bool SameContent(string a, string b)
        {
            if (new FileInfo(a).Length != new FileInfo(b).Length) return false;
            using var fa = File.OpenRead(a);
            using var fb = File.OpenRead(b);
            return SHA256.HashData(fa).AsSpan().SequenceEqual(SHA256.HashData(fb));
        }

        /// <summary>Starts the freshly installed exe; it waits for this process to finish.</summary>
        public static void Relaunch(bool hidden, bool activate)
        {
            var psi = new ProcessStartInfo(Path.Combine(AppPaths.AppBaseDirectory, ExeName)) { UseShellExecute = false };
            psi.ArgumentList.Add(UpdatedArgument);
            if (hidden) psi.ArgumentList.Add(AutostartService.Argument);
            if (activate) psi.ArgumentList.Add(ActivateArgument);
            Process.Start(psi);
        }

        /// <summary>Deletes what the previous update left behind.</summary>
        public static void CleanUp()
        {
            try
            {
                if (Directory.Exists(StagingDirectory)) Directory.Delete(StagingDirectory, true);
                foreach (var folder in new[] { "", "essentials", "local" })
                {
                    var dir = Path.Combine(AppPaths.AppBaseDirectory, folder);
                    if (!Directory.Exists(dir)) continue;
                    var depth = folder == "" ? SearchOption.TopDirectoryOnly : SearchOption.AllDirectories;
                    foreach (var file in Directory.GetFiles(dir, "*" + BackupSuffix, depth))
                    {
                        try { File.Delete(file); } catch (Exception ex) { Logger.Debug("[Update] " + ex.Message); }
                    }
                }
            }
            catch (Exception ex) { Logger.Warn("[Update] Clean-up failed.", ex); }
        }

        private sealed class GitHubRelease
        {
            [JsonPropertyName("draft")] public bool Draft { get; set; }
            [JsonPropertyName("prerelease")] public bool Prerelease { get; set; }
            [JsonPropertyName("assets")] public List<GitHubAsset>? Assets { get; set; }
        }

        private sealed class GitHubAsset
        {
            [JsonPropertyName("name")] public string? Name { get; set; }
            [JsonPropertyName("browser_download_url")] public string? Url { get; set; }
            [JsonPropertyName("digest")] public string? Digest { get; set; }
        }
    }
}
