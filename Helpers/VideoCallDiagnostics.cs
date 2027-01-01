using System.Diagnostics;

namespace EzzayEl7aL.Helpers
{
    public static class VideoCallDiagnostics
    {
        private static readonly object logLock = new object();
        private static List<string> recentLogs = new List<string>();
        private const int MAX_RECENT_LOGS = 50;

        public static void LogWithTimestamp(string message, [System.Runtime.CompilerServices.CallerMemberName] string caller = "")
        {
            lock (logLock)
            {
                var timestamp = DateTime.Now.ToString("HH:mm:ss.fff");
                var logMessage = $"[{timestamp}] [{caller}] {message}";

                Debug.WriteLine(logMessage);

                // Keep recent logs for debugging
                recentLogs.Add(logMessage);
                if (recentLogs.Count > MAX_RECENT_LOGS)
                {
                    recentLogs.RemoveAt(0);
                }
            }
        }

        public static void LogFrameStats(string frameType, int frameSize, string additionalInfo = "")
        {
            LogWithTimestamp($"📊 {frameType} Frame: {frameSize} bytes {additionalInfo}");
        }

        public static void LogNetworkActivity(string activity, string ip, int port, int dataSize = 0)
        {
            var sizeInfo = dataSize > 0 ? $" ({dataSize} bytes)" : "";
            LogWithTimestamp($"🌐 {activity} - {ip}:{port}{sizeInfo}");
        }

        public static void LogCameraActivity(string activity, string details = "")
        {
            LogWithTimestamp($"📷 Camera {activity} {details}");
        }

        public static void LogAudioActivity(string activity, string details = "")
        {
            LogWithTimestamp($"🎵 Audio {activity} {details}");
        }

        public static void LogError(string error, Exception? ex = null)
        {
            var exInfo = ex != null ? $" - Exception: {ex.Message}" : "";
            LogWithTimestamp($"❌ ERROR: {error}{exInfo}");
        }

        public static void LogSuccess(string operation)
        {
            LogWithTimestamp($"✅ SUCCESS: {operation}");
        }

        public static void LogWarning(string warning)
        {
            LogWithTimestamp($"⚠️ WARNING: {warning}");
        }

        public static List<string> GetRecentLogs()
        {
            lock (logLock)
            {
                return new List<string>(recentLogs);
            }
        }

        public static void ClearLogs()
        {
            lock (logLock)
            {
                recentLogs.Clear();
            }
        }
#if WINDOWS
        // Method to check system state
        public static void DiagnoseVideoCallState(EzzayEl7aL.Platforms.Windows.Services.MediaCallManager.Video videoCall, EzzayEl7aL.Platforms.Windows.Services.MediaCallManager.Audio audioCall)
        {
            LogWithTimestamp("🔍 === VIDEO CALL DIAGNOSTICS ===");

            try
            {
                // Check video call state
                if (videoCall != null)
                {
                    LogWithTimestamp($"📹 Video Call Instance: Available");
                    // Add more specific checks based on your Video class properties
                }
                else
                {
                    LogError("Video Call Instance: NULL");
                }

                // Check audio call state
                if (audioCall != null)
                {
                    LogWithTimestamp($"🎵 Audio Call Instance: Available");
                    // Add more specific checks based on your Audio class properties
                }
                else
                {
                    LogError("Audio Call Instance: NULL");
                }

                // Check threading
                var isMainThread = MainThread.IsMainThread;
                LogWithTimestamp($"🧵 Current Thread: {(isMainThread ? "Main Thread" : "Background Thread")}");

                // Check memory
                var memoryInfo = GC.GetTotalMemory(false);
                LogWithTimestamp($"💾 Memory Usage: {memoryInfo / 1024 / 1024} MB");

            }
            catch (Exception ex)
            {
                LogError("Diagnostics failed", ex);
            }

            LogWithTimestamp("🔍 === END DIAGNOSTICS ===");
        }
#elif ANDROID
        public static void DiagnoseVideoCallState(EzzayEl7aL.Platforms.Android.Services.MediaCallManager.Video videoCall, EzzayEl7aL.Platforms.Android.Services.MediaCallManager.Audio audioCall)
        {
            LogWithTimestamp("🔍 === VIDEO CALL DIAGNOSTICS ===");

            try
            {
                // Check video call state
                if (videoCall != null)
                {
                    LogWithTimestamp($"📹 Video Call Instance: Available");
                    // Add more specific checks based on your Video class properties
                }
                else
                {
                    LogError("Video Call Instance: NULL");
                }

                // Check audio call state
                if (audioCall != null)
                {
                    LogWithTimestamp($"🎵 Audio Call Instance: Available");
                    // Add more specific checks based on your Audio class properties
                }
                else
                {
                    LogError("Audio Call Instance: NULL");
                }

                // Check threading
                var isMainThread = MainThread.IsMainThread;
                LogWithTimestamp($"🧵 Current Thread: {(isMainThread ? "Main Thread" : "Background Thread")}");

                // Check memory
                var memoryInfo = GC.GetTotalMemory(false);
                LogWithTimestamp($"💾 Memory Usage: {memoryInfo / 1024 / 1024} MB");

            }
            catch (Exception ex)
            {
                LogError("Diagnostics failed", ex);
            }

            LogWithTimestamp("🔍 === END DIAGNOSTICS ===");
        }
#elif IOS
//public static void DiagnoseVideoCallState(EzzayEl7aL.Platforms.iOS.Services.MediaCallManager.Video videoCall, EzzayEl7aL.Platforms.iOS.Services.MediaCallManager.Audio audioCall)
//        {
//            LogWithTimestamp("🔍 === VIDEO CALL DIAGNOSTICS ===");

//            try
//            {
//                // Check video call state
//                if (videoCall != null)
//                {
//                    LogWithTimestamp($"📹 Video Call Instance: Available");
//                    // Add more specific checks based on your Video class properties
//                }
//                else
//                {
//                    LogError("Video Call Instance: NULL");
//                }

//                // Check audio call state
//                if (audioCall != null)
//                {
//                    LogWithTimestamp($"🎵 Audio Call Instance: Available");
//                    // Add more specific checks based on your Audio class properties
//                }
//                else
//                {
//                    LogError("Audio Call Instance: NULL");
//                }

//                // Check threading
//                var isMainThread = MainThread.IsMainThread;
//                LogWithTimestamp($"🧵 Current Thread: {(isMainThread ? "Main Thread" : "Background Thread")}");

//                // Check memory
//                var memoryInfo = GC.GetTotalMemory(false);
//                LogWithTimestamp($"💾 Memory Usage: {memoryInfo / 1024 / 1024} MB");

//            }
//            catch (Exception ex)
//            {
//                LogError("Diagnostics failed", ex);
//            }

//            LogWithTimestamp("🔍 === END DIAGNOSTICS ===");
//        }
#endif

        // Method to test frame processing pipeline
        public static void TestFrameProcessingPipeline()
        {
            LogWithTimestamp("🧪 === TESTING FRAME PROCESSING ===");

            try
            {
                // Create a dummy frame
                var testFrame = new byte[1024]; // 1KB test frame
                for (int i = 0; i < testFrame.Length; i++)
                {
                    testFrame[i] = (byte)(i % 256);
                }

                LogFrameStats("Test", testFrame.Length, "- Generated");

                // Test ImageSource creation
                var stopwatch = Stopwatch.StartNew();
                var imageSource = ImageSource.FromStream(() => new MemoryStream(testFrame));
                stopwatch.Stop();

                LogWithTimestamp($"⏱️ ImageSource creation took: {stopwatch.ElapsedMilliseconds}ms");

                if (imageSource != null)
                {
                    LogSuccess("ImageSource creation");
                }
                else
                {
                    LogError("ImageSource creation failed");
                }
            }
            catch (Exception ex)
            {
                LogError("Frame processing test failed", ex);
            }

            LogWithTimestamp("🧪 === END FRAME PROCESSING TEST ===");
        }
    }

    // Extension methods for easier logging
    public static class DiagnosticsExtensions
    {
        public static void LogDebug(this object obj, string message)
        {
            VideoCallDiagnostics.LogWithTimestamp($"[{obj.GetType().Name}] {message}");
        }

        public static void LogError(this object obj, string message, Exception? ex = null)
        {
            VideoCallDiagnostics.LogError($"[{obj.GetType().Name}] {message}", ex);
        }

        public static void LogSuccess(this object obj, string message)
        {
            VideoCallDiagnostics.LogSuccess($"[{obj.GetType().Name}] {message}");
        }
    }
}