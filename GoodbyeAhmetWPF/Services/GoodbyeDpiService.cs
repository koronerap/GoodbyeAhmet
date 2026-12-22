using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using GoodbyeAhmetWPF.Models;

namespace GoodbyeAhmetWPF.Services
{
    /// <summary>Owns the goodbyedpi.exe child process.</summary>
    public sealed class GoodbyeDpiService : IDisposable
    {
        // AdGuard's public ad-blocking resolver on its alternate port, which
        // providers that hijack port 53 do not intercept.
        private const string AdBlockV4 = "94.140.14.14";
        private const string AdBlockV6 = "2a10:50c0::ad1:ff";
        private const string AdBlockPort = "5353";

        // GoodbyeDPI exits within a few milliseconds when the driver or an
        // argument is bad, so a short wait separates "started" from "failed".
        private const int StartupProbeMs = 700;

        private readonly object _lock = new();
        private Process? _process;

        private static string ExePath => Path.Combine(
            AppPaths.AppBaseDirectory, "essentials", "goodbyedpi",
            Environment.Is64BitOperatingSystem ? "x86_64" : "x86", "goodbyedpi.exe");

        /// <summary>
        /// Raised on a pool thread when the process dies without Stop() being called.
        /// </summary>
        public event EventHandler<GoodbyeDpiExitedEventArgs>? UnexpectedExit;

        /// <summary>
        /// Starts GoodbyeDPI and blocks briefly until it has proven to stay alive.
        /// Call from a background thread.
        /// </summary>
        public void Start(string arguments)
        {
            lock (_lock)
            {
                StopLocked();
                KillOrphans();

                var exe = ExePath;
                if (!File.Exists(exe))
                    throw new FileNotFoundException($"GoodbyeDPI not found: {exe}", exe);

                foreach (var file in Directory.GetFiles(Path.GetDirectoryName(exe)!))
                {
                    if (!BinaryIntegrityService.Verify(file))
                        throw new InvalidOperationException($"File failed its integrity check: {file}");
                }

                Logger.Info($"Starting GoodbyeDPI: {arguments}");

                var output = new StringBuilder();
                var proc = new Process
                {
                    StartInfo = new ProcessStartInfo(exe, arguments)
                    {
                        CreateNoWindow = true,
                        UseShellExecute = false,
                        WorkingDirectory = Path.GetDirectoryName(exe)!,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                    },
                };

                void OnLine(object _, DataReceivedEventArgs e)
                {
                    if (string.IsNullOrWhiteSpace(e.Data)) return;
                    Logger.Debug("[gdpi] " + e.Data);
                    lock (output) { if (output.Length < 4000) output.AppendLine(e.Data); }
                }
                proc.OutputDataReceived += OnLine;
                proc.ErrorDataReceived += OnLine;

                proc.Start();
                proc.BeginOutputReadLine();
                proc.BeginErrorReadLine();

                if (proc.WaitForExit(StartupProbeMs))
                {
                    proc.WaitForExit(); // drain redirected output
                    var code = proc.ExitCode;
                    proc.Dispose();
                    string reason;
                    lock (output)
                    {
                        reason = output.ToString().Split('\n')
                            .FirstOrDefault(l => l.Contains("error", StringComparison.OrdinalIgnoreCase))?.Trim() ?? "";
                    }
                    throw new InvalidOperationException($"GoodbyeDPI exited immediately (code {code}). {reason}".Trim());
                }

                _process = proc;
                proc.Exited += OnProcessExited;
                proc.EnableRaisingEvents = true;
            }
            FlushDns();
        }

        public void Stop()
        {
            lock (_lock) StopLocked();
            FlushDns();
        }

        private void StopLocked()
        {
            var proc = _process;
            if (proc == null) return;
            _process = null;

            // Detach first: an intentional stop must never look like a crash.
            proc.Exited -= OnProcessExited;
            Kill(proc);
            Logger.Info("GoodbyeDPI stopped.");
        }

        /// <summary>
        /// Removes copies of our own goodbyedpi.exe left over from a crash. Two
        /// instances would each rewrite the other's packets.
        /// </summary>
        private static void KillOrphans()
        {
            foreach (var p in Process.GetProcessesByName("goodbyedpi"))
            {
                string? path = null;
                try { path = p.MainModule?.FileName; } catch { /* not ours to inspect */ }

                if (string.Equals(path, ExePath, StringComparison.OrdinalIgnoreCase))
                {
                    Kill(p);
                }
                else
                {
                    Logger.Warn($"Another GoodbyeDPI is running (pid {p.Id}, {path ?? "unknown path"}).");
                    p.Dispose();
                }
            }
        }

        private static void Kill(Process p)
        {
            try
            {
                p.Kill();
                p.WaitForExit(3000);
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                Logger.Debug($"Kill skipped: {ex.Message}");
            }
            finally
            {
                p.Dispose();
            }
        }

        private void OnProcessExited(object? sender, EventArgs e)
        {
            var proc = (Process)sender!;
            int code;
            lock (_lock)
            {
                if (!ReferenceEquals(_process, proc)) return;
                _process = null;
                try { code = proc.ExitCode; } catch { code = -1; }
                proc.Dispose();
            }
            Logger.Warn($"GoodbyeDPI exited unexpectedly. Code={code}");
            UnexpectedExit?.Invoke(this, new GoodbyeDpiExitedEventArgs(code));
        }

        /// <summary>
        /// Builds the command line. Every value is re-validated here because the
        /// settings file can be edited outside the app.
        /// </summary>
        public static string BuildArguments(SettingsFile s, string? targetListPath = null)
        {
            var args = new List<string>();

            if (InputValidator.IsModeset(s.Modeset)) args.Add(s.Modeset);
            if (InputValidator.TryNormalizeExtraArgs(s.ExtraArgs, out var extra) && extra.Length > 0) args.Add(extra);
            if (InputValidator.IsTtl(s.TTL)) args.Add($"--set-ttl {s.TTL}");

            if (s.AdBlockEnabled)
            {
                AddDns(args, "--dns", AdBlockV4, AdBlockPort);
                AddDns(args, "--dnsv6", AdBlockV6, AdBlockPort);
            }
            else
            {
                AddDns(args, "--dns", s.V4Address, s.V4Port);
                AddDns(args, "--dnsv6", s.V6Address, s.V6Port);
            }

            if (targetListPath != null)
            {
                // --allow-no-sni: browsers send ClientHellos larger than one packet,
                // so the host name is sometimes not in the part GoodbyeDPI can see.
                args.Add($"--blacklist \"{targetListPath}\" --allow-no-sni");
            }

            return string.Join(' ', args);
        }

        // GoodbyeDPI refuses to start when a port is given without its address.
        private static void AddDns(List<string> args, string prefix, string address, string port)
        {
            if (!InputValidator.IsIp(address)) return;
            args.Add($"{prefix}-addr {address}");
            if (InputValidator.IsPort(port)) args.Add($"{prefix}-port {port}");
        }

        /// <summary>
        /// Writes the site list for targeted mode. Returns null when targeted mode
        /// is off or the list has no usable entry.
        /// </summary>
        public static string? WriteTargetList(SettingsFile s)
        {
            if (!s.TargetedMode) return null;
            var hosts = InputValidator.ParseHosts(s.TargetSites);
            if (hosts.Count == 0) return null;
            File.WriteAllText(AppPaths.TargetListPath, string.Join('\n', hosts) + "\n", new UTF8Encoding(false));
            return AppPaths.TargetListPath;
        }

        [DllImport("dnsapi.dll")]
        private static extern bool DnsFlushResolverCache();

        /// <summary>Drops answers cached from the previous resolver.</summary>
        public static void FlushDns()
        {
            try { DnsFlushResolverCache(); }
            catch (Exception ex) { Logger.Debug("DNS flush failed: " + ex.Message); }
        }

        public void Dispose() => Stop();
    }

    public sealed class GoodbyeDpiExitedEventArgs(int exitCode) : EventArgs
    {
        public int ExitCode { get; } = exitCode;
    }
}
