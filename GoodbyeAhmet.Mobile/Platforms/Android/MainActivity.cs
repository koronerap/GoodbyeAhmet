using Android.App;
using Android.Content;
using Android.Content.PM;
using GoodbyeAhmet.Mobile.Platforms.Android;

namespace GoodbyeAhmet.Mobile;

[Activity(Theme = "@style/Maui.SplashTheme", MainLauncher = true, LaunchMode = LaunchMode.SingleTask, ScreenOrientation = ScreenOrientation.Portrait,
    ConfigurationChanges = ConfigChanges.ScreenSize | ConfigChanges.Orientation | ConfigChanges.UiMode | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.Density)]
public class MainActivity : MauiAppCompatActivity
{
    public static bool IsOnScreen { get; private set; }

    protected override void OnStart() { base.OnStart(); IsOnScreen = true; }
    protected override void OnStop() { IsOnScreen = false; base.OnStop(); }

    protected override void OnActivityResult(int requestCode, Result resultCode, Intent? data)
    {
        base.OnActivityResult(requestCode, resultCode, data);
        if (requestCode == Vpn.PermissionRequest) Vpn.OnPermissionResult(resultCode);
    }
}
