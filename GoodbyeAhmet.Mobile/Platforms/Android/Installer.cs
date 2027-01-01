using GoodbyeAhmet.Rooms;
using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Net;
using GoodbyeAhmet.Mobile.Services;

namespace GoodbyeAhmet.Mobile.Platforms.Android;

/// <summary>
/// Installs a downloaded update. From Android 12 on, an app may update itself
/// without asking, once the user has allowed it to install apps. Otherwise
/// Android shows its own question. Android refuses packages whose signature
/// differs from the installed copy's.
/// </summary>
[BroadcastReceiver(Name = "com.goodbyeahmet.dpi.InstallResultReceiver", Exported = false)]
public class Installer : BroadcastReceiver
{
    private const string ExtraInteractive = "interactive";
    private static TaskCompletionSource<string?>? _result;

    public static bool CanInstallSilently =>
        OperatingSystem.IsAndroidVersionAtLeast(31) && Platform.AppContext.PackageManager!.CanRequestPackageInstalls();

    public static bool IsOnUnmeteredNetwork =>
        Platform.AppContext.GetSystemService(Context.ConnectivityService) is ConnectivityManager { IsActiveNetworkMetered: false };

    /// <summary>
    /// Returns null when Android took over, or a reason for failure. After a
    /// successful install this process ends.
    /// </summary>
    public static async Task<string?> InstallAsync(string apk, bool interactive)
    {
        var context = Platform.AppContext;
        var installer = context.PackageManager!.PackageInstaller;
        var parameters = new PackageInstaller.SessionParams(PackageInstallMode.FullInstall);
        parameters.SetAppPackageName(context.PackageName);
        if (OperatingSystem.IsAndroidVersionAtLeast(31)) parameters.SetRequireUserAction((int)PackageInstallUserAction.NotRequired);

        var id = installer.CreateSession(parameters);
        using var session = installer.OpenSession(id);
        await using (var source = File.OpenRead(apk))
        await using (var target = session.OpenWrite("update", 0, source.Length))
        {
            await source.CopyToAsync(target).ConfigureAwait(false);
            session.Fsync(target);
        }

        _result = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var intent = new Intent(context, typeof(Installer)).PutExtra(ExtraInteractive, interactive);
        // Android adds the result to the intent, so it has to be mutable.
        var flags = PendingIntentFlags.UpdateCurrent | (OperatingSystem.IsAndroidVersionAtLeast(31) ? PendingIntentFlags.Mutable : 0);
        session.Commit(PendingIntent.GetBroadcast(context, id, intent, flags)!.IntentSender);
        return await _result.Task.ConfigureAwait(false);
    }

    public override void OnReceive(Context? context, Intent? intent)
    {
        if (context == null || intent == null) return;
        var status = (PackageInstallStatus)intent.GetIntExtra(PackageInstaller.ExtraStatus, (int)PackageInstallStatus.Failure);
        Log.Write($"[Update] Installer says {status} {intent.GetStringExtra(PackageInstaller.ExtraStatusMessage)}");
        switch (status)
        {
            case PackageInstallStatus.PendingUserAction:
#pragma warning disable CA1422 // the typed overload needs Android 13
                var question = (Intent?)intent.GetParcelableExtra(Intent.ExtraIntent);
#pragma warning restore CA1422
                if (question != null && intent.GetBooleanExtra(ExtraInteractive, false))
                    context.StartActivity(question.AddFlags(ActivityFlags.NewTask));
                else
                    context.PackageManager!.PackageInstaller.AbandonSession(intent.GetIntExtra(PackageInstaller.ExtraSessionId, 0));
                _result?.TrySetResult(null);
                break;
            case PackageInstallStatus.Success or PackageInstallStatus.FailureAborted:
                _result?.TrySetResult(null);
                break;
            default:
                _result?.TrySetResult(intent.GetStringExtra(PackageInstaller.ExtraStatusMessage) ?? status.ToString());
                break;
        }
    }

    /// <summary>
    /// Keeps the app current while the VPN is on. Installs only on Wi-Fi and
    /// while the app is not on screen and no room is open, since an update would
    /// drop the player from the game; the VPN returns by itself afterwards.
    /// </summary>
    public static async Task RunInBackgroundAsync(SettingsService settings, CancellationToken ct)
    {
        try
        {
            for (var wait = TimeSpan.FromMinutes(5); ; wait = TimeSpan.FromHours(8))
            {
                await Task.Delay(wait, ct).ConfigureAwait(false);
                if (!settings.CheckForUpdates || !CanInstallSilently || !IsOnUnmeteredNetwork) continue;
                try
                {
                    if (await UpdateService.CheckAsync().ConfigureAwait(false) is not { } update) continue;
                    var apk = await UpdateService.DownloadAsync(update, new Progress<double>()).ConfigureAwait(false);
                    while (MainActivity.IsOnScreen || Room.Status.Phase is not (RoomPhase.Off or RoomPhase.Failed)) await Task.Delay(TimeSpan.FromMinutes(1), ct).ConfigureAwait(false);
                    Log.Write($"[Update] Installing {update.Version} in the background.");
                    if (await InstallAsync(apk, interactive: false).ConfigureAwait(false) is { } error) Log.Write($"[Update] {error}");
                }
                catch (Exception e) when (e is not System.OperationCanceledException || !ct.IsCancellationRequested) { Log.Write($"[Update] {e.Message}"); }
            }
        }
        catch (System.OperationCanceledException) { }
    }
}
