using Android.App;
using Android.Content;
using Android.OS;
using AndroidX.Core.App;
using EzzayEl7aL.Services;
using static Android.Resource;
using Application = Android.App.Application;
using Resource = Microsoft.Maui.Controls.Resource;
namespace EzzayEl7aL.Platforms.Android.Services
{
    public class AndroidNotificationService : INotificationService
    {
        private const string ChannelId = "ezzay_channel";
        private const string ChannelName = "EzzayEl7aL";
        private static int _notifId = 0;

        public void Show(string title, string message)
        {
            try
            {
                var context = Application.Context;

                // ✅ Guard: don't post if notifications are disabled
                var manager = (NotificationManager)context
                    .GetSystemService(Context.NotificationService)!;

                if (Build.VERSION.SdkInt >= BuildVersionCodes.N &&
                    !manager.AreNotificationsEnabled())
                {
                    System.Diagnostics.Debug.WriteLine("⚠️ Notifications disabled by user — skipping");
                    return;
                }

                // Create channel once
                if (Build.VERSION.SdkInt >= BuildVersionCodes.O)
                {
                    var channel = new NotificationChannel(
                        ChannelId, ChannelName, NotificationImportance.High)
                    {
                        Description = "Messages and call alerts"
                    };
                    manager.CreateNotificationChannel(channel);
                }

                // ✅ Tap notification to open app
                var launchIntent = context.PackageManager?
                    .GetLaunchIntentForPackage(context.PackageName ?? "");
                var pendingIntent = PendingIntent.GetActivity(
                    context, 0, launchIntent,
                    PendingIntentFlags.UpdateCurrent | PendingIntentFlags.Immutable);

                var builder = new NotificationCompat.Builder(context, ChannelId)
                    .SetSmallIcon(Resource.Drawable.abc_ic_menu_paste_mtrl_am_alpha) // ✅ safe fallback
                    .SetContentTitle(title)
                    .SetContentText(message)
                    .SetContentIntent(pendingIntent)
                    .SetAutoCancel(true)
                    .SetPriority(NotificationCompat.PriorityHigh)
                    .SetDefaults(NotificationCompat.DefaultAll); // ✅ plays default sound + vibration

                manager.Notify(_notifId++, builder.Build());
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"⚠️ Android notification error: {ex.Message}");
            }
        }
    }
}