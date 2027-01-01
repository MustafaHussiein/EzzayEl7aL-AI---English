using Android.App;
using Android.Content;
using Android.OS;
using AndroidX.Core.App;
using static Android.Resource;
using PM = Android.Content.PM;

namespace EzzayEl7aL.Platforms.Android.Services
{
    [Service(
        Enabled = true,
        Exported = false,
        ForegroundServiceType = PM.ForegroundService.TypeDataSync)]
    public class AppForegroundService : Service
    {
        private const string ChannelId = "ezzay_persistent";
        private const int NotificationId = 9999;

        public override IBinder? OnBind(Intent? intent) => null;

        public override StartCommandResult OnStartCommand(
            Intent? intent,
            StartCommandFlags flags,
            int startId)
        {
            CreateNotificationChannel();

            var notification = BuildNotification();

            StartForeground(NotificationId, notification);

            // This method should be safe to call more than once.
            EzzayEl7aL.Services.MediaManager
                .InitializeSingletonServices();

            return StartCommandResult.Sticky;
        }

        public override void OnDestroy()
        {
            EzzayEl7aL.Services.MediaManager
                .StopSingletonServices();

            base.OnDestroy();
        }

        private void CreateNotificationChannel()
        {
            if (Build.VERSION.SdkInt < BuildVersionCodes.O)
                return;

            var channel = new NotificationChannel(
                ChannelId,
                "EzzayEl7aL Running",
                NotificationImportance.Low)
            {
                Description = "Keeps the app's communication service running"
            };

            var manager = (NotificationManager?)
                GetSystemService(Context.NotificationService);

            manager?.CreateNotificationChannel(channel);
        }

        private Notification BuildNotification()
        {
            var launchIntent = PackageManager?
                .GetLaunchIntentForPackage(PackageName ?? "");

            PendingIntent? pendingIntent = null;

            if (launchIntent != null)
            {
                pendingIntent = PendingIntent.GetActivity(
                    this,
                    0,
                    launchIntent,
                    PendingIntentFlags.UpdateCurrent |
                    PendingIntentFlags.Immutable);
            }

            var builder = new NotificationCompat.Builder(
                this,
                ChannelId)
                .SetContentTitle("EzzayEl7aL")
                .SetContentText("Communication service is running")
                .SetSmallIcon(Mipmap.SymDefAppIcon)
                .SetOngoing(true)
                .SetPriority(NotificationCompat.PriorityLow);

            if (pendingIntent != null)
                builder.SetContentIntent(pendingIntent);

            return builder.Build();
        }
    }
}