using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using EzzayEl7aL.Models;

namespace EzzayEl7aL.Services
{
    public enum MessageDeliveryStatus
    {
        Sending,
        Sent,
        Delivered,
        Failed
    }
    public class MessageStorageService
    {
        private readonly string _appDataPath;
        private readonly string _messagesPath;
        private readonly string _recordingsPath;
        private readonly JsonSerializerOptions _jsonOptions;

        public MessageStorageService()
        {
            _appDataPath = Path.Combine(FileSystem.AppDataDirectory, "EzzayEl7aL");
            _messagesPath = Path.Combine(_appDataPath, "Messages");
            _recordingsPath = Path.Combine(_appDataPath, "Recordings");

            // Ensure directories exist
            Directory.CreateDirectory(_messagesPath);
            Directory.CreateDirectory(_recordingsPath);

            // JSON serialization options
            _jsonOptions = new JsonSerializerOptions
            {
                WriteIndented = true,
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase
            };

            System.Diagnostics.Debug.WriteLine($"MessageStorageService initialized at: {_appDataPath}");
        }

        #region Message Storage

        // In MessageStorageService.cs

        #region Message Storage

        /// <summary>
        /// Save a message for a specific contact using their ID
        /// </summary>
        public async Task<bool> SaveMessageAsync(string? contactId, Message message)
        {
            try
            {
                if(contactId == null) contactId = MediaManager.Contacts.FirstOrDefault(c => c.IPAddress == message.FromIP).Id.ToString();
                // Change parameter from contactIP to contactId
                var contactFile = GetContactMessageFile(contactId);
                var messages = await LoadMessagesFromFileAsync(contactFile);

                var existingMessage = messages.FirstOrDefault(m => m.MessageId == message.MessageId);
                if (existingMessage != null)
                {
                    existingMessage.DeliveryStatus = message.DeliveryStatus;
                    existingMessage.DeliveryStatusText = message.DeliveryStatusText;
                }
                else
                {
                    messages.Add(message);
                }

                messages = messages.OrderBy(m => m.Timestamp).ToList();
                await SaveMessagesToFileAsync(contactFile, messages);

                System.Diagnostics.Debug.WriteLine($"✅ Message saved for ID {contactId}: {message.Type}");
                return true;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"❌ Error saving message for {contactId}: {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// Load all messages for a specific contact using their ID
        /// </summary>
        public async Task<List<Message>> LoadMessagesAsync(string contactId)
        {
            try
            {
                var contactFile = GetContactMessageFile(contactId);
                var messages = await LoadMessagesFromFileAsync(contactFile);
                return messages;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"❌ Error loading messages for {contactId}: {ex.Message}");
                return new List<Message>();
            }
        }

        // Helper to generate the filename based on ID
        private string GetContactMessageFile(string contactId)
        {
            // Sanitize the ID to ensure it's a valid filename
            string safeId = SanitizeFileName(contactId);
            return Path.Combine(_messagesPath, $"messages_{safeId}.json");
        }

        #endregion

        /// <summary>
        /// Get unread message count for a contact
        /// </summary>
        public async Task<int> GetUnreadMessageCountAsync(string contactIP, DateTime lastReadTime)
        {
            try
            {
                var messages = await LoadMessagesAsync(contactIP);
                return messages.Count(m => !m.IsFromSender && m.Timestamp > lastReadTime);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"❌ Error getting unread count for {contactIP}: {ex.Message}");
                return 0;
            }
        }

        #endregion

        #region Recording Storage

        /// <summary>
        /// Save recording data to file
        /// </summary>
        public async Task<string> SaveRecordingAsync(byte[] recordingData, int recordingId, string recordingType, string senderIP = null)
        {
            try
            {
                var fileName = $"recording_{recordingId}_{DateTime.Now:yyyyMMdd_HHmmss}_{recordingType}.dat";
                var filePath = Path.Combine(_recordingsPath, fileName);

                await File.WriteAllBytesAsync(filePath, recordingData);

                System.Diagnostics.Debug.WriteLine($"✅ Recording saved: {fileName} ({recordingData.Length} bytes)");
                return fileName;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"❌ Error saving recording: {ex.Message}");
                return null;
            }
        }

        /// <summary>
        /// Save recording frames and audio data
        /// </summary>
        /// <summary>
        /// Save recording data (video frames and audio bytes)
        /// </summary>
        public async Task<string> SaveRecordingDataAsync(List<byte[]>? videoFrames, List<byte> audioBytes, string recordingId, string recordingType)
        {
            try
            {
                var recordingData = new RecordingDataContainer
                {
                    RecordingId = recordingId,
                    RecordingType = recordingType,
                    VideoFrames = videoFrames ?? new List<byte[]>(),
                    AudioData = audioBytes?.ToArray() ?? new byte[0],
                    CreatedAt = DateTime.Now,
                    HasVideo = videoFrames?.Count > 0,
                    HasAudio = audioBytes?.Count > 0
                };

                string sanitizedId = SanitizeFileName(recordingId);
                var fileName = $"recording_{sanitizedId}_{DateTime.Now:yyyyMMdd_HHmmss}_{recordingType}.json";
                var filePath = Path.Combine(_recordingsPath, fileName);
                var json = JsonSerializer.Serialize(recordingData, _jsonOptions);
                await File.WriteAllTextAsync(filePath, json);
                return fileName;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"❌ Error saving recording data: {ex.Message}");
                return null;
            }
        }

        private string SanitizeFileName(string fileName)
        {
            // Remove or replace invalid characters
            char[] invalidChars = Path.GetInvalidFileNameChars();
            foreach (char c in invalidChars)
            {
                fileName = fileName.Replace(c, '_');
            }

            // Also replace additional problematic characters
            fileName = fileName.Replace(' ', '_')
                             .Replace(':', '-')
                             .Replace('/', '-')
                             .Replace('\\', '-');

            return fileName;
        }

        /// <summary>
        /// Load recording data and return as tuple for playback
        /// </summary>
        public async Task<(List<byte[]> videoFrames, List<byte> audioBytes)> LoadRecordingDataAsync(string fileName)
        {
            try
            {
                var filePath = Path.Combine(_recordingsPath, fileName);
                if (File.Exists(filePath) && fileName.EndsWith(".json"))
                {
                    var json = await File.ReadAllTextAsync(filePath);
                    var recordingData = JsonSerializer.Deserialize<RecordingDataContainer>(json, _jsonOptions);

                    if (recordingData != null)
                    {
                        var videoFrames = recordingData.VideoFrames ?? new List<byte[]>();
                        var audioBytes = recordingData.AudioData?.ToList() ?? new List<byte>();

                        System.Diagnostics.Debug.WriteLine($"📖 Recording data loaded: {fileName} - Video frames: {videoFrames.Count}, Audio bytes: {audioBytes.Count}");
                        return (videoFrames, audioBytes);
                    }
                }

                System.Diagnostics.Debug.WriteLine($"⚠️ Recording data file not found or invalid: {fileName}");
                return (new List<byte[]>(), new List<byte>());
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"❌ Error loading recording data: {ex.Message}");
                return (new List<byte[]>(), new List<byte>());
            }
        }

        /// <summary>
        /// Load recording data container (for metadata)
        /// </summary>
        public async Task<RecordingDataContainer?> LoadRecordingDataContainerAsync(string fileName)
        {
            try
            {
                var filePath = Path.Combine(_recordingsPath, fileName);
                if (File.Exists(filePath) && fileName.EndsWith(".json"))
                {
                    var json = await File.ReadAllTextAsync(filePath);
                    var recordingData = JsonSerializer.Deserialize<RecordingDataContainer>(json, _jsonOptions);
                    System.Diagnostics.Debug.WriteLine($"📖 Recording container loaded: {fileName}");
                    return recordingData;
                }

                System.Diagnostics.Debug.WriteLine($"⚠️ Recording data file not found: {fileName}");
                return null;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"❌ Error loading recording container: {ex.Message}");
                return null;
            }
        }
        // Add to MessageStorageService class for debugging
        public bool VerifyRecordingFileExists(string fileName)
        {
            try
            {
                var filePath = Path.Combine(FileSystem.AppDataDirectory, "recordings", fileName);
                bool exists = File.Exists(filePath);
                var fileSize = exists ? new FileInfo(filePath).Length : 0;

                System.Diagnostics.Debug.WriteLine($"File check: {fileName} - Exists: {exists}, Size: {fileSize} bytes");
                return exists;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error checking file: {ex.Message}");
                return false;
            }
        }

        public List<string> ListAllRecordingFiles()
        {
            try
            {
                var recordingsDir = Path.Combine(FileSystem.AppDataDirectory, "recordings");
                if (!Directory.Exists(recordingsDir))
                    return new List<string>();

                var files = Directory.GetFiles(recordingsDir).ToList();
                System.Diagnostics.Debug.WriteLine($"Found {files.Count} recording files:");
                foreach (var file in files)
                {
                    System.Diagnostics.Debug.WriteLine($"- {Path.GetFileName(file)} ({new FileInfo(file).Length} bytes)");
                }
                return files.Select(Path.GetFileName).ToList();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error listing files: {ex.Message}");
                return new List<string>();
            }
        }
        #endregion

        #region Utility Methods

        /// <summary>
        /// Get all contacts with message history
        /// </summary>
        public async Task<List<string>> GetContactsWithMessagesAsync()
        {
            try
            {
                var contacts = new List<string>();
                var messageFiles = Directory.GetFiles(_messagesPath, "*.json");
                await Task.Run(() => {
                    

                    foreach (var file in messageFiles)
                    {
                        var fileName = Path.GetFileNameWithoutExtension(file);
                        var contactIP = fileName.Replace("_", ".");
                        contacts.Add(contactIP);
                    }
                });
                return contacts;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"❌ Error getting contacts: {ex.Message}");
                return new List<string>();
            }
        }

        /// <summary>
        /// Clear all messages for a contact
        /// </summary>
        public async Task<bool> ClearContactMessagesAsync(string contactId)
        {
            try
            {
                await Task.Run(() =>
                {
                    var contactFile = GetContactMessageFile(contactId);
                    if (File.Exists(contactFile))
                    {
                        File.Delete(contactFile);
                        System.Diagnostics.Debug.WriteLine($"🗑️ Cleared messages for {contactId}");
                    }
                });
                return true;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"❌ Error clearing messages for {contactId}: {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// Delete old recordings (optional cleanup)
        /// </summary>
        public async Task CleanupOldRecordingsAsync(int daysOld = 30)
        {
            try
            {
                await Task.Run(() =>
                {
                    var cutoffDate = DateTime.Now.AddDays(-daysOld);
                    var recordingFiles = Directory.GetFiles(_recordingsPath);
                    int deletedCount = 0;

                    foreach (var file in recordingFiles)
                    {
                        var fileInfo = new FileInfo(file);
                        if (fileInfo.CreationTime < cutoffDate)
                        {
                            File.Delete(file);
                            deletedCount++;
                        }
                    }

                    System.Diagnostics.Debug.WriteLine($"🧹 Cleaned up {deletedCount} old recording files");
                });
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"❌ Error cleaning up recordings: {ex.Message}");
            }
        }

        #endregion

        #region Private Helper Methods
        private async Task<List<Message>> LoadMessagesFromFileAsync(string filePath)
        {
            try
            {
                if (File.Exists(filePath))
                {
                    var json = await File.ReadAllTextAsync(filePath);
                    if (!string.IsNullOrEmpty(json))
                    {
                        return JsonSerializer.Deserialize<List<Message>>(json, _jsonOptions) ?? new List<Message>();
                    }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"❌ Error loading messages from file {filePath}: {ex.Message}");
            }

            return new List<Message>();
        }

        private async Task SaveMessagesToFileAsync(string filePath, List<Message> messages)
        {
            try
            {
                var json = JsonSerializer.Serialize(messages, _jsonOptions);
                await File.WriteAllTextAsync(filePath, json);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"❌ Error saving messages to file {filePath}: {ex.Message}");
                throw;
            }
        }
        public async Task<bool> SaveMessagesListAsync(string contactId, List<Message> messages)
        {
            try
            {
                var contactFile = GetContactMessageFile(contactId);
                messages = messages.OrderBy(m => m.Timestamp).ToList();
                await SaveMessagesToFileAsync(contactFile, messages);

                System.Diagnostics.Debug.WriteLine($"✅ Messages list saved for {contactId}: {messages.Count} messages");
                return true;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"❌ Error saving messages list for {contactId}: {ex.Message}");
                return false;
            }
        }
        public async Task<bool> DeleteRecordingFileAsync(string fileName)
        {
            var res = false;
            await Task.Run(() =>
            {
                try
                {
                    if (string.IsNullOrEmpty(fileName))
                        res =  false;

                    var filePath = Path.Combine(_recordingsPath, fileName);
                    if (File.Exists(filePath))
                    {
                        File.Delete(filePath);
                        System.Diagnostics.Debug.WriteLine($"🗑️ Recording file deleted: {fileName}");
                        res = true;
                    }
                    res = false;
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"❌ Error deleting recording file: {ex.Message}");
                    res = false;
                }
            });
            return res;
        }

        #endregion
    }

    /// <summary>
    /// Container for storing recording data with video frames and audio
    /// </summary>
    public class RecordingDataContainer
    {
        public string RecordingId { get; set; }
        public string RecordingType { get; set; }
        public List<byte[]> VideoFrames { get; set; } = new();
        public byte[] AudioData { get; set; } = new byte[0];
        public DateTime CreatedAt { get; set; }
        public bool HasVideo { get; set; }
        public bool HasAudio { get; set; }
        public int VideoFrameCount => VideoFrames?.Count ?? 0;
        public int AudioDataSize => AudioData?.Length ?? 0;
    }
}