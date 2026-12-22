using Android.App;
using Android.Content;
using Android.Net;
using Android.Service.QuickSettings;
using GoodbyeAhmet.Mobile.Services;

namespace GoodbyeAhmet.Mobile.Platforms.Android;

/// <summary>Connects after the phone starts, and again after the app is updated.</summary>
[BroadcastReceiver(Name = "com.goodbyeahmet.dpi.StartupReceiver", Enabled = true, Exported = true)]
[IntentFilter([Intent.ActionBootCompleted, Intent.ActionMyPackageReplaced])]
public class StartupReceiver : BroadcastReceiver
{
    public override void OnReceive(Context? context, Intent? intent)
    {
        if (context == null) return;
        var settings = IPlatformApplication.Current!.Services.GetRequiredService<SettingsService>();
        if (intent?.Action == Intent.ActionBootCompleted && settings.StartOnBoot) Vpn.StartInBackground(context, "Phone started");
        else if (intent?.Action == Intent.ActionMyPackageReplaced && settings.WasConnected) Vpn.StartInBackground(context, "App updated");
    }
}

/// <summary>The switch in Android's quick settings.</summary>
[Service(Name = "com.goodbyeahmet.dpi.VpnTileService", Label = "Goodbye Ahmet", Icon = "@drawable/ic_split",
    Permission = "android.permission.BIND_QUICK_SETTINGS_TILE", Exported = true)]
[IntentFilter(["android.service.quicksettings.action.QS_TILE"])]
public class VpnTileService : TileService
{
    public static void Refresh()
    {
        var context = Platform.AppContext;
        try { RequestListeningState(context, new ComponentName(context, Java.Lang.Class.FromType(typeof(VpnTileService)))); }
        catch (Exception e) { Log.Write($"Tile not refreshed: {e.Message}"); }
    }

    public override void OnStartListening()
    {
        if (QsTile is not { } tile) return;
        tile.State = Vpn.Status == VpnStatus.Off ? TileState.Inactive : TileState.Active;
        tile.UpdateTile();
    }

    public override void OnClick()
    {
        if (Vpn.Status != VpnStatus.Off) { Vpn.Stop(this); return; }
        if (VpnService.Prepare(this) == null) { Vpn.Start(this); return; }

        // Android's permission question needs a window.
        var open = new Intent(this, typeof(MainActivity)).AddFlags(ActivityFlags.NewTask);
        if (OperatingSystem.IsAndroidVersionAtLeast(34))
            StartActivityAndCollapse(PendingIntent.GetActivity(this, 2, open, PendingIntentFlags.Immutable)!);
        else
#pragma warning disable CA1422
            StartActivityAndCollapse(open);
#pragma warning restore CA1422
    }
}
