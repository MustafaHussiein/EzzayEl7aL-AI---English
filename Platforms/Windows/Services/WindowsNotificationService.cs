// Platforms/Windows/WindowsNotificationService.cs
using EzzayEl7aL.Services;
using Microsoft.Toolkit.Uwp.Notifications;
using System.Diagnostics;
using Windows.UI.Notifications;

namespace EzzayEl7aL.Platforms.Windows.Services
{

    public class WindowsNotificationService : INotificationService
    {
        private static bool _initialized = false;

        public WindowsNotificationService()
        {
            if (!_initialized)
            {
                try
                {
                    // ✅ Required for unpackaged apps — set App User Model ID
                    ToastNotificationManagerCompat.History.Clear();
                    _initialized = true;
                }
                catch { }
            }
        }

        public void Show(string title, string message)
        {
            try
            {
                // ✅ Method 1: Try modern Toast (works for packaged MSIX apps)
                ShowToast(title, message);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"⚠️ Toast failed ({ex.Message}), trying fallback");
                try
                {
                    // ✅ Method 2: Fallback for unpackaged — tray balloon or MessageBox
                    ShowFallbackNotification(title, message);
                }
                catch (Exception ex2)
                {
                    Debug.WriteLine($"⚠️ Fallback notification also failed: {ex2.Message}");
                }
            }
        }

        private void ShowToast(string title, string message)
        {
            new ToastContentBuilder()
                .AddText(title)
                .AddText(message)
                .SetToastDuration(ToastDuration.Short)
                // ✅ Bring app to foreground when notification is tapped
                .AddArgument("action", "open")
                .Show(toast =>
                {
                    toast.ExpirationTime = DateTimeOffset.Now.AddMinutes(5);
                });
        }
        private void ShowFallbackNotification(string title, string message)
        {
            // ✅ For unpackaged apps: use a system tray notification icon
            MainThread.BeginInvokeOnMainThread(() =>
            {
                try
                {
                    // Use WinForms NotifyIcon as fallback (works without packaging)
                    using var icon = new System.Windows.Forms.NotifyIcon
                    {
                        Icon = System.Drawing.SystemIcons.Information,
                        Visible = true,
                        BalloonTipTitle = title,
                        BalloonTipText = message,
                        BalloonTipIcon = System.Windows.Forms.ToolTipIcon.Info
                    };
                    icon.ShowBalloonTip(3000);

                    // Keep alive long enough to show, then clean up
                    Task.Delay(4000).ContinueWith(_ =>
                    {
                        MainThread.BeginInvokeOnMainThread(() =>
                        {
                            icon.Visible = false;
                        });
                    });
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"⚠️ Tray icon error: {ex.Message}");
                }
            });
        }
    }
}