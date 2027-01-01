using CommunityToolkit.Mvvm.ComponentModel;
using EzzayEl7aL.Models;
using EzzayEl7aL.PageModels;
using EzzayEl7aL.Services;
using System.Collections.ObjectModel;
using System.Net;
namespace EzzayEl7aL.PageModels
{
    public partial class MainPageModel : ObservableObject
    {
        private bool _isSubscribedToEvents;
        public LocationBroadcastService _locationBroadcast;
        public ObservableCollection<ContactManagerPageModel> Contacts { get; set; } = new ObservableCollection<ContactManagerPageModel>();

        private bool _hwPrewarmed = false;
        private readonly SemaphoreSlim _prewarmLock = new(1, 1);

        public MainPageModel(MediaCallManagerPageModel mC, MediaRecordManagerPageModel mR)
        {
            InitializeContacts();

            // ✅ Don't prewarm unconditionally — if permissions aren't granted yet, this
            // silently does nothing useful (and can throw on some platforms). Instead we
            // check what's actually granted right now, and this same method gets called
            // again from MainPage.OnAppearing() every time the app resumes — so the moment
            // the user grants camera/mic permission (in-app prompt or from Settings), the
            // next resume picks it up and prewarms automatically. Once fully warmed for
            // this platform, the flag makes every later call a no-op.
            //_ = TryPrewarmHardwareAsync();

            MediaManager.setmediaCallManager(mC);
            MediaManager.setmediaRecordManager(mR);
            MediaManager.InitializeSingletonServices();
            MediaManager.setContacts(Contacts);
            // Start broadcasting location every 30 seconds
            // If a USB GNSS dongle (Windows) or Bluetooth GNSS puck (Android) is
            // registered and configured, LocationBroadcastService will use it in
            // preference to the platform's built-in location — see its own
            // GetCurrentLocationAsync for the fallback logic.
            var externalGnss = ServiceHelper.GetService<IExternalGnssSource>();
            _locationBroadcast = new LocationBroadcastService(externalGnss);
            _ = _locationBroadcast.StartBroadcastingAsync(TimeSpan.FromSeconds(30), Contacts);
            SubscribeToUnifiedEvents();
        }

        /// <summary>
        /// Checks current permission status (never prompts) and prewarms whatever
        /// hardware is actually allowed right now. Safe to call repeatedly — e.g. from
        /// MainPage.OnAppearing() — since it's guarded by a lock and a "fully warmed"
        /// flag, so it only does real work again if it wasn't fully warmed last time
        /// (meaning a permission was still missing then).
        /// </summary>
        public async Task TryPrewarmHardwareAsync()
        {
            if (_hwPrewarmed) return;

            await _prewarmLock.WaitAsync();
            try
            {
                if (_hwPrewarmed) return; // someone else finished it while we waited

                bool micGranted = await Permissions.CheckStatusAsync<Permissions.Microphone>() == PermissionStatus.Granted;
#if ANDROID
                bool camGranted = await Permissions.CheckStatusAsync<Permissions.Camera>() == PermissionStatus.Granted;
#else
                bool camGranted = true;
#endif
                if (!micGranted && !camGranted) return; // nothing we're allowed to touch yet

#if ANDROID
                if (camGranted)
                {
                    var videoRecordService = ServiceHelper.GetService<IVideoRecord>();
                    if (videoRecordService is EzzayEl7aL.Platforms.Android.Services.MediaRecordManager.Video androidRVideo)
                        _ = Task.Run(async () => { await androidRVideo.PreWarmCameraSystem(); });

                    var videoCallService = ServiceHelper.GetService<IVideoCall>();
                    if (videoCallService is EzzayEl7aL.Platforms.Android.Services.MediaCallManager.Video androidCVideo)
                        _ = Task.Run(async () => { await androidCVideo.PreWarmCameraSystem(); });
                }
#endif
                if (micGranted)
                {
                    EzzayEl7aL.Models.MediaHw.PrewarmAudioRecord();
                    EzzayEl7aL.Models.MediaHw.PrewarmAudioPlayback();
                }

                // Only mark fully warmed once every permission relevant to this platform
                // is in place, so a still-missing one keeps the door open for next resume.
                _hwPrewarmed = micGranted && camGranted;
            }
            finally
            {
                _prewarmLock.Release();
            }
        }
        private void SubscribeToUnifiedEvents()
        {
            if (_isSubscribedToEvents) return;
            MediaManager.MessageReceived += OnGlobalMessageReceived;
            MediaManager.RecordingReceived += OnGlobalRecordingReceived;
            MediaManager.FileReceived += OnGlobalFileReceived;
            MediaManager.ContactActivityUpdated += OnContactActivityUpdated;
            // Prewarm the offline tile cache for a contact's area the moment we
            // learn where they are — not just when the map screen happens to be open.
            MediaManager.ContactLocationUpdated += OnGlobalContactLocationUpdated;
            _isSubscribedToEvents = true;
        }
        // 🔔 Event handlers simplified, you’d keep them mostly as-is
        private async void OnGlobalMessageReceived(Message message)
        {
            await MainThread.InvokeOnMainThreadAsync(() =>
            {
                if (!string.IsNullOrEmpty(message.FromIP))
                {
                    UpdateContactLastActivity(message.FromIP, message.Text, message.Timestamp);
                    System.Diagnostics.Debug.WriteLine($"📱 Message saved locally from {message.FromIP}");
                }
            });
        }
        private async void OnGlobalRecordingReceived(Message message)
        {
            if (MainThread.IsMainThread)
            {
                await MainThread.InvokeOnMainThreadAsync(() =>
                {
                    if (!string.IsNullOrEmpty(message.FromIP))
                    {
                        try
                        {
                            UpdateContactLastActivity(message.FromIP, "Recording received", message.Timestamp);
                            System.Diagnostics.Debug.WriteLine($"🎬 Recording saved locally from {message.FromIP}");
                        }
                        catch (Exception ex)
                        {
                            System.Diagnostics.Debug.WriteLine($"❌ Error saving recording: {ex.Message}");
                        }
                    }
                });
            }
        }
        private async void OnGlobalFileReceived(Message message)
        {
            await MainThread.InvokeOnMainThreadAsync(async () =>
            {
                if (!string.IsNullOrEmpty(message.FromIP))
                {
                    try
                    {
                        // If file data is available in memory, save it locally
                        if (!string.IsNullOrEmpty(message.RecordingFileName) && message.FileData != null)
                        {
                            var localFilesDir = Path.Combine(FileSystem.AppDataDirectory, "ReceivedFiles");
                            Directory.CreateDirectory(localFilesDir);

                            var originalFileName = Path.GetFileName(message.RecordingFileName);
                            var timestamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
                            var extension = Path.GetExtension(originalFileName);
                            var nameWithoutExt = Path.GetFileNameWithoutExtension(originalFileName);

                            var localFileName = $"{nameWithoutExt}_{timestamp}{extension}";
                            var localFilePath = Path.Combine(localFilesDir, localFileName);

                            await File.WriteAllBytesAsync(localFilePath, message.FileData);

                            message.RecordingFileName = localFilePath;
                            message.FilePath = localFilePath;
                            message.FileData = null;
                        }

                        // ✅ FIX: Save message AFTER updating file paths
                        //await storage.SaveMessageAsync(message.FromIP, message);

                        UpdateContactLastActivity(message.FromIP, $"File: {Path.GetFileName(message.RecordingFileName)}", message.Timestamp);
                        System.Diagnostics.Debug.WriteLine($"📁 File saved locally from {message.FromIP}");
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine($"❌ Error saving file: {ex.Message}");
                    }
                }
            });
        }
        private NetworkDiscoveryService? _discovery;

        public Task RescanNetworkAsync() => _discovery?.RescanAsync() ?? Task.CompletedTask;
        private async void InitializeContacts()
        {
            await LoadContactsAsync();
            _discovery = ServiceHelper.GetService<NetworkDiscoveryService>();
            if (_discovery == null) return;

            CleanUpBadAutoContacts();
            _discovery.DeviceDiscovered += d =>
                MainThread.BeginInvokeOnMainThread(() => OnDeviceDiscovered(d));
            _discovery.Start();
        }

        private static bool IsPlaceholderName(string n) =>
            n.StartsWith("Device (") || n.StartsWith("Unknown (");

        private void CleanUpBadAutoContacts()
        {
            var gateways = _discovery!.GetGatewayIps();
            var bad = Contacts.Where(c => c.IsAutoDiscovered && !c.IsAppPeer && !c.NameEditedByUser
                                          && c.LastMessageTime == DateTime.MinValue
                                          && (gateways.Contains(c.IPAddress) || IsPlaceholderName(c.Name)))
                              .ToList();
            foreach (var c in bad) Contacts.Remove(c);
            if (bad.Count > 0) _ = SaveContactsAsync();
        }

        private void OnDeviceDiscovered(DiscoveredDevice d)
        {
            try
            {
                var contact =
                    (d.DeviceId != null ? Contacts.FirstOrDefault(c => c.DeviceId == d.DeviceId) : null)
                    ?? Contacts.FirstOrDefault(c => c.IPAddress == d.IPAddress);

                bool changed = false;

                if (contact == null)
                {
                    int id;
                    do { id = System.Security.Cryptography.RandomNumberGenerator.GetInt32(1, 10001); }
                    while (Contacts.Any(c => c.Id == id));

                    Contacts.Add(new ContactManagerPageModel
                    {
                        Id = id,
                        Name = d.Name,
                        IPAddress = d.IPAddress,
                        DeviceId = d.DeviceId,
                        IsAppPeer = d.IsAppPeer,
                        IsAutoDiscovered = true,
                        LastSeen = DateTime.Now
                    });
                    changed = true;
                }
                else
                {
                    contact.LastSeen = DateTime.Now;

                    if (d.IsAppPeer)
                    {
                        if (!contact.IsAppPeer) { contact.IsAppPeer = true; changed = true; }
                        if (contact.DeviceId != d.DeviceId) { contact.DeviceId = d.DeviceId; changed = true; }
                        if (contact.IPAddress != d.IPAddress) { contact.IPAddress = d.IPAddress; changed = true; }
                    }

                    // Never touch user-chosen names; never replace a real name with a placeholder;
                    // app-announced names beat DNS/NetBIOS guesses.
                    bool newIsPlaceholder = IsPlaceholderName(d.Name);
                    bool canRename = !contact.NameEditedByUser && contact.Name != d.Name && !newIsPlaceholder
                                     && (d.IsAppPeer || !contact.IsAppPeer || IsPlaceholderName(contact.Name));
                    if (canRename) { contact.Name = d.Name; changed = true; }
                }

                if (changed) _ = SaveContactsAsync();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Discovery merge error: {ex.Message}");
            }
        }

        public async Task SaveContactsAsync()
        {
            try
            {
                var contactsJson = System.Text.Json.JsonSerializer.Serialize(Contacts.ToList());
                var filePath = Path.Combine(FileSystem.AppDataDirectory, "contacts.json");
                await File.WriteAllTextAsync(filePath, contactsJson);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error saving contacts: {ex.Message}");
            }
        }
        public async Task LoadContactsAsync()
        {
            try
            {
                var filePath = Path.Combine(FileSystem.AppDataDirectory, "contacts.json");
                if (File.Exists(filePath))
                {
                    var contactsJson = await File.ReadAllTextAsync(filePath);
                    var savedContacts = System.Text.Json.JsonSerializer.Deserialize<List<ContactManagerPageModel>>(contactsJson);

                    Contacts.Clear();
                    foreach (var contact in savedContacts ?? new List<ContactManagerPageModel>())
                    {
                        Contacts.Add(contact);
                    }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error loading contacts: {ex.Message}");
            }
        }
        private void OnGlobalContactLocationUpdated(ContactManagerPageModel contact)
        {
            if (contact.Latitude.HasValue && contact.Longitude.HasValue)
                _ = OfflineMapTiles.PrewarmAroundAsync(contact.Latitude.Value, contact.Longitude.Value);
        }

        private void OnContactActivityUpdated(string ipAddress, string messagePreview, DateTime timestamp)
        {
            MainThread.BeginInvokeOnMainThread(() =>
            {
                UpdateContactLastActivity(ipAddress, messagePreview, timestamp);
            });
        }
        private void UpdateContactLastActivity(string ip, string messagePreview, DateTime timestamp)
        {
            try
            {
                var contact = Contacts.FirstOrDefault(c => c.IPAddress == ip);
                if (contact == null)
                {
                    // Add unknown contact
                    contact = new ContactManagerPageModel
                    {
                        Name = $"Unknown ({ip})",
                        IPAddress = ip
                    };
                    Contacts.Add(contact);

                    // Save the new contact
                    _ = SaveContactsAsync();
                }

                contact.LastMessageTime = timestamp;
                contact.LastMessagePreview = messagePreview.Length > 50 ?
                    messagePreview.Substring(0, 50) + "..." : messagePreview;
                //contact.HasUnreadMessages = true;

                // Sort contacts by last activity (most recent first)
                var sortedContacts = Contacts.OrderByDescending(c => c.LastMessageTime).ToList();
                Contacts.Clear();
                foreach (var sortedContact in sortedContacts)
                {
                    Contacts.Add(sortedContact);
                }

                System.Diagnostics.Debug.WriteLine($"Updated contact activity: {contact.Name} - {messagePreview}");
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error updating contact activity: {ex.Message}");
            }
        }
    }
}