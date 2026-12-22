using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using GoodbyeAhmetWPF.Models;

namespace GoodbyeAhmetWPF.Services
{
    /// <summary>
    /// Tries each built-in profile on the user's own line and picks the one that
    /// opens the most sites.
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
        private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(4);

        public static int MaxScore => Sites.Length * Rounds;

        public static async Task<(Preset? Best, int Score)> FindAsync(
            GoodbyeDpiService service, IReadOnlyList<Preset> candidates, IProgress<(int Index, Preset Preset)> progress)
        {
            Preset? best = null;
            var bestScore = -1;
            var tried = new HashSet<string>();

            for (var i = 0; i < candidates.Count; i++)
            {
                var preset = candidates[i];
                var settings = new SettingsFile();
                settings.UsePreset(preset);
                var arguments = GoodbyeDpiService.BuildArguments(settings);
                if (!tried.Add(arguments)) continue;

                progress.Report((i, preset));
                try
                {
                    await Task.Run(() => service.Start(arguments));
                    var score = 0;
                    for (var round = 0; round < Rounds; round++)
                    {
                        var results = await Task.WhenAll(Sites.Select(ProbeAsync));
                        score += results.Count(ok => ok);
                        Logger.Info($"[Finder] {preset.Name} round {round + 1} failed: " +
                            string.Join(", ", Sites.Where((_, n) => !results[n])));
                    }
                    Logger.Info($"[Finder] {preset.Name}: {score}/{MaxScore}");

                    // Candidates run gentlest first, so a tie keeps the earlier one.
                    if (score > bestScore) (best, bestScore) = (preset, score);
                    if (score == MaxScore) break;
                }
                finally
                {
                    await Task.Run(service.Stop);
                }
            }
            return (best, bestScore);
        }

        /// <summary>
        /// Completes a TLS handshake with normal certificate validation, so a
        /// provider's block page counts as a failure.
        /// </summary>
        public static async Task<bool> ProbeAsync(string host)
        {
            using var cts = new CancellationTokenSource(ProbeTimeout);
            try
            {
                var addresses = await Dns.GetHostAddressesAsync(host, AddressFamily.InterNetwork, cts.Token);
                using var tcp = new TcpClient(AddressFamily.InterNetwork);
                await tcp.ConnectAsync(addresses[0], 443, cts.Token);
                await using var tls = new SslStream(tcp.GetStream());
                await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = host }, cts.Token);
                return true;
            }
            catch (Exception ex)
            {
                Logger.Debug($"[Finder] {host}: {ex.GetType().Name}");
                return false;
            }
        }
    }
}
