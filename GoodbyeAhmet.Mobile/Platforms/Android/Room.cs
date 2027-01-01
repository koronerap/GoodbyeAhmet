using Android.Content;
using GoodbyeAhmet.Rooms;

namespace GoodbyeAhmet.Mobile.Platforms.Android;

/// <summary>Enters and leaves rooms through the VPN service, and says who is there.</summary>
public static class Room
{
    public static RoomStatus Status { get; private set; } = RoomStatus.Off;

    /// <summary>Raised on any thread.</summary>
    public static event Action<RoomStatus>? Changed;

    internal static void Report(RoomStatus status)
    {
        Status = status;
        Changed?.Invoke(status);
    }

    /// <summary>Needs the VPN permission.</summary>
    public static void Join(Context context, RoomCode code, string memberName)
    {
        var intent = new Intent(context, typeof(DpiBypassVpnService)).SetAction(DpiBypassVpnService.ActionJoinRoom)
            .PutExtra(DpiBypassVpnService.ExtraCode, code.ToString())
            .PutExtra(DpiBypassVpnService.ExtraName, memberName);
        if (OperatingSystem.IsAndroidVersionAtLeast(26)) context.StartForegroundService(intent);
        else context.StartService(intent);
    }

    public static void Leave(Context context) =>
        context.StartService(new Intent(context, typeof(DpiBypassVpnService)).SetAction(DpiBypassVpnService.ActionLeaveRoom));
}
