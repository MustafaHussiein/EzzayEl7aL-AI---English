using EzzayEl7aL.Models;
//using GroovyCodecs.G729;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Application = Microsoft.Maui.Controls.Application;
using Message = EzzayEl7aL.Models.Message;

namespace EzzayEl7aL.Services
{
    public class TcpServer
    {
        #region Properties
        private TcpListener? tcpListener;
        private readonly object serverLock = new object();
        
        // Connection management
        private readonly ConcurrentDictionary<string, TcpClient> connectedClients = new();
        private readonly ConcurrentDictionary<string, NetworkStream> clientStreams = new();

        // Recording data buffers
        public List<byte[]> RV = new(); // Video frames
        public List<byte> RA = new();   // Audio data

        // File reception buffers
        private Dictionary<string, Dictionary<int, byte[]>> receivedFilePackets = new();
        private Dictionary<string, int> expectedFilePackets = new();
        private Dictionary<string, string> incomingFileNames = new();
        private Dictionary<string, int> incomingFileSizes = new();

        private int port;
        private bool isRunning;
        public ContactManagerPageModel? contact;

        // Completion flags
        public bool videoComplete = false;
        public bool audioComplete = false;
        public bool sendingComplete = false;

        // Events
        public event Action<Message> OnMessageReceived;
        public event Action<Message> OnFileReceived;
        public event Action<Message> OnVideoComplete;
        public event Action<Message> OnAudioComplete;
        public event Action<byte[], IPEndPoint> OnCallRequestReceived;
        public event Action EndReceivedCall;
        public event Action<string, string> OnShowNotification;

        // Encryption keys
        #endregion

        public TcpServer(int port)
        {
            this.port = port;
            InitializeTcpServer();
        }

        private void InitializeTcpServer()
        {
            try
            {
                lock (serverLock)
                {
                    if (tcpListener != null)
                    {
                        try { tcpListener.Stop(); } catch { }
                    }

                    tcpListener = new TcpListener(IPAddress.Any, port);
                    tcpListener.Start();

                    System.Diagnostics.Debug.WriteLine($"✅ TCP Server initialized on port {port}");
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"❌ Failed to initialize TCP server: {ex.Message}");
                throw;
            }
        }

        public void Start()
        {
            lock (serverLock)
            {
                if (isRunning)
                {
                    System.Diagnostics.Debug.WriteLine("⚠️ TCP server is already running");
                    return;
                }

                if (tcpListener == null)
                {
                    InitializeTcpServer();
                }

                isRunning = true;
                _ = Task.Run(RunServer);

                System.Diagnostics.Debug.WriteLine("✅ TCP server started");
            }
        }

        private void RunServer()
        {
            System.Diagnostics.Debug.WriteLine("🚀 TCP Server started");

            while (isRunning)
            {
                try
                {
                    TcpListener currentListener;
                    lock (serverLock)
                    {
                        currentListener = tcpListener;
                        if (currentListener == null)
                        {
                            System.Diagnostics.Debug.WriteLine("⚠️ TCP listener is null, breaking loop");
                            break;
                        }
                    }

                    var tcpClient = currentListener.AcceptTcpClient();
                    var clientEndPoint = (IPEndPoint)tcpClient.Client.RemoteEndPoint;
                    var clientKey = clientEndPoint.Address.ToString();

                    connectedClients[clientKey] = tcpClient;
                    clientStreams[clientKey] = tcpClient.GetStream();

                    System.Diagnostics.Debug.WriteLine($"📱 TCP client connected: {clientKey}");

                    // Handle this client in a separate thread
                    _ = Task.Run(() => HandleClient(tcpClient, clientEndPoint));
                }
                catch (SocketException) when (!isRunning)
                {
                    System.Diagnostics.Debug.WriteLine("🛑 TCP server interrupted (normal shutdown)");
                    break;
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"❌ TCP Server Error: {ex.Message}");
                }
            }

            System.Diagnostics.Debug.WriteLine("🛑 TCP Server ended");
        }

        private async Task HandleClient(TcpClient client, IPEndPoint remoteEP)
        {
            var stream = client.GetStream();

            try
            {
                while (client.Connected && isRunning)
                {
                    byte[] typeBuffer = new byte[1];
                    int bytesRead = await stream.ReadAsync(typeBuffer, 0, 1);

                    if (bytesRead != 1) break;

                    byte messageType = typeBuffer[0];

                    // Call / completion signals must carry proof of the sender
                    if ((messageType is >= 0x05 and <= 0x0A or 0x11 or 0x98 or 0x99)
                        && !await ReadSignalAsync(stream, remoteEP, messageType))
                        break;

                    switch (messageType)
                    {
                        case 0x01: // Video frame (Recording)
                            await HandleVideoFrame(stream, remoteEP);
                            break;
                        case 0x02: // Audio chunk (Recording)
                            await HandleAudioChunk(stream, remoteEP);
                            break;
                        case 0x03: // Text message
                            await HandleTextMessage(stream, remoteEP);
                            break;
                        case 0x04: // File transfer
                            await HandleFileTransfer(stream, remoteEP);
                            break;
                        case 0x05: // File transfer
                            OnCallRequestReceived?.Invoke(typeBuffer, remoteEP);
                            break;
                        case 0x06: // File transfer
                            OnCallRequestReceived?.Invoke(typeBuffer, remoteEP);
                            break;
                        case 0x07: // Call accepted (audio)
                            System.Diagnostics.Debug.WriteLine($"📨 TCP: Received 0x07 (audio accept) from {remoteEP.Address}");
                            OnCallRequestReceived?.Invoke(typeBuffer, remoteEP);
                            break;
                        case 0x08: // Call accepted (video)
                            System.Diagnostics.Debug.WriteLine($"📨 TCP: Received 0x08 (video accept) from {remoteEP.Address}");
                            OnCallRequestReceived?.Invoke(typeBuffer, remoteEP);
                            break;
                        case 0x09: // Call rejected
                            System.Diagnostics.Debug.WriteLine($"📨 TCP: Received 0x09 (reject) from {remoteEP.Address}");
                            OnCallRequestReceived?.Invoke(typeBuffer, remoteEP);
                            break;
                        case 0x0A: // Caller cancelled before we answered
                            System.Diagnostics.Debug.WriteLine($"📨 TCP: Received 0x0A (cancel) from {remoteEP.Address}");
                            OnCallRequestReceived?.Invoke(typeBuffer, remoteEP);
                            break;
                        case 0x11: // Call ended
                            EndReceivedCall?.Invoke();
                            break;
                        case 0x99: // Video complete
                            HandleVideoComplete(remoteEP);
                            break;
                        case 0x98: // Audio complete
                            HandleAudioComplete(remoteEP);
                            break;
                        default:
                            System.Diagnostics.Debug.WriteLine($"Unknown message type: {messageType:X2}");
                            break;
                    }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"TCP client handling error: {ex.Message}");
            }
            finally
            {
                CleanupClient(remoteEP.Address.ToString());
            }
        }

        private static async Task WriteSignalAsync(NetworkStream stream, string ip, byte signal)
        {
            var body = SecureChannel.Seal(ip, new[] { signal }, SecureChannel.Tcp);
            var packet = new byte[1 + body.Length];          // fixed size: type + sealed type
            packet[0] = signal;
            body.CopyTo(packet, 1);
            await stream.WriteAsync(packet, 0, packet.Length);
        }

        private static async Task<bool> ReadSignalAsync(NetworkStream stream, IPEndPoint from, byte signal)
        {
            var body = new byte[1 + SecureChannel.Overhead];
            await stream.ReadExactlyAsync(body);
            var opened = SecureChannel.Open(from.Address.ToString(), body);
            return opened[0] == signal;
        }

        #region Recording Handlers
        private async Task HandleVideoFrame(NetworkStream stream, IPEndPoint remoteEP)
        {
            try
            {
                byte[] lengthBuffer = new byte[4];
                int bytesRead = await stream.ReadAsync(lengthBuffer, 0, 4);
                if (bytesRead != 4) return;

                int frameLength = BitConverter.ToInt32(lengthBuffer, 0);
                if (frameLength <= 0 || frameLength > 5_000_000) return;

                byte[] frameData = new byte[frameLength];
                int totalRead = 0;
                while (totalRead < frameLength)
                {
                    int read = await stream.ReadAsync(frameData, totalRead, frameLength - totalRead);
                    if (read == 0) return;
                    totalRead += read;
                }

                var decrypted = SecureChannel.Open(remoteEP.Address.ToString(), frameData);
                RV.Add(decrypted);

                System.Diagnostics.Debug.WriteLine($"📹 Received video frame {RV.Count} ({decrypted.Length} bytes)");
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"❌ Error handling video frame: {ex.Message}");
            }
        }

        private async Task HandleAudioChunk(NetworkStream stream, IPEndPoint remoteEP)
        {
            try
            {
                byte[] lengthBuffer = new byte[4];
                int bytesRead = await stream.ReadAsync(lengthBuffer, 0, 4);
                if (bytesRead != 4) return;

                int chunkLength = BitConverter.ToInt32(lengthBuffer, 0);
                if (chunkLength <= 0 || chunkLength > 1_000_000) return;

                byte[] chunkData = new byte[chunkLength];
                int totalRead = 0;
                while (totalRead < chunkLength)
                {
                    int read = await stream.ReadAsync(chunkData, totalRead, chunkLength - totalRead);
                    if (read == 0) return;
                    totalRead += read;
                }
                
                var decrypted = SecureChannel.Open(remoteEP.Address.ToString(), chunkData);
                RA.AddRange(decrypted);

                System.Diagnostics.Debug.WriteLine($"🎤 Received audio chunk ({decrypted.Length} bytes, total: {RA.Count})");
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"❌ Error handling audio chunk: {ex.Message}");
            }
        }

        private void HandleVideoComplete(IPEndPoint remoteEP)
        {
            videoComplete = true;
            contact = new ContactManagerPageModel();
            contact.IPAddress = remoteEP.Address.ToString();

            var recordingMessage = new Message
            {
                Type = MessageType.Recording,
                Text = "📎 Recording received",
                FromIP = remoteEP.Address.ToString(),
                IsFromSender = false,
                Timestamp = DateTime.Now,
                RecordingId = DateTime.Now.ToString("yyyyMMdd_HHmmss"),
                HasVideo = true,
                HasAudio = true,
                Duration = TimeSpan.Zero,
                DeliveryStatus = MessageDeliveryStatus.Delivered
            };

            recordingMessage.PlayCommand = new Microsoft.Maui.Controls.Command(() =>
            {
                System.Diagnostics.Debug.WriteLine($"🎬 Play recording #{recordingMessage.RecordingId}");
            });

            System.Diagnostics.Debug.WriteLine($"📹 Video recording completed ({RV.Count} frames)");
            OnVideoComplete?.Invoke(recordingMessage);
        }

        private void HandleAudioComplete(IPEndPoint remoteEP)
        {
            audioComplete = true;
            contact = new ContactManagerPageModel();
            contact.IPAddress = remoteEP.Address.ToString();

            var recordingMessage = new Message
            {
                Type = MessageType.Recording,
                Text = "📎 Recording received",
                FromIP = remoteEP.Address.ToString(),
                IsFromSender = false,
                Timestamp = DateTime.Now,
                RecordingId = DateTime.Now.ToString("yyyyMMdd_HHmmss"),
                HasVideo = true,
                HasAudio = true,
                Duration = TimeSpan.Zero,
                DeliveryStatus = MessageDeliveryStatus.Delivered
            };

            recordingMessage.PlayCommand = new Microsoft.Maui.Controls.Command(() =>
            {
                System.Diagnostics.Debug.WriteLine($"🎬 Play recording #{recordingMessage.RecordingId}");
            });

            System.Diagnostics.Debug.WriteLine($"🎤 Audio recording completed ({RA.Count} bytes)");
            OnAudioComplete?.Invoke(recordingMessage);
        }
        #endregion

        #region Text Message Handlers
        private async Task HandleTextMessage(NetworkStream stream, IPEndPoint remoteEP)
        {
            try
            {
                byte[] lengthBuffer = new byte[4];
                int bytesRead = await stream.ReadAsync(lengthBuffer, 0, 4);
                if (bytesRead != 4) return;

                int messageLength = BitConverter.ToInt32(lengthBuffer, 0);
                if (messageLength <= 0 || messageLength > 100_000) return;

                byte[] messageData = new byte[messageLength];
                int totalRead = 0;
                while (totalRead < messageLength)
                {
                    int read = await stream.ReadAsync(messageData, totalRead, messageLength - totalRead);
                    if (read == 0) return;
                    totalRead += read;
                }

                string decryptedMessage = Encoding.UTF8.GetString(SecureChannel.Open(remoteEP.Address.ToString(), messageData));

                if (decryptedMessage.StartsWith("TEXT:"))
                {
                    string messageContent = decryptedMessage.Substring(5);

                    var message = new Message
                    {
                        Type = MessageType.Text,
                        Text = messageContent,
                        FromIP = remoteEP.Address.ToString(),
                        IsFromSender = false,
                        Timestamp = DateTime.Now,
                        DeliveryStatus = MessageDeliveryStatus.Delivered
                    };

                    OnMessageReceived?.Invoke(message);
                    OnShowNotification?.Invoke("New Message", $"Message from {remoteEP.Address}: {messageContent}");

                    System.Diagnostics.Debug.WriteLine($"📨 Text message received from {remoteEP.Address}");
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"❌ Error handling text message: {ex.Message}");
            }
        }

        public async Task<bool> SendTextMessageAsync(string message, string targetIP)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(message))
                    return false;

                if (!await EstablishConnection(targetIP))
                    return false;

                var stream = clientStreams[targetIP];

                string messagePacket = "TEXT:" + message;
                byte[] encryptedMessage = SecureChannel.Seal(targetIP, Encoding.UTF8.GetBytes(messagePacket), SecureChannel.Tcp);

                // Send message type
                await stream.WriteAsync(new byte[] { 0x03 }, 0, 1);

                // Send message length
                byte[] lengthBytes = BitConverter.GetBytes(encryptedMessage.Length);
                await stream.WriteAsync(lengthBytes, 0, 4);

                // Send message data
                await stream.WriteAsync(encryptedMessage, 0, encryptedMessage.Length);
                await stream.FlushAsync();

                System.Diagnostics.Debug.WriteLine($"✅ Text message sent to {targetIP}");
                return true;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"❌ Error sending text message: {ex.Message}");
                return false;
            }
        }
        #endregion

        #region File Transfer Handlers
        private async Task HandleFileTransfer(NetworkStream stream, IPEndPoint remoteEP)
        {
            try
            {
                string clientKey = remoteEP.Address.ToString();

                // Read metadata length
                byte[] metaLengthBuffer = new byte[4];
                int bytesRead = await stream.ReadAsync(metaLengthBuffer, 0, 4);
                if (bytesRead != 4) return;

                int metaLength = BitConverter.ToInt32(metaLengthBuffer, 0);
                if (metaLength <= 0 || metaLength > 10_000) return;

                // Read metadata
                byte[] metaData = new byte[metaLength];
                int totalRead = 0;
                while (totalRead < metaLength)
                {
                    int read = await stream.ReadAsync(metaData, totalRead, metaLength - totalRead);
                    if (read == 0) return;
                    totalRead += read;
                }

                string metadata = Encoding.UTF8.GetString(SecureChannel.Open(remoteEP.Address.ToString(), metaData));
                if (!metadata.StartsWith("FILE:")) return;

                var parts = metadata.Substring(5).Split('|');
                if (parts.Length < 2) return;

                string fileName = parts[0];
                if (!int.TryParse(parts[1], out int fileSize)) return;

                incomingFileNames[clientKey] = fileName;
                incomingFileSizes[clientKey] = fileSize;

                System.Diagnostics.Debug.WriteLine($"📁 File metadata: {fileName} ({fileSize} bytes)");

                // Read file data length
                byte[] fileLengthBuffer = new byte[4];
                bytesRead = await stream.ReadAsync(fileLengthBuffer, 0, 4);
                if (bytesRead != 4) return;

                int fileDataLength = BitConverter.ToInt32(fileLengthBuffer, 0);
                if (fileSize < 0 || fileDataLength != (long)fileSize + SecureChannel.Overhead) return;

                // Read file data
                byte[] fileData = new byte[fileDataLength];
                totalRead = 0;
                while (totalRead < fileDataLength)
                {
                    int read = await stream.ReadAsync(fileData, totalRead, fileDataLength - totalRead);
                    if (read == 0) return;
                    totalRead += read;
                }

                fileData = SecureChannel.Open(remoteEP.Address.ToString(), fileData);

                // Save file
                var localFilesDir = Path.Combine(FileSystem.AppDataDirectory, "ReceivedFiles");
                Directory.CreateDirectory(localFilesDir);

                var timestamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
                var extension = Path.GetExtension(fileName);
                var nameWithoutExt = Path.GetFileNameWithoutExtension(fileName);
                var localFileName = $"{nameWithoutExt}_{timestamp}{extension}";
                var localFilePath = Path.Combine(localFilesDir, localFileName);

                File.WriteAllBytes(localFilePath, fileData);

                var fileMessage = new Message
                {
                    Type = MessageType.File,
                    FromIP = remoteEP.Address.ToString(),
                    IsFromSender = false,
                    Timestamp = DateTime.Now,
                    FileName = fileName,
                    FileSize = fileSize,
                    FileExtension = extension,
                    FilePath = localFilePath,
                    RecordingFileName = localFilePath,
                    Text = $"File: {fileName}",
                    DeliveryStatus = MessageDeliveryStatus.Delivered
                };

                OnFileReceived?.Invoke(fileMessage);
                System.Diagnostics.Debug.WriteLine($"✅ File received: {fileName} ({fileSize} bytes)");

                // Cleanup
                incomingFileNames.Remove(clientKey);
                incomingFileSizes.Remove(clientKey);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"❌ Error handling file transfer: {ex.Message}");
            }
        }

        public async Task<bool> SendFileAsync(string fileName, byte[] fileData, string targetIP)
        {
            try
            {
                if (fileData == null || fileData.Length == 0)
                    return false;

                if (!await EstablishConnection(targetIP))
                    return false;

                var stream = clientStreams[targetIP];

                // Send file type marker
                await stream.WriteAsync(new byte[] { 0x04 }, 0, 1);

                // Send metadata
                string metadata = $"FILE:{fileName}|{fileData.Length}|";
                byte[] encryptedMetadata = SecureChannel.Seal(targetIP, Encoding.UTF8.GetBytes(metadata), SecureChannel.Tcp);

                byte[] metaLengthBytes = BitConverter.GetBytes(encryptedMetadata.Length);
                await stream.WriteAsync(metaLengthBytes, 0, 4);
                await stream.WriteAsync(encryptedMetadata, 0, encryptedMetadata.Length);
                await stream.FlushAsync();

                // Send file data
                byte[] sealedFile = SecureChannel.Seal(targetIP, fileData, SecureChannel.Tcp);
                byte[] fileLengthBytes = BitConverter.GetBytes(sealedFile.Length);
                await stream.WriteAsync(fileLengthBytes, 0, 4);
                await stream.WriteAsync(sealedFile, 0, sealedFile.Length);
                await stream.FlushAsync();

                System.Diagnostics.Debug.WriteLine($"✅ File sent: {fileName} ({fileData.Length} bytes)");
                return true;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"❌ Error sending file: {ex.Message}");
                return false;
            }
        }
        #endregion

        #region Recording Sending
        public async Task<bool> SendVideoRecording(List<byte[]> videoFrames, string targetIP)
        {
            try
            {
                if (!await EstablishConnection(targetIP))
                {
                    System.Diagnostics.Debug.WriteLine("❌ Cannot establish connection for video sending");
                    return false;
                }

                var stream = clientStreams[targetIP];

                foreach (var frame in videoFrames)
                {
                    var encrypted = SecureChannel.Seal(targetIP, frame, SecureChannel.Tcp);

                    await stream.WriteAsync(new byte[] { 0x01 }, 0, 1);
                    byte[] lengthBytes = BitConverter.GetBytes(encrypted.Length);
                    await stream.WriteAsync(lengthBytes, 0, 4);
                    await stream.WriteAsync(encrypted, 0, encrypted.Length);
                    await stream.FlushAsync();

                    await Task.Delay(10);
                }

                await WriteSignalAsync(stream, targetIP, 0x99);
                await stream.FlushAsync();

                System.Diagnostics.Debug.WriteLine($"✅ Video recording sent ({videoFrames.Count} frames)");
                sendingComplete = true;
                return true;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"❌ Error sending video recording: {ex.Message}");
                return false;
            }
        }

        public async Task<bool> SendAudioRecording(List<byte> audioChunks, string targetIP)
        {
            try
            {
                if (!await EstablishConnection(targetIP))
                {
                    System.Diagnostics.Debug.WriteLine("❌ Cannot establish connection for audio sending");
                    return false;
                }

                var stream = clientStreams[targetIP];
                // 1. Convert flattened list to package array
                var rawData = audioChunks.ToArray();

                byte[] audioData = new byte[rawData.Length];
                Buffer.BlockCopy(rawData, 0, audioData, 0, rawData.Length);
                // 2. Encrypt the whole package
                var encrypted = SecureChannel.Seal(targetIP, audioData, SecureChannel.Tcp);

                await stream.WriteAsync(new byte[] { 0x02 }, 0, 1);
                byte[] lengthBytes = BitConverter.GetBytes(encrypted.Length);
                await stream.WriteAsync(lengthBytes, 0, 4);
                await stream.WriteAsync(encrypted, 0, encrypted.Length);
                await stream.FlushAsync();

                await WriteSignalAsync(stream, targetIP, 0x98);
                await stream.FlushAsync();

                System.Diagnostics.Debug.WriteLine($"✅ Audio recording sent ({audioData.Length} encoded bytes");
                sendingComplete = true;
                return true;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"❌ Error sending audio recording: {ex.Message}");
                return false;
            }
        }
#endregion

        private async Task<bool> EstablishConnection(string targetIP)
        {
            try
            {
                var client = new TcpClient();
                await client.ConnectAsync(targetIP, port);

                connectedClients[targetIP] = client;
                clientStreams[targetIP] = client.GetStream();

                return true;
            }
            catch (Exception ex)
            {
                await MainThread.InvokeOnMainThreadAsync(() =>
                {
                    Shell.Current.DisplayAlert("Warning", "This Contact Cannot Be Reached", "cancel");
                });
                System.Diagnostics.Debug.WriteLine($"❌ Connection failed: {ex.Message}");
                return false;
            }
        }

        private void CleanupClient(string clientKey)
        {
            if (connectedClients.TryRemove(clientKey, out var client))
            {
                client?.Close();
            }
            clientStreams.TryRemove(clientKey, out _);
            System.Diagnostics.Debug.WriteLine($"📱 TCP client disconnected: {clientKey}");
        }

        public void Stop()
        {
            System.Diagnostics.Debug.WriteLine("🛑 Stopping TCP server...");

            lock (serverLock)
            {
                isRunning = false;

                foreach (var client in connectedClients.Values)
                {
                    try { client?.Close(); } catch { }
                }
                connectedClients.Clear();
                clientStreams.Clear();

                if (tcpListener != null)
                {
                    try { tcpListener.Stop(); }
                    catch { }
                    tcpListener = null;
                }
            }

            System.Diagnostics.Debug.WriteLine("✅ TCP server stopped");
        }
        #region Call Notify
        public async Task<bool> SendAData(byte data, string targetIp, int targetPort)
        {
            if (!await EstablishConnection(targetIp))
                return false;
            var stream = clientStreams[targetIp];
            await WriteSignalAsync(stream, targetIp, data);
            await stream.FlushAsync();

            await Task.Delay(10);
            return true;
        }
        #endregion
    }
}