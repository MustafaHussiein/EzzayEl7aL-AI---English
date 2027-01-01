using EzzayEl7aL.PageModels;
using EzzayEl7aL.Services;
using Mapsui;
using Mapsui.Layers;
using Mapsui.Projections;
using Mapsui.Styles;
using Mapsui.Tiling.Layers;
using Mapsui.UI;
using Mapsui.UI.Maui;
using Color = Mapsui.Styles.Color;
using Brush = Mapsui.Styles.Brush;
using System.Diagnostics;

namespace EzzayEl7aL.Pages
{
    public partial class MapMainPage : ContentPage
    {
        private readonly MainPageModel _viewModel;
        private ContactManagerPageModel _selectedContact;
        private readonly MediaCallManagerPageModel _mediaCallManager;
        private readonly MediaRecordManagerPageModel _mediaRecordManager;
        private readonly MediaRecordPlayManagerPageModel _mediaRecordPlayManager;
        private readonly MessageStorageService _storage;
        private MapControl _mapControl;
        private MemoryLayer _markerLayer;

        // Maps a rendered point back to the contact it represents, so a tap
        // on the map can look up which contact was hit. Mapsui's own guidance
        // is PointFeature + CalloutStyle rather than a Pin object (Pin is a
        // legacy, platform-specific convenience that isn't on the shared
        // MapControl used here) — see https://github.com/Mapsui/Mapsui/discussions/3256
        private readonly Dictionary<IFeature, ContactManagerPageModel> _contactByFeature = new();

        /// <summary>
        /// Set right before pushing this page to make it open centred on one contact
        /// (e.g. the Chat page's track button). Consumed (and cleared) by OnAppearing.
        /// </summary>
        public static ContactManagerPageModel? PendingFocusContact { get; set; }

        public MapMainPage(
            MainPageModel viewModel,
            MessageStorageService storage,
            MediaCallManagerPageModel callManager,
            MediaRecordManagerPageModel recordManager,
            MediaRecordPlayManagerPageModel recordPlayManager)
        {
            InitializeComponent();
            _storage = storage;
            _mediaCallManager = callManager;
            _mediaRecordManager = recordManager;
            _mediaRecordPlayManager = recordPlayManager;
            _viewModel = viewModel;
            BindingContext = _viewModel;

            InitializeMap();
        }

        private void InitializeMap()
        {
            _mapControl = new MapControl();

            // Same tile source everywhere in the app: online tiles are cached to
            // disk as they're fetched, so a previously-seen area still renders
            // with no connection. See OfflineMapTiles.
            _mapControl.Map.Layers.Add(new TileLayer(OfflineMapTiles.GetTileSource()));

            _markerLayer = new MemoryLayer
            {
                Name = "Contacts",
                Style = null,             // each feature carries its own style (see UpdateMarkers)
            };
            _mapControl.Map.Layers.Add(_markerLayer);

            // Mapsui 5.x removed IsMapInfoLayer entirely — tap hit-testing is now
            // done explicitly per event via e.GetMapInfo(layers), see OnMapTapped.
            _mapControl.MapTapped += OnMapTapped;

            MapContainer.Content = _mapControl;
        }

        protected override async void OnAppearing()
        {
            base.OnAppearing();
            MediaManager.ContactLocationUpdated += OnContactLocationUpdated;

            // Opened from a chat: centre on that contact straight away (before the
            // slower own-location lookup below) and show its info card.
            var focus = PendingFocusContact;
            PendingFocusContact = null;
            bool hasFocus = focus?.Latitude.HasValue == true && focus.Longitude.HasValue == true;
            if (hasFocus)
            {
                CenterMap(focus!.Latitude!.Value, focus.Longitude!.Value);
                //ShowContactInfo(focus);
            }

            var location = await _viewModel._locationBroadcast.GetCurrentLocationAsync();
            double centerLat = location?.latitude ?? 30.0444;  // default Cairo
            double centerLng = location?.longitude ?? 31.2357;

            if (!hasFocus) CenterMap(centerLat, centerLng);
            UpdateMarkers(centerLat, centerLng);

            // Make sure this exact spot is cached too, in case it was never
            // prewarmed by a broadcast yet.
            if (hasFocus)
                _ = OfflineMapTiles.PrewarmAroundAsync(focus!.Latitude!.Value, focus.Longitude!.Value);
            else
                _ = OfflineMapTiles.PrewarmAroundAsync(centerLat, centerLng);
        }

        protected override void OnDisappearing()
        {
            base.OnDisappearing();
            MediaManager.ContactLocationUpdated -= OnContactLocationUpdated;
        }

        private void CenterMap(double lat, double lon)
        {
            var (x, y) = SphericalMercator.FromLonLat(lon, lat);
            var resolutions = _mapControl.Map.Navigator.Resolutions;
            var resolution = resolutions[Math.Min(14, resolutions.Count - 1)];
            _mapControl.Map.Navigator.CenterOnAndZoomTo(new MPoint(x, y), resolution);
        }

        // ── Markers ──────────────────────────────────────────────────────

        private void UpdateMarkers(double userLat, double userLng)
        {
            var features = new List<IFeature>();
            _contactByFeature.Clear();

            features.Add(MakePin(userLat, userLng, "أنت", new Color(33, 150, 243))); // blue

            foreach (var contact in _viewModel.Contacts)
            {
                if (!contact.Latitude.HasValue || !contact.Longitude.HasValue)
                    continue;

                var feature = MakePin(contact.Latitude.Value, contact.Longitude.Value,
                    contact.Name ?? "Unknown", new Color(220, 53, 69)); // red
                _contactByFeature[feature] = contact;
                features.Add(feature);
            }

            _markerLayer.Features = features;
            _markerLayer.DataHasChanged();
        }

        private static PointFeature MakePin(double lat, double lon, string label, Color color)
        {
            var (x, y) = SphericalMercator.FromLonLat(lon, lat);
            var feature = new PointFeature(new MPoint(x, y));
            feature.Styles.Add(new SymbolStyle
            {
                SymbolType = SymbolType.Ellipse,
                SymbolScale = 0.6,
                Fill = new Brush(color),
                Outline = new Pen(Color.White, 2),
            });
            feature.Styles.Add(new CalloutStyle
            {
                Title = label,
                Type = CalloutType.Single,
                Enabled = false, // shown on tap via OnMapInfo, not always-on
            });
            return feature;
        }

        private void OnMapTapped(object sender, MapEventArgs e)
        {
            // We only ever need to hit-test our own marker layer, not the
            // (much larger) tile layer underneath it.
            var mapInfo = e.GetMapInfo(new[] { _markerLayer });
            if (mapInfo?.Feature != null && _contactByFeature.TryGetValue(mapInfo.Feature, out var contact))
                ShowContactInfo(contact);
        }

        private void ShowContactInfo(ContactManagerPageModel contact)
        {
            _selectedContact = contact;
            ContactNameLabel.Text = contact.Name;
            ContactIPLabel.Text = contact.IPAddress;
            ContactInitial.Text = string.IsNullOrEmpty(contact.Name)
                ? "?" : contact.Name.Trim().Substring(0, 1).ToUpperInvariant();
            ContactLocationLabel.Text = contact.LastLocationUpdate.HasValue
                ? $"آخر تحديث: {contact.LastLocationUpdate:HH:mm}"
                : "لا يوجد تحديث بعد";
            ContactInfoPanel.IsVisible = true;
        }

        private void OnContactLocationUpdated(ContactManagerPageModel contact)
        {
            MainThread.BeginInvokeOnMainThread(async () =>
            {
                Debug.WriteLine($"📍 Location updated for {contact.Name}: {contact.Latitude}, {contact.Longitude}");
                var last = _viewModel._locationBroadcast != null
                    ? await _viewModel._locationBroadcast.GetCurrentLocationAsync()
                    : null;
                UpdateMarkers(last?.latitude ?? 30.0444, last?.longitude ?? 31.2357);
                LocationUpdateIndicator.IsVisible = true;
                await Task.Delay(1500);
                LocationUpdateIndicator.IsVisible = false;
                await _viewModel.SaveContactsAsync();
            });
        }

        private async void OnRefreshLocations(object sender, EventArgs e)
        {
            try
            {
                LocationUpdateIndicator.IsVisible = true;

                var location = await MainThread.InvokeOnMainThreadAsync(async () =>
                    await _viewModel._locationBroadcast.GetCurrentLocationAsync());

                if (location.HasValue)
                {
                    await MediaManager.BroadcastLocationToAllContactsAsync(
                        location.Value.latitude,
                        location.Value.longitude,
                        _viewModel.Contacts);

                    CenterMap(location.Value.latitude, location.Value.longitude);
                    UpdateMarkers(location.Value.latitude, location.Value.longitude);
                    _ = OfflineMapTiles.PrewarmAroundAsync(location.Value.latitude, location.Value.longitude);
                }

                await Task.Delay(800);
                LocationUpdateIndicator.IsVisible = false;
                await DisplayAlert("Refreshed", "Locations updated successfully.", "OK");
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"OnRefreshLocations error: {ex}");
                LocationUpdateIndicator.IsVisible = false;
                await DisplayAlert("Error", "Could not refresh locations.", "OK");
            }
        }

        private async void OnSwitchToListView(object sender, EventArgs e)
        {
            try
            {
                await Navigation.PopAsync();
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"OnSwitchToListView error: {ex}");
            }
        }

        private async void OnOpenChat(object sender, EventArgs e)
        {
            if (_selectedContact == null) return;

            await Navigation.PushAsync(new Chat(
                _selectedContact,
                new ChatPageModel(_storage, _mediaCallManager, _mediaRecordManager, _mediaRecordPlayManager)));
        }

        private void OnCloseContactInfo(object sender, EventArgs e)
        {
            ContactInfoPanel.IsVisible = false;
            _selectedContact = null;
        }
    }
}