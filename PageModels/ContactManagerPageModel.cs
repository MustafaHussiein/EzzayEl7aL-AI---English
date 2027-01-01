using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using System.Windows.Input;

namespace EzzayEl7aL.PageModels
{
    public partial class ContactManagerPageModel : ObservableObject
    {
        private string _name = string.Empty;
        private string _ipAddress = string.Empty;
        private int _id = 0;
        private bool _hasUnreadMessages;
        private DateTime _lastMessageTime = DateTime.MinValue;
        private string _lastMessagePreview = string.Empty;
        public double? Latitude { get; set; }
        public double? Longitude { get; set; }
        public DateTime? LastLocationUpdate { get; set; }
        public string? DeviceId { get; set; }            // stable ID from the other app instance
        public bool IsAppPeer { get; set; }              // false = found by ping sweep only
        public bool IsAutoDiscovered { get; set; }
        public bool NameEditedByUser { get; set; }       // true once the user renames it, so discovery won't overwrite it
        public DateTime? LastSeen { get; set; }

        [JsonIgnore] public bool HasLocation => Latitude.HasValue && Longitude.HasValue;

        public string Name
        {
            get => _name;
            set
            {
                _name = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(NameFontAttributes)); // Notify dependent property
            }
        }

        public string IPAddress
        {
            get => _ipAddress;
            set
            {
                _ipAddress = value;
                OnPropertyChanged();
            }
        }
        public int Id
        {
            get => _id;
            set
            {
                _id = value;
                OnPropertyChanged();
            }
        }

        public bool HasUnreadMessages
        {
            get => _hasUnreadMessages;
            set
            {
                _hasUnreadMessages = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(UnreadIndicatorColor)); // Notify dependent property
                OnPropertyChanged(nameof(NameFontAttributes)); // Notify dependent property
            }
        }

        public DateTime LastMessageTime
        {
            get => _lastMessageTime;
            set
            {
                _lastMessageTime = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(LastMessageTimeString));
            }
        }

        public string LastMessagePreview
        {
            get => _lastMessagePreview;
            set
            {
                _lastMessagePreview = value;
                OnPropertyChanged();
            }
        }
        [JsonIgnore]
        public string LastMessageTimeString =>
            LastMessageTime == DateTime.MinValue ? "" :
            LastMessageTime.Date == DateTime.Today ?
                LastMessageTime.ToString("HH:mm") :
                LastMessageTime.ToString("dd/MM");
        [JsonIgnore]
        public Color UnreadIndicatorColor =>
            HasUnreadMessages ? Colors.Red : Colors.Transparent;
        [JsonIgnore]
        public FontAttributes NameFontAttributes =>
            HasUnreadMessages ? FontAttributes.Bold : FontAttributes.None;
    }
}
