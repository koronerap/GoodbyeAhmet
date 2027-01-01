using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Net;
using Android.Net.Wifi;
using Android.OS;
using Android.Runtime;
using Android.Systems;
using GoodbyeAhmet.Mobile.Core;
using GoodbyeAhmet.Mobile.Services;
using GoodbyeAhmet.Rooms;

namespace GoodbyeAhmet.Mobile.Platforms.Android;

/// <summary>
/// The local VPN. No traffic goes to a VPN server: packets are handled on the
/// phone by <see cref="TunEngine"/> and leave through the normal connection.
/// Android allows one VPN at a time, so the game room shares this one.
/// </summary>
[Service(
    Name = "com.goodbyeahmet.dpi.DpiBypassVpnService",
    Permission = "android.permission.BIND_VPN_SERVICE",
    ForegroundServiceType = ForegroundService.TypeSpecialUse,
    Exported = false)]
[IntentFilter(["android.net.VpnService"])]
public class DpiBypassVpnService : VpnService
{
    public const string ActionConnect = "com.goodbyeahmet.ACTION_CONNECT";
    public const string ActionDisconnect = "com.goodbyeahmet.ACTION_DISCONNECT";
    public const string ActionJoinRoom = "com.goodbyeahmet.ACTION_JOIN_ROOM";
    public const string ActionLeaveRoom = "com.goodbyeahmet.ACTION_LEAVE_ROOM";
    public const string ActionStop = "com.goodbyeahmet.ACTION_STOP";
    public const string ExtraCode = "code", ExtraName = "name";

    private const string ChannelId = "goodbyeahmet_vpn";
    private const int NotificationId = 1;

    private readonly object _lock = new();
    private FdTun? _tun;
    private Thread? _thread;
    private int _generation;
    private volatile bool _wantBypass;
    private volatile RoomSession? _room;
    private CancellationTokenSource? _updates;

    /// <summary>A room being entered or already entered.</summary>
    private sealed class RoomSession(RoomCode code)
    {
        public RoomCode Code { get; } = code;
        public CancellationTokenSource Cancel { get; } = new();
        /// <summary>Set once the room has given this phone an address.</summary>
        public volatile RoomRoute? Route;
        public RoomLink? Link;
    }

    private static LocalizationService Loc => LocalizationService.Instance;
    private static T Get<T>() where T : notnull => IPlatformApplication.Current!.Services.GetRequiredService<T>();

    public override StartCommandResult OnStartCommand(Intent? intent, [GeneratedEnum] StartCommandFlags flags, int startId)
    {
        switch (intent?.Action)
        {
            case ActionDisconnect:
                Get<SettingsService>().WasConnected = false;
                if (_room == null) { Shutdown("by the user"); return StartCommandResult.NotSticky; }
                _wantBypass = false;
                Vpn.Report(VpnStatus.Off);
                Rebuild();
                return StartCommandResult.NotSticky;

            case ActionStop:
                Get<SettingsService>().WasConnected = false;
                Shutdown("by the user");
                return StartCommandResult.NotSticky;

            case ActionJoinRoom when RoomCode.TryParse(intent.GetStringExtra(ExtraCode), out var code):
                var session = new RoomSession(code);
                var name = intent.GetStringExtra(ExtraName)!;
                Interlocked.Exchange(ref _room, session)?.Cancel.Cancel();
                Room.Report(new RoomStatus(RoomPhase.Connecting, code, null, []));
                ShowNotification();
                Task.Run(() => RunRoomAsync(session, name));
                return _wantBypass ? StartCommandResult.Sticky : StartCommandResult.NotSticky;

            case ActionLeaveRoom:
                if (Interlocked.Exchange(ref _room, null) is { } left) Task.Run(() => EndRoom(left, RoomStatus.Off));
                else if (!_wantBypass) Shutdown("nothing to do");
                return _wantBypass ? StartCommandResult.Sticky : StartCommandResult.NotSticky;
        }

        // Also reached without our action when Android's "Always-on VPN" starts
        // the service, or restarts it after running out of memory.
        _wantBypass = true;
        ShowNotification();
        Vpn.Report(VpnStatus.Connecting);
        Rebuild();
        return StartCommandResult.Sticky;
    }

    /// <summary>Brings the VPN interface in line with what is wanted now.</summary>
    private void Rebuild()
    {
        var generation = Interlocked.Increment(ref _generation);
        Task.Run(() => Connect(generation));
    }

    private void Connect(int generation)
    {
        lock (_lock)
        {
            if (generation != Volatile.Read(ref _generation)) return; // superseded
            var bypass = _wantBypass;
            var room = _room?.Route;
            try
            {
                if (!bypass && room == null)
                {
                    StopEngine();
                    if (_room == null) Shutdown("nothing left to do");
                    else ShowNotification();
                    return;
                }

                var settings = Get<SettingsService>();
                var blocklist = Get<DnsBlocklistService>();
                if (bypass && settings.AdBlockEnabled) blocklist.LoadFromCache();

                var profile = settings.Profile;
                var options = bypass ? new BypassOptions
                {
                    Trick = profile.Trick,
                    Dns = settings.DnsServers,
                    OnlySites = settings.TargetedMode ? SettingsService.ParseSites(settings.TargetSites) : null,
                    IsBlocked = settings.AdBlockEnabled && blocklist.DomainCount > 0 ? blocklist.IsBlocked : null,
                } : new BypassOptions();

                // The new interface replaces the old one without a gap.
                var descriptor = Build(bypass ? profile : null, room, settings.ExcludedApps).Establish();
                StopEngine();
                if (descriptor == null)
                {
                    Log.Write("Android refused the VPN interface.");
                    Fail("VpnDenied");
                    return;
                }

                var tun = new FdTun(descriptor);
                Volatile.Write(ref _tun, tun);
                var engine = new TunEngine(tun, options, Log.Write, room);
                _thread = new Thread(() => Run(engine, tun)) { Name = "TunEngine", IsBackground = true };
                _thread.Start();

                if (bypass)
                {
                    Vpn.BlockedQueries = () => engine.BlockedQueries;
                    settings.WasConnected = true;
                    Log.Write($"Connected. Profile={profile.Key}, DNS={string.Join(", ", options.Dns.Select(d => d.ToString()))}, " +
                        $"targeted={settings.TargetedMode}, blocklist={(options.IsBlocked == null ? 0 : blocklist.DomainCount)}, excluded={settings.ExcludedApps.Count}, room={room != null}");
                    if (Vpn.Status != VpnStatus.On) Vpn.Report(VpnStatus.On);
                    if (_updates == null) _ = Installer.RunInBackgroundAsync(settings, (_updates = new CancellationTokenSource()).Token);
                }
                else
                {
                    _updates?.Cancel();
                    _updates = null;
                    Log.Write("The interface serves only the room.");
                }
                ShowNotification();
            }
            catch (Exception e)
            {
                Log.Write($"Connect failed: {e}");
                Fail("ConnectFailed");
            }
        }
    }

    /// <param name="profile">Null while only a room is open.</param>
    private Builder Build(BypassProfile? profile, RoomRoute? room, IEnumerable<string> excludedApps)
    {
        var builder = new Builder(this).SetSession("Goodbye Ahmet").SetMtu(room == null ? Packet.Mtu : Packet.RoomMtu);

        if (room != null)
        {
            // First, so that calls to everybody carry this address as their sender.
            builder.AddAddress(room.Address, RoomRoute.PrefixLength);
            builder.AddRoute(room.Network, RoomRoute.PrefixLength);
            builder.AddRoute("255.255.255.255", 32);
        }

        if (profile != null)
        {
            builder.AddAddress("10.120.0.1", 24);
            builder.AddDnsServer(TunEngine.DnsAddress);
        }

        if (profile is null or { Trick: HelloTrick.None })
        {
            // Only DNS and the room enter the tunnel. Everything else, IPv6
            // included, keeps its normal path and full speed.
            if (profile != null) builder.AddRoute(TunEngine.DnsAddress, 32);
            builder.AllowFamily(OsConstants.AfInet).AllowFamily(OsConstants.AfInet6);
        }
        else
        {
            // IPv6 is left out, which makes apps use IPv4, where names are split.
            builder.AddRoute("0.0.0.0", 0);
        }

        if (OperatingSystem.IsAndroidVersionAtLeast(29)) builder.SetMetered(false);

        // Our own sockets must not loop back into the tunnel.
        builder.AddDisallowedApplication(PackageName!);
        foreach (var app in excludedApps)
        {
            try { builder.AddDisallowedApplication(app); }
            catch (PackageManager.NameNotFoundException) { } // uninstalled since
        }
        return builder;
    }

    // ---- Room ---------------------------------------------------------------

    private static readonly SemaphoreSlim RoomGate = new(1, 1);
    /// <summary>The room EasyTier runs now. Guarded by the gate.</summary>
    private static RoomSession? _running;

    /// <summary>
    /// Between packets the phone's Wi-Fi sleeps, which delays what other members send by
    /// tens of milliseconds. Android asks for a different mode before version 10.
    /// </summary>
    private WifiManager.WifiLock? KeepWifiAwake()
    {
        var mode = OperatingSystem.IsAndroidVersionAtLeast(29) ? WifiMode.FullLowLatency : WifiMode.FullHighPerf;
        var wifi = (WifiManager?)ApplicationContext!.GetSystemService(WifiService);
        var wifiLock = wifi?.CreateWifiLock(mode, "GoodbyeAhmet:room");
        wifiLock?.SetReferenceCounted(false);
        wifiLock?.Acquire();
        return wifiLock;
    }

    private async Task RunRoomAsync(RoomSession session, string memberName)
    {
        var token = session.Cancel.Token;
        WifiManager.WifiLock? wifiLock = null;
        try
        {
            wifiLock = KeepWifiAwake();
            using var stream = await FileSystem.OpenAppPackageFileAsync("rooms.json");
            using var reader = new StreamReader(stream);
            var options = RoomOptions.Parse(await reader.ReadToEndAsync(token));

            await RoomGate.WaitAsync(token);
            try
            {
                StopRunning(); // another room, left a moment ago
                EasyTier.Start(session.Code, RoomMember.CleanName(memberName), options);
                _running = session;
            }
            finally { RoomGate.Release(); }
            Log.Write("Room: joining.");

            var lastSeen = System.Diagnostics.Stopwatch.StartNew();
            while (true)
            {
                await Task.Delay(options.StatusIntervalMs, token);
                var status = EasyTier.ReadStatus(session.Code);
                if (status.Address != null && status.Address != session.Route?.Address) Attach(session, status.Address);

                if (status.Phase == RoomPhase.Connected) lastSeen.Restart();
                else if (lastSeen.Elapsed.TotalSeconds > options.ConnectTimeoutSeconds) status = status with { Phase = RoomPhase.Unreachable };
                if (_room != session) return;
                if (status.Phase != Room.Status.Phase) Log.Write($"Room: {status.Phase}, members={status.Members.Count}.");
                Room.Report(status);
            }
        }
        catch (Exception) when (token.IsCancellationRequested) { } // left the room
        catch (Exception e)
        {
            Log.Write($"Room failed: {e}");
            if (Interlocked.CompareExchange(ref _room, null, session) == session)
                EndRoom(session, new RoomStatus(RoomPhase.Failed, session.Code, null, [], e.Message));
        }
        finally { wifiLock?.Release(); }
    }

    /// <summary>Connects the apps on this phone with the room, now that its address is known.</summary>
    private void Attach(RoomSession session, string address)
    {
        lock (session)
        {
            if (session.Cancel.IsCancellationRequested) return;
            session.Link ??= new RoomLink((packet, length) => Volatile.Read(ref _tun)?.Write(packet.AsSpan(0, length)));
            // EasyTier asks for the descriptor again whenever its address changes.
            EasyTier.Attach(session.Link.Descriptor);
            session.Route = new RoomRoute(System.Net.IPAddress.Parse(address), session.Link.Send);
        }
        Rebuild();
    }

    private void EndRoom(RoomSession session, RoomStatus status)
    {
        session.Cancel.Cancel();
        CloseRoom(session);
        if (_room != null) return; // another room was opened in the meantime
        Log.Write("Room: closed.");
        Room.Report(status);
        Rebuild();
    }

    private static void CloseRoom(RoomSession session)
    {
        RoomGate.Wait();
        try { if (_running == session) StopRunning(); }
        finally { RoomGate.Release(); }
    }

    private static void StopRunning()
    {
        if (_running is not { } session) return;
        lock (session)
        {
            try { EasyTier.Stop(); }
            catch (Exception e) { Log.Write($"Room did not stop cleanly: {e.Message}"); }
            session.Link?.Dispose();
            session.Link = null;
        }
        _running = null;
    }

    // ---- Engine -------------------------------------------------------------

    private void Run(TunEngine engine, FdTun tun)
    {
        try { engine.Run(); }
        catch (Exception e) { Log.Write($"Engine stopped: {e}"); }
        finally { tun.Dispose(); }
    }

    private void StopEngine()
    {
        _tun?.Stop();
        _thread?.Join(3000);
        _thread = null;
        Volatile.Write(ref _tun, null);
        Vpn.BlockedQueries = null;
    }

    private void Fail(string messageKey)
    {
        Vpn.ReportFailure(messageKey);
        Shutdown(messageKey);
    }

    private void Shutdown(string reason)
    {
        Interlocked.Increment(ref _generation);
        _wantBypass = false;
        if (Interlocked.Exchange(ref _room, null) is { } room)
        {
            room.Cancel.Cancel();
            Room.Report(RoomStatus.Off);
            Task.Run(() => CloseRoom(room));
        }
        lock (_lock)
        {
            if (_tun != null) Log.Write($"Disconnected: {reason}.");
            StopEngine();
            _updates?.Cancel();
            _updates = null;
            Vpn.Report(VpnStatus.Off);
        }
        if (OperatingSystem.IsAndroidVersionAtLeast(24)) StopForeground(StopForegroundFlags.Remove);
        StopSelf();
    }

    /// <summary>Another VPN app took over, or the user switched this one off in Android's settings.</summary>
    public override void OnRevoke()
    {
        Get<SettingsService>().WasConnected = false;
        Vpn.ReportFailure("VpnRevoked");
        Shutdown("revoked by Android");
    }

    public override void OnDestroy()
    {
        Shutdown("service destroyed");
        base.OnDestroy();
    }

    private void ShowNotification()
    {
        if (OperatingSystem.IsAndroidVersionAtLeast(26))
        {
            var channel = new NotificationChannel(ChannelId, "Goodbye Ahmet", NotificationImportance.Low);
            channel.SetShowBadge(false);
            ((NotificationManager)GetSystemService(NotificationService)!).CreateNotificationChannel(channel);
        }

        var open = PendingIntent.GetActivity(this, 0, new Intent(this, typeof(MainActivity)), PendingIntentFlags.Immutable);
        var stop = PendingIntent.GetService(this, 1, new Intent(this, typeof(DpiBypassVpnService)).SetAction(ActionStop), PendingIntentFlags.Immutable);
#pragma warning disable CA1422 // the constructor without a channel is for Android 7
        var builder = OperatingSystem.IsAndroidVersionAtLeast(26) ? new Notification.Builder(this, ChannelId) : new Notification.Builder(this);
#pragma warning restore CA1422
        var notification = builder
            .SetContentTitle(Loc[_wantBypass ? Vpn.Status == VpnStatus.On ? "Connected" : "Connecting"
                : _room?.Route != null ? "RoomConnected" : "Connecting"])!
            .SetContentText(_wantBypass ? Loc["Profile_" + Get<SettingsService>().Profile.Key] : Loc["RoomTitle"])!
            .SetSmallIcon(Resource.Drawable.ic_split)!
            .SetColor(global::Android.Graphics.Color.ParseColor("#1769F0"))!
            .SetContentIntent(open)!
            .SetOngoing(true)!
            .AddAction(new Notification.Action.Builder(null as global::Android.Graphics.Drawables.Icon, Loc["Disconnect"], stop).Build())!
            .Build();

        if (OperatingSystem.IsAndroidVersionAtLeast(34)) StartForeground(NotificationId, notification, ForegroundService.TypeSpecialUse);
        else StartForeground(NotificationId, notification);
    }
}
