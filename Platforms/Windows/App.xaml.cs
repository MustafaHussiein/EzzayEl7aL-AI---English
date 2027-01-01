using Microsoft.UI.Xaml;

// To learn more about WinUI, the WinUI project structure,
// and more about our project templates, see: http://aka.ms/winui-project-info.

namespace EzzayEl7aL.WinUI
{
    /// <summary>
    /// Provides application-specific behavior to supplement the default Application class.
    /// </summary>
    public partial class App : MauiWinUIApplication
    {
        /// <summary>
        /// Initializes the singleton application object.  This is the first line of authored code
        /// executed, and as such is the logical equivalent of main() or WinMain().
        /// </summary>
        public App()
        {
            this.InitializeComponent();

            // WinUI-specific unhandled exceptions
            this.UnhandledException += (s, e) =>
            {
                System.Diagnostics.Debug.WriteLine($"💥 WinUI exception: {e.Exception}");
                e.Handled = true; // prevents crash (optional while debugging)
            };

            // .NET AppDomain unhandled exceptions
            AppDomain.CurrentDomain.FirstChanceException += (s, e) =>
            {
                if (e.Exception is ArgumentOutOfRangeException aoore &&
                    aoore.ParamName == "width")
                {
                    System.Diagnostics.Debug.WriteLine($"🚨 Negative width detected: {aoore}");
                }
            };


            // TaskScheduler exceptions
            TaskScheduler.UnobservedTaskException += (s, e) =>
            {
                System.Diagnostics.Debug.WriteLine($"💥 Task exception: {e.Exception}");
                e.SetObserved();
            };
        }
        protected override MauiApp CreateMauiApp() => MauiProgram.CreateMauiApp();
    }

}
