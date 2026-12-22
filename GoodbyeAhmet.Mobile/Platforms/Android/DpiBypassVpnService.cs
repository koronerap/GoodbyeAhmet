using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Net;
using Android.OS;
using Android.Runtime;
using Android.Systems;
using GoodbyeAhmet.Mobile.Core;
using GoodbyeAhmet.Mobile.Services;

namespace GoodbyeAhmet.Mobile.Platforms.Android;

/// <summary>
/// The local VPN. No traffic goes to a VPN server: packets are handled on the
/// phone by <see cref="TunEngine"/> and leave through the normal connection.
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

    private const string ChannelId = "goodbyeahmet_vpn";
    private const int NotificationId = 1;

    private readonly object _lock = new();
    private FdTun? _tun;
    private Thread? _thread;
    private int _generation;
    private CancellationTokenSource? _updates;

    private static LocalizationService Loc => LocalizationService.Instance;
    private static T Get<T>() where T : notnull => IPlatformApplication.Current!.Services.GetRequiredService<T>();

    public override StartCommandResult OnStartCommand(Intent? intent, [GeneratedEnum] StartCommandFlags flags, int startId)
    {
        if (intent?.Action == ActionDisconnect)
        {
            Get<SettingsService>().WasConnected = false;
            Shutdown("by the user");
            return StartCommandResult.NotSticky;
        }

        // Also reached without our action when Android's "Always-on VPN" starts
        // the service, or restarts it after running out of memory.
        ShowNotification();
        var generation = Interlocked.Increment(ref _generation);
        Vpn.Report(VpnStatus.Connecting);
        Task.Run(() => Connect(generation));
        return StartCommandResult.Sticky;
    }

    private void Connect(int generation)
    {
        lock (_lock)
        {
            if (generation != Volatile.Read(ref _generation)) return; // superseded
            try
            {
                var settings = Get<SettingsService>();
                var blocklist = Get<DnsBlocklistService>();
                if (settings.AdBlockEnabled) blocklist.LoadFromCache();

                var profile = settings.Profile;
                var options = new BypassOptions
                {
                    Trick = profile.Trick,
                    Dns = settings.DnsServers,
                    OnlySites = settings.TargetedMode ? SettingsService.ParseSites(settings.TargetSites) : null,
                    IsBlocked = settings.AdBlockEnabled && blocklist.DomainCount > 0 ? blocklist.IsBlocked : null,
                };

                // The new interface replaces the old one without a gap.
                var descriptor = Build(profile, settings.ExcludedApps).Establish();
                StopEngine();
                if (descriptor == null)
                {
                    Log.Write("Android refused the VPN interface.");
                    Fail("VpnDenied");
                    return;
                }

                var tun = _tun = new FdTun(descriptor);
                var engine = new TunEngine(tun, options, Log.Write);
                _thread = new Thread(() => Run(engine, tun)) { Name = "TunEngine", IsBackground = true };
                _thread.Start();

                Vpn.BlockedQueries = () => engine.BlockedQueries;
                settings.WasConnected = true;
                Log.Write($"Connected. Profile={profile.Key}, DNS={string.Join(", ", options.Dns.Select(d => d.ToString()))}, " +
                    $"targeted={settings.TargetedMode}, blocklist={(options.IsBlocked == null ? 0 : blocklist.DomainCount)}, excluded={settings.ExcludedApps.Count}");
                Vpn.Report(VpnStatus.On);
                if (_updates == null) _ = Installer.RunInBackgroundAsync(settings, (_updates = new CancellationTokenSource()).Token);
                ShowNotification();
            }
            catch (Exception e)
            {
                Log.Write($"Connect failed: {e}");
                Fail("ConnectFailed");
            }
        }
    }

    private Builder Build(BypassProfile profile, IEnumerable<string> excludedApps)
    {
        var builder = new Builder(this)
            .SetSession("Goodbye Ahmet")
            .SetMtu(Packet.Mtu)
            .AddAddress("10.120.0.1", 24)
            .AddDnsServer(TunEngine.DnsAddress);

        if (profile.Trick == HelloTrick.None)
        {
            // Only DNS enters the tunnel. Everything else, IPv6 included, keeps
            // its normal path and full speed.
            builder.AddRoute(TunEngine.DnsAddress, 32);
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
        (_tun, _thread) = (null, null);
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
        var stop = PendingIntent.GetService(this, 1, new Intent(this, typeof(DpiBypassVpnService)).SetAction(ActionDisconnect), PendingIntentFlags.Immutable);
#pragma warning disable CA1422 // the constructor without a channel is for Android 7
        var builder = OperatingSystem.IsAndroidVersionAtLeast(26) ? new Notification.Builder(this, ChannelId) : new Notification.Builder(this);
#pragma warning restore CA1422
        var notification = builder
            .SetContentTitle(Loc[Vpn.Status == VpnStatus.On ? "Connected" : "Connecting"])!
            .SetContentText(Loc["Profile_" + Get<SettingsService>().Profile.Key])!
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
