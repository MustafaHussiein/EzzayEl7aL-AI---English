using CommunityToolkit.Maui;
using EzzayEl7aL.PageModels;
using EzzayEl7aL.Services;
using Microsoft.Extensions.Logging;
using Syncfusion.Maui.Toolkit.Hosting;
using System.Diagnostics;
using SkiaSharp.Views.Maui.Controls.Hosting;

namespace EzzayEl7aL
{
    public static class MauiProgram
    {
        public static MauiApp CreateMauiApp()
        {
            var builder = MauiApp.CreateBuilder();

            builder
                .UseMauiApp<App>()
                // Required by Mapsui (it renders via SkiaSharp) — without this the app
                // crashes on Windows/Mac. Package: SkiaSharp.Views.Maui.Controls.
                .UseSkiaSharp()
                .UseMauiCommunityToolkit()
                .ConfigureSyncfusionToolkit()
                .ConfigureMauiHandlers(handlers =>
                {
#if IOS || MACCATALYST
                    handlers.AddHandler<Microsoft.Maui.Controls.CollectionView, Microsoft.Maui.Controls.Handlers.Items2.CollectionViewHandler2>();
#endif
#if ANDROID
                    handlers.AddHandler<Pages.Controls.CameraPreviewView, Platforms.Android.Handlers.CameraPreviewViewHandler>();
                    handlers.AddHandler<Pages.Controls.ReceivedVideoPreviewView, Platforms.Android.Handlers.ReceivedVideoPreviewHandler>();
#endif
                    Pages.Controls.FloatingAgent.Install();
                })
                .ConfigureFonts(fonts =>
                {
                    fonts.AddFont("OpenSans-Regular.ttf", "OpenSansRegular");
                    fonts.AddFont("OpenSans-Semibold.ttf", "OpenSansSemibold");
                    fonts.AddFont("SegoeUI-Semibold.ttf", "SegoeSemibold");
                    fonts.AddFont("FluentSystemIcons-Regular.ttf", FluentUI.FontFamily);
                });

#if DEBUG
            builder.Logging.AddDebug();
            builder.Services.AddLogging(configure => configure.AddDebug());
#endif

            // ── Core services ────────────────────────────────────────────────
            builder.Services.AddSingleton<AppShell>();
            builder.Services.AddTransient<MessageStorageService>();

            // ── Voice Agent ──────────────────────────────────────────────────

            //builder.Services.AddSingleton<ILocalSpeechToText, SherpaNemoCtcSpeechToText>(); 
            builder.Services.AddSingleton<ILocalSpeechToText, TinyAsrSpeechToText>();
            builder.Services.AddSingleton<ILocalIntentClassifier, OnnxIntentClassifier>();
            builder.Services.AddSingleton<VoiceAgentService>(sp => new VoiceAgentService(
                sp.GetRequiredService<MainPageModel>().Contacts,
                sp.GetRequiredService<ILocalSpeechToText>(),
                sp.GetRequiredService<ILocalIntentClassifier>()));
            builder.Services.AddSingleton<VoiceAgentPageModel>();
            builder.Services.AddSingleton<NetworkDiscoveryService>();
            // ── Platform media services ──────────────────────────────────────
#if ANDROID
            builder.Services.AddSingleton<Models.IAudioCall, Platforms.Android.Services.MediaCallManager.Audio>();
            builder.Services.AddSingleton<Models.IVideoCall, Platforms.Android.Services.MediaCallManager.Video>();
            builder.Services.AddSingleton<Models.IAudioRecord, Platforms.Android.Services.MediaRecordManager.Audio>();
            builder.Services.AddSingleton<Models.IVideoRecord, Platforms.Android.Services.MediaRecordManager.Video>();
            builder.Services.AddSingleton<INotificationService, Platforms.Android.Services.AndroidNotificationService>();
            // Optional Bluetooth GNSS puck — connects only if GnssBluetoothAddress
            // is configured and paired; otherwise LocationBroadcastService falls
            // back to the phone's built-in location automatically.
            builder.Services.AddSingleton<Services.IExternalGnssSource, Platforms.Android.Services.AndroidBluetoothGnssSource>();
#if ANDROID
            builder.Services.AddSingleton<EzzayEl7aL.Platforms.Android.Services.AndroidAudioRecorder>();
#endif

#elif WINDOWS
            builder.Services.AddSingleton<Models.IAudioCall,  Platforms.Windows.Services.MediaCallManager.Audio>();
            builder.Services.AddSingleton<Models.IVideoCall,  Platforms.Windows.Services.MediaCallManager.Video>();
            builder.Services.AddSingleton<Models.IAudioRecord, Platforms.Windows.Services.MediaRecordManager.Audio>();
            builder.Services.AddSingleton<Models.IVideoRecord, Platforms.Windows.Services.MediaRecordManager.Video>();
            builder.Services.AddSingleton<INotificationService, Platforms.Windows.Services.WindowsNotificationService>();
            // Optional USB GNSS dongle — connects only if GnssComPort is
            // configured; otherwise LocationBroadcastService falls back to
            // whatever built-in location Windows can offer automatically.
            builder.Services.AddSingleton<Services.IExternalGnssSource, Platforms.Windows.Services.WindowsSerialGnssSource>();
#endif

            // ── PageModels ───────────────────────────────────────────────────
            builder.Services.AddSingleton<MediaCallManagerPageModel>();
            builder.Services.AddSingleton<MediaRecordManagerPageModel>();
            builder.Services.AddTransient<MediaRecordPlayManagerPageModel>();
            builder.Services.AddTransient<ChatPageModel>();
            builder.Services.AddSingleton<MainPageModel>();

            // ── Pages ────────────────────────────────────────────────────────
            builder.Services.AddTransient<MainPage>();
            builder.Services.AddTransient<Chat>();
            builder.Services.AddTransient<MapMainPage>();

            // ── Build ────────────────────────────────────────────────────────
            var app = builder.Build();

            // ✅ Cache the root service provider for background threads (Voice Agent, etc.)
            Pages.ServiceHelper.Services = app.Services;

            // ── Audio recorders: created AFTER Build() so DI container is ready
            //    Placed OUTSIDE #if blocks to avoid the compiler resolving "App"
            //    as the "EzzayEl7aL.Platforms.Android" namespace instead of the
            //    EzzayEl7aL.App class.
            InitAudioRecorder(app.Services);
#if ANDROID
            app.Services.GetRequiredService<EzzayEl7aL.Platforms.Android.Services.AndroidAudioRecorder>();
#endif
            // ── Audio subsystem prewarm ──────────────────────────────────────
            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(2000);
                    MediaManager.PrewarmAudioSubsystem();
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"⚠️ Audio prewarm error: {ex.Message}");
                }
            });

            return app;
        }

        /// <summary>
        /// Separated into its own method so the #if ANDROID / #elif WINDOWS
        /// directives are in a clean scope with no ambiguous "App" reference.
        /// </summary>
        private static void InitAudioRecorder(IServiceProvider services)
        {
            var callManager = services.GetRequiredService<MediaCallManagerPageModel>();
            var recordManager = services.GetRequiredService<MediaRecordManagerPageModel>();

#if ANDROID
            _ = new Platforms.Android.Services.AndroidAudioRecorder(callManager, recordManager);
#elif WINDOWS
            _ = new Platforms.Windows.Services.WindowsAudioRecorder(callManager, recordManager);
#endif
        }
    }
}