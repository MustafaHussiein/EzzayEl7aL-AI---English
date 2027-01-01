using Microsoft.Maui.Handlers;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using WinRT.Interop;

namespace EzzayEl7aL.WinUI
{
    public static class WindowChromeFix
    {
        public static void Register()
        {
            WindowHandler.Mapper.AppendToMapping("EzzayTitleBarFix", (handler, view) =>
            {
                var window = handler.PlatformView;

                // 1) Never draw app content underneath the min / max / close buttons.
                window.ExtendsContentIntoTitleBar = false;
                var hwnd = WindowNative.GetWindowHandle(window);
                var appWindow = AppWindow.GetFromWindowId(Win32Interop.GetWindowIdFromWindow(hwnd));
                if (appWindow?.TitleBar != null)
                {
                    var bar = appWindow.TitleBar;
                    bar.ExtendsContentIntoTitleBar = false;

                    // Solid colors only: transparency is ignored in this mode.
                    var black = Microsoft.UI.Colors.Black;
                    var white = Microsoft.UI.Colors.White;
                    var gray = Microsoft.UI.Colors.Gray;

                    bar.BackgroundColor = black;
                    bar.ForegroundColor = white;
                    bar.InactiveBackgroundColor = black;
                    bar.InactiveForegroundColor = gray;
                    bar.ButtonBackgroundColor = black;
                    bar.ButtonForegroundColor = white;
                    bar.ButtonInactiveBackgroundColor = black;
                    bar.ButtonInactiveForegroundColor = gray;
                    bar.ButtonHoverBackgroundColor = Microsoft.UI.Colors.DimGray;
                    bar.ButtonHoverForegroundColor = white;
                }

                // 2) On Arabic / RTL Windows the back button is mirrored to the top-RIGHT, exactly where the
                //    caption buttons live. Keep the window chrome left-to-right so the back button stays on the left.
                if (window.Content is FrameworkElement root)
                    root.FlowDirection = Microsoft.UI.Xaml.FlowDirection.LeftToRight;
            });
        }
    }
}