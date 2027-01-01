using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using GoodbyeAhmet.Rooms;

namespace GoodbyeAhmetWPF.Services
{
    /// <summary>
    /// Connects this computer to a room: a virtual LAN shared by everyone who has the
    /// same code. Owns the easytier-core.exe child process.
    /// </summary>
    /// <param name="extraArguments">Added to easytier-core; lets tests run without a network adapter.</param>
    public sealed class RoomService(params string[] extraArguments) : IDisposable
    {
        private const int StatusTimeoutMs = 5000;
        private const string AdapterName = "GoodbyeAhmet";

        private readonly object _lock = new();
        private Session? _session;

        public static void ClearFirewall() => RoomFirewall.Clear(CorePath, AdapterName);

        private static string CorePath => Path.Combine(AppPaths.EasyTierDirectory, "easytier-core.exe");
        private static string CliPath => Path.Combine(AppPaths.EasyTierDirectory, "easytier-cli.exe");

        private static string OptionsPath => Path.Combine(AppPaths.EasyTierDirectory, "rooms.json");

        public RoomStatus Status { get; private set; } = RoomStatus.Off;

        /// <summary>
        /// Raised whenever <see cref="Status"/> changes, often on a pool thread. Handlers must not
        /// wait for the UI thread, which may itself be waiting in <see cref="Leave"/>.
        /// </summary>
        public event EventHandler<RoomStatus>? StatusChanged;

        /// <summary>
        /// Enters the room, leaving the current one. Returns once the connection is being
        /// made; <see cref="StatusChanged"/> reports the rest. Call from a background thread.
        /// </summary>
        /// <param name="memberName">Shown to the other members.</param>
        public void Join(RoomCode code, string memberName)
        {
            lock (_lock)
            {
                LeaveLocked();
                ChildProcess.KillOrphans(CorePath);
                SetStatus(new RoomStatus(RoomPhase.Connecting, code, null, []));
                try
                {
                    _session = Start(code, RoomMember.CleanName(memberName));
                }
                catch (Exception ex)
                {
                    SetStatus(new RoomStatus(RoomPhase.Failed, code, null, [], ex.Message));
                    throw;
                }
            }
        }

        public void Leave()
        {
            lock (_lock) LeaveLocked();
        }

        private void LeaveLocked()
        {
            if (_session == null) return;
            EndSession();
            SetStatus(RoomStatus.Off);
            Logger.Info("[Room] Left.");
        }

        private void EndSession()
        {
            var session = _session!;
            _session = null;
            session.Cancel.Cancel();
            ChildProcess.Kill(session.Process);
            RoomFirewall.Clear(CorePath, AdapterName);
        }

        private Session Start(RoomCode code, string memberName)
        {
            foreach (var file in Directory.GetFiles(AppPaths.EasyTierDirectory)
                .Where(f => Path.GetExtension(f).ToLowerInvariant() is ".exe" or ".dll" or ".sys"))
            {
                if (!BinaryIntegrityService.Verify(file))
                    throw new InvalidOperationException($"File failed its integrity check: {file}");
            }

            var options = RoomOptions.Parse(File.ReadAllText(OptionsPath));
            File.WriteAllText(AppPaths.RoomRulesPath, options.Rules(), new UTF8Encoding(false));

            var portal = new IPEndPoint(IPAddress.Loopback, FreePort());
            var info = new ProcessStartInfo(CorePath)
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                WorkingDirectory = AppPaths.EasyTierDirectory,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };
            foreach (var argument in (string[])[
                "--config-file", AppPaths.RoomRulesPath,
                "--network-name", code.NetworkName(options.NetworkNamePrefix),
                "--hostname", memberName,
                "--dhcp", "true",
                "--dev-name", AdapterName,
                "--peers", .. options.Servers,
                "--listeners", .. options.Listeners,
                "--rpc-portal", portal.ToString(),
                "--enable-udp-broadcast-relay", options.ForwardBroadcasts ? "true" : "false",
                .. extraArguments])
            {
                info.ArgumentList.Add(argument);
            }
            // Other programs can read a command line, but not this.
            info.Environment["ET_NETWORK_SECRET"] = code.NetworkKey();

            var session = new Session(new Process { StartInfo = info }, code, portal, options);
            session.Process.OutputDataReceived += (_, e) => OnOutput(session, e.Data);
            session.Process.ErrorDataReceived += (_, e) => OnOutput(session, e.Data);
            RoomFirewall.AllowProgram(CorePath);
            session.Process.Start();
            try { ChildProcess.EndWithApp(session.Process); }
            catch
            {
                ChildProcess.Kill(session.Process);
                throw;
            }
            session.Process.BeginOutputReadLine();
            session.Process.BeginErrorReadLine();
            Logger.Info("[Room] Joining.");
            _ = Task.Run(() => WatchAsync(session));
            return session;
        }

        private static void OnOutput(Session session, string? line)
        {
            // easytier-core begins by printing its settings, the room's key included.
            // Only its dated event lines may reach the log.
            if (line == null || !DateTime.TryParse(line.Split(' ')[0], CultureInfo.InvariantCulture, out _)) return;
            Logger.Debug("[easytier] " + line);
            if (line.Contains(" ERROR ")) session.LastError = line[(line.IndexOf(" ERROR ") + 7)..].Trim();
        }

        private async Task WatchAsync(Session session)
        {
            var token = session.Cancel.Token;
            var started = Stopwatch.StartNew();
            try
            {
                while (true)
                {
                    await Task.Delay(session.Options.StatusIntervalMs, token).ConfigureAwait(false);
                    if (session.Process.HasExited)
                    {
                        Fail(session, $"EasyTier exited (code {session.Process.ExitCode}). {session.LastError}".Trim());
                        return;
                    }

                    var status = await ReadStatusAsync(session, token).ConfigureAwait(false);
                    if (status.Phase == RoomPhase.Connecting && started.Elapsed.TotalSeconds > session.Options.ConnectTimeoutSeconds)
                    {
                        // Keep trying in the background: the connection may come back.
                        status = status with { Phase = RoomPhase.Unreachable };
                    }
                    else if (status.Phase == RoomPhase.Connected)
                    {
                        started.Restart();
                    }

                    lock (_lock)
                    {
                        if (!ReferenceEquals(_session, session)) return;
                        SetStatus(status);
                    }
                }
            }
            catch (Exception) when (token.IsCancellationRequested) { /* left the room */ }
            catch (Exception ex)
            {
                Logger.Error("[Room] Watching the room failed.", ex);
                Fail(session, ex.Message);
            }
        }

        private void Fail(Session session, string error)
        {
            lock (_lock)
            {
                if (!ReferenceEquals(_session, session)) return;
                EndSession();
                SetStatus(new RoomStatus(RoomPhase.Failed, session.Code, null, [], error));
            }
        }

        private static async Task<RoomStatus> ReadStatusAsync(Session session, CancellationToken token)
        {
            var info = new ProcessStartInfo(CliPath)
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                WorkingDirectory = AppPaths.EasyTierDirectory,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
            };
            foreach (var argument in (string[])["-p", session.Portal.ToString(), "-o", "json", "peer"])
                info.ArgumentList.Add(argument);

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(StatusTimeoutMs);
            var process = Process.Start(info)!;
            try
            {
                var errors = process.StandardError.ReadToEndAsync(timeout.Token);
                var json = await process.StandardOutput.ReadToEndAsync(timeout.Token).ConfigureAwait(false);
                await errors.ConfigureAwait(false);
                await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
                return ParseStatus(process.ExitCode == 0 ? json : "[]", session.Code);
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                return ParseStatus("[]", session.Code);
            }
            finally
            {
                ChildProcess.Kill(process);
            }
        }

        /// <summary>Reads the output of "easytier-cli -o json peer".</summary>
        internal static RoomStatus ParseStatus(string json, RoomCode code)
        {
            var nodes = JsonSerializer.Deserialize<Node[]>(json) ?? [];
            var own = nodes.FirstOrDefault(n => n.IsLocal);
            var others = nodes.Where(n => !n.IsLocal).ToList();

            // The relay takes part in the network too, but has no address in it.
            var members = others.Where(n => n.PlainAddress != null)
                .Select(n => new RoomMember(n.Hostname, n.PlainAddress!, n.MeasuredLatency, n.IsDirect))
                .OrderBy(m => m.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(m => m.Address)
                .ToList();

            var connected = own?.PlainAddress != null && others.Count > 0;
            return new RoomStatus(connected ? RoomPhase.Connected : RoomPhase.Connecting, code, own?.PlainAddress, members);
        }

        private static int FreePort()
        {
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            return ((IPEndPoint)listener.LocalEndpoint).Port;
        }

        private void SetStatus(RoomStatus status)
        {
            if (status.Phase != Status.Phase) Logger.Info($"[Room] {status.Phase}, members={status.Members.Count}. {status.Error}".TrimEnd());
            Status = status;
            StatusChanged?.Invoke(this, status);
        }

        public void Dispose() => Leave();

        private sealed record Session(Process Process, RoomCode Code, IPEndPoint Portal, RoomOptions Options)
        {
            public CancellationTokenSource Cancel { get; } = new();
            public volatile string? LastError;
        }

        private sealed class Node
        {
            [JsonPropertyName("ipv4")] public string Address { get; set; } = "";
            [JsonPropertyName("hostname")] public string Hostname { get; set; } = "";
            [JsonPropertyName("cost")] public string Cost { get; set; } = "";
            [JsonPropertyName("lat_ms")] public string Latency { get; set; } = "";

            // EasyTier counts 500 ms for each leg of a relayed path it has not measured yet.
            public double? MeasuredLatency =>
                double.TryParse(Latency, CultureInfo.InvariantCulture, out var ms) && (IsDirect || ms < RoomMember.UnmeasuredLegMs) ? ms : null;

            public bool IsDirect => Cost == "p2p";
            public bool IsLocal => Cost == "Local";
            public string? PlainAddress => Address.Split('/')[0] is { Length: > 0 } address ? address : null;
        }
    }
}
