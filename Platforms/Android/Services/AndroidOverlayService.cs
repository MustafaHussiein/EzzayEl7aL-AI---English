//using Android.Content;
//using Android.Provider;
//using Microsoft.Maui.ApplicationModel;

//namespace EzzayEl7aL.Platforms.Android.Services
//{
//    public static class AndroidOverlayService
//    {
//        /// <summary>
//        /// Checks if the app has permission to draw over other apps.
//        /// If not, opens the specific Android settings page for the user to grant it.
//        /// </summary>
//        public static void CheckAndRequestOverlayPermission()
//        {
//            var context = global::Android.App.Application.Context;

//            // Check if permission is already granted
//            if (!Settings.CanDrawOverlays(context))
//            {
//                // Create intent to open the "Display over other apps" settings for this specific app
//                var intent = new Intent(
//                    Settings.ActionManageOverlayPermission,
//                    global::Android.Net.Uri.Parse("package:" + AppInfo.PackageName));

//                intent.AddFlags(ActivityFlags.NewTask);
//                context.StartActivity(intent);
//            }
//        }

//        /// <summary>
//        /// Forces the MAUI application to the front of the screen, even if the user is in another app.
//        /// (Requires the Overlay permission to be granted on Android 10+).
//        /// </summary>
//        public static void BringAppToForeground()
//        {
//            var context = global::Android.App.Application.Context;

//            if (Settings.CanDrawOverlays(context))
//            {
//                // Start the MainActivity and bring it to the front
//                var intent = new Intent(context, typeof(MainActivity));
//                intent.AddFlags(ActivityFlags.NewTask | ActivityFlags.ReorderToFront | ActivityFlags.SingleTop);
//                context.StartActivity(intent);
//            }
//        }
//    }
//}