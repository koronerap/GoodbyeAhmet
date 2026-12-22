using Android.App;
using Android.Content;
using Android.Net;
using Android.OS;
using GoodbyeAhmet.Mobile.Services;

namespace GoodbyeAhmet.Mobile.Platforms.Android;

public enum VpnStatus { Off, Connecting, On }

/// <summary>Starts and stops the VPN service, and says how it is doing.</summary>
public static class Vpn
{
    public const int PermissionRequest = 1000;
    private static TaskCompletionSource<bool>? _permission;

    public static VpnStatus Status { get; private set; }
    public static DateTime Since { get; private set; }
    public static Func<long>? BlockedQueries { get; internal set; }

    /// <summary>Raised on any thread.</summary>
    public static event Action? Changed;
    /// <summary>Raised with the key of a message when the VPN ends without the user asking.</summary>
    public static event Action<string>? Failed;

    internal static void Report(VpnStatus status)
    {
        if (status == VpnStatus.On && Status != VpnStatus.On) Since = DateTime.Now;
        Status = status;
        Changed?.Invoke();
        VpnTileService.Refresh();
    }

    internal static void ReportFailure(string messageKey) => Failed?.Invoke(messageKey);

    /// <summary>Asks for Android's VPN permission when needed. False when the user refuses.</summary>
    public static async Task<bool> RequestPermissionAsync()
    {
        if (Platform.CurrentActivity is not { } activity) return false;
        if (VpnService.Prepare(activity) is not { } intent) return true;
        _permission?.TrySetResult(false);
        _permission = new TaskCompletionSource<bool>();
        activity.StartActivityForResult(intent, PermissionRequest);
        return await _permission.Task;
    }

    internal static void OnPermissionResult(Result result) => _permission?.TrySetResult(result == Result.Ok);

    /// <summary>Connects, or reconnects with the current settings.</summary>
    public static void Start(Context context)
    {
        var intent = new Intent(context, typeof(DpiBypassVpnService)).SetAction(DpiBypassVpnService.ActionConnect);
        if (OperatingSystem.IsAndroidVersionAtLeast(26)) context.StartForegroundService(intent);
        else context.StartService(intent);
    }

    public static void Stop(Context context)
    {
        if (Status == VpnStatus.Off) return;
        context.StartService(new Intent(context, typeof(DpiBypassVpnService)).SetAction(DpiBypassVpnService.ActionDisconnect));
    }

    /// <summary>Connects without any window. Does nothing if permission was never given.</summary>
    internal static void StartInBackground(Context context, string reason)
    {
        try
        {
            if (VpnService.Prepare(context) != null) { Log.Write($"{reason}: no VPN permission."); return; }
            Log.Write($"{reason}: connecting.");
            Start(context);
        }
        catch (Exception e) { Log.Write($"{reason}: could not start: {e.Message}"); }
    }
}
