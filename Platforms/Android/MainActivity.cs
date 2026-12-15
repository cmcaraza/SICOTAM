using Android.App;
using Android.Content.PM;
using Android.OS;

namespace SICOTAM;

[Activity(
    Theme = "@style/Maui.SplashTheme",
    MainLauncher = true,
    LaunchMode = LaunchMode.SingleTop,
    ScreenOrientation = ScreenOrientation.SensorLandscape,
    ConfigurationChanges = ConfigChanges.ScreenSize | ConfigChanges.Orientation | ConfigChanges.UiMode | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.Density)]
public class MainActivity : MauiAppCompatActivity
{
    private const int RequestPostNotificationsCode = 5005;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        RequestNotificationPermissionIfNeeded();
    }

    private void RequestNotificationPermissionIfNeeded()
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(33))
            return;

        const string permission = global::Android.Manifest.Permission.PostNotifications;
        if (CheckSelfPermission(permission) != global::Android.Content.PM.Permission.Granted)
        {
            RequestPermissions(new[] { permission }, RequestPostNotificationsCode);
        }
    }
}