using EzzayEl7aL.Models;
using EzzayEl7aL.PageModels;
using EzzayEl7aL.Services;
using Microsoft.Maui.ApplicationModel.Communication;
using System.Collections.ObjectModel;
using System.Net;
using System.Security.Cryptography;
using Contact = EzzayEl7aL.PageModels.ContactManagerPageModel;

namespace EzzayEl7aL.Pages
{
    public partial class MainPage : ContentPage
    {
        private MainPageModel _mainPageModel;
        private ChatPageModel _chatPageModel;
        private VoiceAgentPageModel _voiceAgent;
        private bool _selectionMode;
        private bool _isOnTop;
        private TaskCompletionSource<bool>? _dialogTcs;

        public MainPage(MainPageModel vm, ChatPageModel cp, VoiceAgentPageModel voiceAgent)
        {
            InitializeComponent();
            BindingContext = _mainPageModel = vm;
            _chatPageModel = cp;
            _voiceAgent = voiceAgent;

            // KEY FIX: Wire the overlay directly from code-behind.
            // This avoids all the broken XAML AncestorType / RelativeSource binding issues.
            AgentOverlay.Initialize(_voiceAgent);

            WireVoiceAgentBridge();
        }

        // ── Voice Agent bridge ────────────────────────────────────────────────

        private void WireVoiceAgentBridge()
        {
            VoiceAgentBridge.NavigateToChat = async contact =>
            {
                _chatPageModel.Contact = contact;
                var chatPage = new Chat(contact, _chatPageModel);
                await Navigation.PushAsync(chatPage);
            };

            VoiceAgentBridge.SendTextMessage = async (contact, text) =>
            {
                _chatPageModel.Contact = contact;
                _chatPageModel.MediaCallManager.setContact(contact);
                _chatPageModel.MediaRecordManager.setContact(contact);
                await MediaManager.SendTextMessageAsync(contact.IPAddress, text);
            };

            VoiceAgentBridge.NavigateToHome = async () =>
            {
                var nav = Application.Current?.MainPage?.Navigation;
                if (nav != null && nav.NavigationStack.Count > 1)
                    await nav.PopToRootAsync();
            };

            VoiceAgentBridge.StartAudioCall = async contact =>
            {
                _chatPageModel.MediaCallManager.setContact(contact);
                await _chatPageModel.MediaCallManager.StartAudioCall();
            };

            VoiceAgentBridge.StartVideoCall = async contact =>
            {
                // StartVideoCall opens the call page itself; opening it here as well made two call pages
                _chatPageModel.MediaCallManager.setContact(contact);
                await _chatPageModel.MediaCallManager.StartVideoCall();
            };

            // Voice "end the call": does what the on-screen End / Cancel / Decline button would do right now
            VoiceAgentBridge.StopCurrentCall = () => MainThread.BeginInvokeOnMainThread(async () =>
                await _chatPageModel.MediaCallManager.EndCallFromVoiceAsync());

            // Voice "تتبع": open the map focused on that contact
            VoiceAgentBridge.TrackContactOnMap = contact => MainThread.BeginInvokeOnMainThread(async () =>
            {
                try
                {
                    if (!contact.HasLocation)
                    {
                        await AppDialog.ShowAsync($"موقع {contact.Name}", "لا يوجد موقع لهذا الجهاز بعد.", "موافق");
                        return;
                    }

                    // Already on a map page: close it first so the new one opens on this contact
                    if (Navigation.NavigationStack.LastOrDefault() is MapMainPage)
                        await Navigation.PopAsync();

                    MapMainPage.PendingFocusContact = contact;
                    await Navigation.PushAsync(ServiceHelper.GetService<MapMainPage>());
                }
                catch (Exception ex)
                {
                    MapMainPage.PendingFocusContact = null;
                    System.Diagnostics.Debug.WriteLine($"Voice track error: {ex}");
                }
            });

            // ── main-screen voice control ──
            VoiceAgentBridge.GetUi = () => new VoiceUi(
                IncomingCall: _chatPageModel.MediaCallManager.HasIncomingCallPrompt,
                ConfirmDialog: ConfirmOverlay.IsVisible || AppDialog.IsShowing,
                SelectionMode: _selectionMode,
                OnMainPage: _isOnTop);

            VoiceAgentBridge.OpenMap = () => MainThread.BeginInvokeOnMainThread(async () => await OpenMapPageAsync());

            VoiceAgentBridge.SetSelectionMode = on => MainThread.BeginInvokeOnMainThread(() => SetSelectionMode(on));

            VoiceAgentBridge.SelectAllContacts = () => MainThread.BeginInvokeOnMainThread(() =>
            {
                if (!_selectionMode) SetSelectionMode(true);
                SelectAllContacts(true);
            });

            VoiceAgentBridge.SelectContacts = (contacts, replace) => MainThread.BeginInvokeOnMainThread(() =>
            {
                if (!_selectionMode) SetSelectionMode(true);
                if (replace) SelectAllContacts(false);
                foreach (var c in contacts) SelectContact(c, true);
            });

            VoiceAgentBridge.RequestDelete = kind => MainThread.BeginInvokeOnMainThread(() =>
            {
                if (!_selectionMode) SetSelectionMode(true);
                _ = kind == "contacts" ? DeleteSelectedContactsAsync() : DeleteSelectedChatsAsync();
            });

            VoiceAgentBridge.AnswerDialog = yes => MainThread.BeginInvokeOnMainThread(() =>
            {
                if (AppDialog.IsShowing) AppDialog.Answer(yes);          // any dialog of the app (calls, chat, errors ...)
                else if (ConfirmOverlay.IsVisible) CloseDialog(yes);     // the delete-confirm overlay of this page
            });

            VoiceAgentBridge.AnswerIncomingCall = accept => MainThread.BeginInvokeOnMainThread(async () =>
            {
                var calls = _chatPageModel.MediaCallManager;
                if (accept) calls.AcceptIncomingFromVoice();
                else await calls.DeclineIncomingFromVoiceAsync();
            });

            VoiceAgentBridge.StartAudioRecording = () =>
                _chatPageModel.MediaRecordManager.StartAudioRecordCommand.Execute(null);

            VoiceAgentBridge.StopAudioRecording = () =>
                _chatPageModel.MediaRecordManager.StopAudioRecordCommand.Execute(null);
            VoiceAgentBridge.ShowContactLocation = async contact =>
            {
                // Always run UI updates on the Main Thread to avoid crashes
                await MainThread.InvokeOnMainThreadAsync(async () =>
                {
                    // We will implement the address/shop lookup inside here!
                    await DisplayContactLocationWithAddressAsync(contact);
                });
            };
        }


        private async Task DisplayContactLocationWithAddressAsync(ContactManagerPageModel contact)
        {
            if (!contact.HasLocation)
            {
                await AppDialog.ShowAsync($"موقع {contact.Name}", "There is no location available for this device yet.", "OK");
                return;
            }
            string readableAddress = "Unable to determine street name"; // Default fallback message

            try
            {
                // 1. Call the built-in MAUI reverse geocoding engine
                var placemarks = await Geocoding.Default.GetPlacemarksAsync((double)contact.Latitude, (double)contact.Longitude);
                var closestPoint = placemarks?.FirstOrDefault();

                if (closestPoint != null)
                {
                    // 2. Build a beautiful, readable address string
                    readableAddress = $"{closestPoint.Thoroughfare} (Street), {closestPoint.SubLocality}, {closestPoint.Locality}";

                    // Clean up trailing commas if some fields are empty
                    readableAddress = readableAddress.Trim(',', ' ');
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Geocoding failed: {ex.Message}");
            }

            // 3. Export/Display the data to the user via Alert
            string locationMessage = $"Current Location:\n📍 {readableAddress}\n\n" +
                                     $"Last Update: {contact.LastLocationUpdate:hh:mm tt}\n" +
                                     $"Coordinates: {contact.Latitude}, {contact.Longitude}";

            await AppDialog.ShowAsync($"Location of {contact.Name}", locationMessage, "OK");
        }
        #region Contacts

        private async void OnAddContactClicked(object sender, EventArgs e)
        {
            try
            {
                string name = await DisplayPromptAsync("New Contact", "Enter the name:");
                if (string.IsNullOrWhiteSpace(name)) return;

                string ip = await DisplayPromptAsync("New Contact", "Enter the IP address:");
                if (string.IsNullOrWhiteSpace(ip)) return;

                if (!IPAddress.TryParse(ip, out _))
                {
                    await AppDialog.ShowAsync("Invalid Address", "Please enter a valid IP address.", "OK");
                    return;
                }

                int secureRandomId = RandomNumberGenerator.GetInt32(1, 10001);

                if (_mainPageModel.Contacts.Any(c => c.IPAddress == ip))
                {
                    await AppDialog.ShowAsync("Contact Already Exists", "A contact with the same IP address already exists.", "OK");
                    return;
                }

                while (_mainPageModel.Contacts.Any(c => c.Id == secureRandomId))
                    secureRandomId = RandomNumberGenerator.GetInt32(1, 10001);

                var newContact = new ContactManagerPageModel
                {
                    Name = name,
                    IPAddress = ip,
                    Latitude = 30.0444,
                    Longitude = 31.2357,
                    LastLocationUpdate = DateTime.Now,
                    Id = secureRandomId
                };

                _mainPageModel.Contacts.Add(newContact);
                await _mainPageModel.SaveContactsAsync();
                System.Diagnostics.Debug.WriteLine($"Added contact: {name} ({ip})");
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error adding contact: {ex.Message}");
                await AppDialog.ShowAsync("خطأ", "فشلت إضافة جهة الاتصال.", "موافق");
            }
        }
        private async void OnScanNetworkClicked(object sender, EventArgs e)
        {
            await _mainPageModel.RescanNetworkAsync();
            await AppDialog.ShowAsync("الشبكة", "انتهى البحث. تمت إضافة الأجهزة الجديدة إلى جهات الاتصال.", "موافق");
        }
        private async void OnEditContact(object sender, EventArgs e)
        {
            try
            {
                var contact = (sender as SwipeItem)?.BindingContext as ContactManagerPageModel
                           ?? (sender as Button)?.BindingContext as ContactManagerPageModel;
                if (contact == null) return;

                string newName = await DisplayPromptAsync("Edit Name", "Enter the new name:", initialValue: contact.Name);
                if (!string.IsNullOrWhiteSpace(newName) && newName != contact.Name)
                {
                    contact.Name = newName;
                    contact.NameEditedByUser = true;
                }

                string newIP = await DisplayPromptAsync("Edit IP Address", "Enter the new IP address:", initialValue: contact.IPAddress);
                if (!string.IsNullOrWhiteSpace(newIP))
                {
                    if (!IPAddress.TryParse(newIP, out _))
                    {
                        await AppDialog.ShowAsync("Invalid Address", "Please enter a valid IP address.", "OK");
                        return;
                    }
                    if (_mainPageModel.Contacts.Any(c => c.IPAddress == newIP && c != contact))
                    {
                        await AppDialog.ShowAsync("Address Already Used", "Another contact is using this address.", "OK");
                        return;
                    }
                    contact.IPAddress = newIP;
                }

                await _mainPageModel.SaveContactsAsync();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error editing contact: {ex.Message}");
                await AppDialog.ShowAsync("Error", "Failed to edit contact.", "OK");
            }
        }

        private async void OnDeleteContact(object sender, EventArgs e)
        {
            try
            {
                var contact = (sender as SwipeItem)?.BindingContext as ContactManagerPageModel
                           ?? (sender as Button)?.BindingContext as ContactManagerPageModel;
                if (contact == null) return;

                bool confirmed = await ShowDialogAsync("Delete Contact",
                    $"Are you sure you want to delete {contact.Name}?", "Yes", "No");

                if (confirmed)
                {
                    _mainPageModel.Contacts.Remove(contact);
                    await _mainPageModel.SaveContactsAsync();
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error deleting contact: {ex.Message}");
                await AppDialog.ShowAsync("Error", "Failed to delete contact.", "OK");
            }
        }

        private async void OnContactSelected(object sender, Microsoft.Maui.Controls.SelectionChangedEventArgs e)
        {
            try
            {
                // Selection mode: tapping only ticks / unticks contacts, it never opens a chat
                if (_selectionMode)
                {
                    UpdateSelectionCount();
                    return;
                }

                var contact = e.CurrentSelection.FirstOrDefault() as ContactManagerPageModel;
                if (contact == null) return;

                ((CollectionView)sender).SelectedItem = null;
                contact.HasUnreadMessages = false;

                var chatPage = new Chat(contact, _chatPageModel);
                await Navigation.PushAsync(chatPage);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Navigation error: {ex.Message}");
                await AppDialog.ShowAsync("Error", "Failed to open chat.", "OK");
            }
        }

        private async void OnMenuClicked(object sender, EventArgs e)
        {
            var contact = (sender as Button)?.BindingContext as ContactManagerPageModel;
            if (contact == null) return;

            var action = await DisplayActionSheet("Contact Options", "Cancel", "Delete", "Edit");
            if (action == "Edit") OnEditContact(sender, e);
            else if (action == "Delete") OnDeleteContact(sender, e);
        }

        // ── Multi-select: delete chats / contacts ─────────────────────────────

        private void OnToggleSelectionClicked(object sender, EventArgs e) => SetSelectionMode(!_selectionMode);

        private void SetSelectionMode(bool on)
        {
            _selectionMode = on;
            ContactsView.SelectedItem = null;
            ContactsView.SelectedItems?.Clear();
            ContactsView.SelectionMode = on ? SelectionMode.Multiple : SelectionMode.Single;
            SelectionBar.IsVisible = on;
            SelectButton.Text = on ? "Done" : "Select";
            UpdateSelectionCount();
        }

        private List<ContactManagerPageModel> GetSelectedContacts() =>
            ContactsView.SelectedItems?.OfType<ContactManagerPageModel>().ToList() ?? new();

        private void UpdateSelectionCount()
        {
            int n = ContactsView.SelectedItems?.Count ?? 0;
            SelectionCountLabel.Text = n == 0 ? "Tap on contacts to select them" : $"Selected {n}";
        }

        private void OnSelectAllClicked(object sender, EventArgs e)
        {
            var all = _mainPageModel.Contacts.ToList();
            bool everyoneSelected = all.Count > 0 && GetSelectedContacts().Count == all.Count;
            SelectAllContacts(!everyoneSelected);
        }

        /// <summary>on=true selects every contact, on=false clears the selection.</summary>
        private void SelectAllContacts(bool on)
        {
            ContactsView.SelectedItems.Clear();
            if (on)
                foreach (var c in _mainPageModel.Contacts) ContactsView.SelectedItems.Add(c);
            UpdateSelectionCount();
        }

        private void SelectContact(ContactManagerPageModel contact, bool on)
        {
            var items = ContactsView.SelectedItems;
            if (on && !items.Contains(contact)) items.Add(contact);
            else if (!on && items.Contains(contact)) items.Remove(contact);
            UpdateSelectionCount();
        }

        private void OnDeleteSelectedChatsClicked(object sender, EventArgs e) => _ = DeleteSelectedChatsAsync();
        private void OnDeleteSelectedContactsClicked(object sender, EventArgs e) => _ = DeleteSelectedContactsAsync();

        private async Task DeleteSelectedChatsAsync()
        {
            try
            {
                var targets = GetSelectedContacts();
                if (targets.Count == 0)
                {
                    await ShowDialogAsync("Delete Chats", "Please select at least one contact first.", "OK");
                    return;
                }

                bool ok = await ShowDialogAsync("Delete Chats",
                    $"Are you sure you want to permanently delete the chat history for {targets.Count} contacts? The contacts themselves will remain.",
                    "Delete", "Cancel");
                if (!ok) return;

                foreach (var c in targets) await ClearChatAsync(c);
                SetSelectionMode(false);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Delete chats error: {ex}");
                await AppDialog.ShowAsync("Error", "Failed to delete chats.", "OK");
            }
        }

        private async Task DeleteSelectedContactsAsync()
        {
            try
            {
                var targets = GetSelectedContacts();
                if (targets.Count == 0)
                {
                    await ShowDialogAsync("Delete Contacts", "Please select at least one contact first.", "OK");
                    return;
                }

                bool ok = await ShowDialogAsync("Delete Contacts",
                    $"Are you sure you want to delete {targets.Count} contacts along with their chat histories?",
                    "Delete", "Cancel");
                if (!ok) return;

                foreach (var c in targets)
                {
                    await ClearChatAsync(c);
                    _mainPageModel.Contacts.Remove(c);
                }
                await _mainPageModel.SaveContactsAsync();
                SetSelectionMode(false);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Delete contacts error: {ex}");
                await AppDialog.ShowAsync("Error", "Failed to delete contacts.", "OK");
            }
        }

        // ── In-page confirm dialog (a native DisplayAlert cannot be answered by voice) ──

        private Task<bool> ShowDialogAsync(string title, string message, string accept, string? cancel = null)
        {
            _dialogTcs?.TrySetResult(false);
            var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _dialogTcs = tcs;

            ConfirmTitle.Text = title;
            ConfirmMessage.Text = message;
            ConfirmYesButton.Text = accept;
            ConfirmNoButton.Text = cancel ?? string.Empty;
            ConfirmNoButton.IsVisible = cancel != null;
            Grid.SetColumn(ConfirmYesButton, cancel == null ? 0 : 1);
            Grid.SetColumnSpan(ConfirmYesButton, cancel == null ? 2 : 1);
            ConfirmOverlay.IsVisible = true;
            return tcs.Task;
        }

        private void CloseDialog(bool result)
        {
            var tcs = _dialogTcs;
            _dialogTcs = null;
            ConfirmOverlay.IsVisible = false;
            tcs?.TrySetResult(result);
        }

        private void OnConfirmYesClicked(object sender, EventArgs e) => CloseDialog(true);
        private void OnConfirmNoClicked(object sender, EventArgs e) => CloseDialog(false);
        private void OnConfirmBackdropTapped(object sender, EventArgs e) { /* swallows taps so the page below stays untouched */ }

        /// <summary>Empties one contact's stored chat (and its recordings) and resets the list preview.</summary>
        private async Task ClearChatAsync(ContactManagerPageModel contact)
        {
            string id = contact.Id.ToString();
            var storage = _chatPageModel.Storage;

            var history = await storage.LoadMessagesAsync(id);
            foreach (var m in history)
            {
                // Only app-owned recordings are removed. Sent/received file attachments are left alone:
                // FilePath of a sent file is the user's ORIGINAL file.
                if (m.Type == MessageType.Recording && !string.IsNullOrEmpty(m.RecordingFileName))
                {
                    try { await storage.DeleteRecordingFileAsync(m.RecordingFileName); } catch { }
                }
            }
            history.Clear();
            await storage.SaveMessagesListAsync(id, history);

            // Reset what the contacts list shows (set by reflection: skipped silently if a property is read-only)
            TrySetProperty(contact, "LastMessagePreview", "");
            TrySetProperty(contact, "LastMessageTimeString", "");
            TrySetProperty(contact, "HasUnreadMessages", false);
        }

        private static void TrySetProperty(object target, string name, object value)
        {
            try
            {
                var p = target.GetType().GetProperty(name);
                if (p != null && p.CanWrite && p.SetMethod!.IsPublic) p.SetValue(target, value);
            }
            catch { /* cosmetic only */ }
        }

        protected override bool OnBackButtonPressed()
        {
            if (ConfirmOverlay.IsVisible) { CloseDialog(false); return true; }
            if (_selectionMode) { SetSelectionMode(false); return true; }
            return base.OnBackButtonPressed();
        }

        #endregion

        protected override void OnAppearing()
        {
            base.OnAppearing();
            _isOnTop = true;
            // ✅ Catches the case where permissions weren't granted at startup but were
            // granted later (in-app prompt or Settings) — this is a no-op once fully warmed.
            _ = _mainPageModel.TryPrewarmHardwareAsync();
            System.Diagnostics.Debug.WriteLine("MainPage appearing");
        }

        protected override void OnDisappearing()
        {
            base.OnDisappearing();
            _isOnTop = false;
            if (ConfirmOverlay.IsVisible) CloseDialog(false);
            System.Diagnostics.Debug.WriteLine("MainPage disappearing");
        }

        private async void OnSwitchToMapView(object sender, EventArgs e) => await OpenMapPageAsync();

        private async Task OpenMapPageAsync()
        {
            try
            {
                if (Navigation.NavigationStack.LastOrDefault() is MapMainPage) return;   // already there

                // ✅ Check location permission BEFORE navigating to the map page,
                // so the user is never dropped onto a map that can't show anything.
                var locationStatus = await MediaManager.CheckAndRequestPermissionAsync<Permissions.LocationWhenInUse>();
                if (locationStatus != PermissionStatus.Granted)
                {
                    await AppDialog.ShowAsync("Permission Required",
                        "Location permission is required to open the map.", "OK");
                    return;
                }

                var mapPage = ServiceHelper.GetService<MapMainPage>();
                await Navigation.PushAsync(mapPage);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Map error: {ex.Message}");
                await AppDialog.ShowAsync("Error", "Failed to open the map.", "OK");
            }
        }
        //private async void OnChangeServerIpClicked(object sender, EventArgs e)
        //{
        //    // Get the currently saved IP
        //    string currentIp = Microsoft.Maui.Storage.Preferences.Default.Get("VoiceAgentServerIP", "192.168.1.12");

        //    // Show a popup to the user to edit it
        //    string newIp = await DisplayPromptAsync(
        //        "Server Connection",
        //        "Enter your Windows PC IP address:",
        //        initialValue: currentIp);

        //    if (!string.IsNullOrWhiteSpace(newIp))
        //    {
        //        // Save it permanently so it remembers it after the app closes
        //        Microsoft.Maui.Storage.Preferences.Default.Set("VoiceAgentServerIP", newIp);

        //        // Update the active configuration immediately
        //        VoiceAgentConfig.Configure(newIp);
        //        var voiceService = ServiceHelper.GetService<VoiceAgentService>();
        //        voiceService?.RefreshConnection();
        //        await AppDialog.ShowAsync("Saved", $"Voice Agent will now connect to {newIp}", "موافق");
        //    }
        //}
    }

    public static class ServiceHelper
    {
        public static IServiceProvider Services { get; set; }
        public static T GetService<T>()
        {
            if (Services == null)
                throw new NullReferenceException("ServiceHelper.Services not initialized.");
            return Services.GetService<T>();
        }
    }
}