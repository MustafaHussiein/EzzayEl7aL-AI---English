using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.Views;
using EzzayEl7aL.Platforms.Android.Services;

namespace EzzayEl7aL;

    [Activity(
        Theme = "@style/Maui.SplashTheme",
        MainLauncher = true,
        ConfigurationChanges =
            ConfigChanges.ScreenSize |
            ConfigChanges.Orientation |
            ConfigChanges.UiMode |
            ConfigChanges.ScreenLayout |
            ConfigChanges.SmallestScreenSize |
            ConfigChanges.Density)]
    public class MainActivity : MauiAppCompatActivity
    {
        protected override void OnCreate(Bundle? savedInstanceState)
        {
            base.OnCreate(savedInstanceState);

            StartAppService();

            Window?.SetFlags(
                WindowManagerFlags.KeepScreenOn,
                WindowManagerFlags.KeepScreenOn);
        }

        private void StartAppService()
        {
            try
            {
                var serviceIntent = new Intent(
                    this,
                    typeof(AppForegroundService));

                if (Build.VERSION.SdkInt >= BuildVersionCodes.O)
                    StartForegroundService(serviceIntent);
                else
                    StartService(serviceIntent);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(
                    $"Service start error: {ex}");
            }
        }
    }
