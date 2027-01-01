using System.Diagnostics;
using EzzayEl7aL.Models;
using EzzayEl7aL.Services;

namespace EzzayEl7aL
{
    public partial class App : Application
    {
        public static IServiceProvider Services { get; private set; }

        // Bump this number to wipe saved data on the next launch / app update.
        private const int DataSchemaVersion = 1;
        private const string DataSchemaKey = "data_schema_version";

        // Folders (inside AppData/Cache) that must survive a reset, e.g. downloaded speech models.
        private static readonly string[] KeepFolders = { "models" };

        /// <summary>
        /// Clears preferences, secure storage and app files on first launch
        /// or whenever DataSchemaVersion changes. Must run before services read any data.
        /// </summary>
        private static void ResetDataIfNeeded()
        {
            try
            {
                if (Preferences.Default.Get(DataSchemaKey, 0) == DataSchemaVersion)
                    return;

                Debug.WriteLine("🧹 Clearing saved data (first run or schema change)...");

                Preferences.Default.Clear();
                try { SecureStorage.Default.RemoveAll(); } catch { }

                foreach (var root in new[] { FileSystem.AppDataDirectory, FileSystem.CacheDirectory })
                    ClearDirectory(root);

                Preferences.Default.Set(DataSchemaKey, DataSchemaVersion);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"⚠️ Data reset failed: {ex.Message}");
            }
        }

        private static void ClearDirectory(string root)
        {
            if (!Directory.Exists(root)) return;

            foreach (var file in Directory.GetFiles(root))
            {
                try { File.Delete(file); } catch { }
            }

            foreach (var dir in Directory.GetDirectories(root))
            {
                var name = Path.GetFileName(dir);
                if (KeepFolders.Contains(name, StringComparer.OrdinalIgnoreCase))
                    continue;
                try { Directory.Delete(dir, true); } catch { }
            }
        }

#if ANDROID
        private async Task RequestNotificationPermissionAsync()
        {
            // Only needed on Android 13+ (API 33+)
            if (Android.OS.Build.VERSION.SdkInt < Android.OS.BuildVersionCodes.Tiramisu)
                return;

            // Wait until the shell is on screen (permission dialogs and alerts need the UI)
            for (int i = 0; i < 50 && Shell.Current == null; i++)
                await Task.Delay(200);

            await MainThread.InvokeOnMainThreadAsync(async () =>
            {
                var status = await Permissions.CheckStatusAsync<Permissions.PostNotifications>();
                if (status == PermissionStatus.Granted) return;

                status = await Permissions.RequestAsync<Permissions.PostNotifications>();
                if (status != PermissionStatus.Granted)
                {
                    // User denied — show a one-time explanation with deep link to settings
                    await ShowNotificationSettingsGuide();
                }
            });
        }

        private async Task ShowNotificationSettingsGuide()
        {
            if (Shell.Current == null) return;

            bool goToSettings = await Shell.Current.DisplayAlert(
                "تم رفض الإذن",
                "لإعادة تفعيل الإشعارات، يرجى فتح الإعدادات",
                "إفتح الإعدادات",
                "ليس الآن");

            if (!goToSettings) return;

            try
            {
                var intent = new Android.Content.Intent(
                    Android.Provider.Settings.ActionAppNotificationSettings);
                intent.PutExtra(
                    Android.Provider.Settings.ExtraAppPackage,
                    Android.App.Application.Context.PackageName);
                intent.AddFlags(Android.Content.ActivityFlags.NewTask);
                Android.App.Application.Context.StartActivity(intent);
            }
            catch (Exception ex)
            {
                // Fallback to general app settings if specific notification settings unavailable
                Debug.WriteLine($"⚠️ Notification settings intent failed: {ex.Message}");
                try
                {
                    var fallback = new Android.Content.Intent(
                        Android.Provider.Settings.ActionApplicationDetailsSettings);
                    fallback.SetData(Android.Net.Uri.Parse(
                        $"package:{Android.App.Application.Context.PackageName}"));
                    fallback.AddFlags(Android.Content.ActivityFlags.NewTask);
                    Android.App.Application.Context.StartActivity(fallback);
                }
                catch { }
            }
        }
#endif

#if WINDOWS
        /// <summary>Min / max / close: no background colour, white icons.</summary>
        private static void StyleCaptionButtons()
        {
            Microsoft.Maui.Handlers.WindowHandler.Mapper.AppendToMapping("CaptionButtons", (handler, view) =>
            {
                var window = handler.PlatformView;
                void Apply()
                {
                    var bar = window.AppWindow.TitleBar;
                    bar.ButtonBackgroundColor = Microsoft.UI.Colors.Transparent;
                    bar.ButtonInactiveBackgroundColor = Microsoft.UI.Colors.Transparent;
                    bar.ButtonForegroundColor = Microsoft.UI.Colors.White;
                    bar.ButtonInactiveForegroundColor = Microsoft.UI.Colors.Black;
                    bar.ButtonHoverBackgroundColor = global::Windows.UI.Color.FromArgb(40, 255, 255, 255);
                    bar.ButtonHoverForegroundColor = Microsoft.UI.Colors.White;
                }
                Apply();
                window.Activated += (s, e) => Apply();   // in case something repaints them later
            });
        }
#endif

        public App(IServiceProvider services)
        {
            // 1) Reset saved data first, before any service touches storage
            ResetDataIfNeeded();

            InitializeComponent();
            Services = services;

#if WINDOWS
            // Keep the Windows title-bar buttons (min/max/close) away from the Shell back button.
            // Must be registered BEFORE the window is created.
            EzzayEl7aL.WinUI.WindowChromeFix.Register();
            //StyleCaptionButtons();
#endif

            var shell = Services.GetRequiredService<AppShell>();
            // On Arabic / RTL devices Shell mirrors its back button to the top-right (under the caption buttons).
            // The UI is built left-to-right, so pin it.
            shell.FlowDirection = FlowDirection.LeftToRight;
            MainPage = shell;

            // 2) Everything below runs in the background so the first screen is not blocked
            Task.Run(async () =>
            {
                try
                {
                    var notifSvc = ServiceHelper.GetService<INotificationService>();
                    MediaManager.SetNotificationService(notifSvc);
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"⚠️ Pre-warm warning: {ex.Message}");
                }

#if ANDROID
                try { await RequestNotificationPermissionAsync(); }
                catch (Exception ex) { Debug.WriteLine($"⚠️ Notification permission: {ex.Message}"); }
#endif
            });
        }
    }
}