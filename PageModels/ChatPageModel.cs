using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EzzayEl7aL.Models;
using EzzayEl7aL.Services;
using System.Collections.ObjectModel;
using Message = EzzayEl7aL.Models.Message;

namespace EzzayEl7aL.PageModels;

public partial class ChatPageModel : ObservableObject
{
    [ObservableProperty]
    private ContactManagerPageModel _contact;

    [ObservableProperty]
    private string _currentPlaybackId = "";

    [ObservableProperty]
    private bool _isSubscribedToEvents;

    [ObservableProperty]
    private MediaCallManagerPageModel _mediaCallManager;

    [ObservableProperty]
    private MediaRecordManagerPageModel _mediaRecordManager;

    [ObservableProperty]
    private MediaRecordPlayManagerPageModel _mediaRecordPlayManager;

    [ObservableProperty]
    private MessageStorageService _storage;

    public ObservableCollection<Message> Messages { get; } = new();

    // constructor injection
    public ChatPageModel(
        MessageStorageService storage,
        MediaCallManagerPageModel callManager,
        MediaRecordManagerPageModel recordManager,
        MediaRecordPlayManagerPageModel recordPlayManager)
    {
        Storage = storage;
        MediaCallManager = callManager;
        MediaRecordManager = recordManager;
        MediaRecordPlayManager = recordPlayManager;
    }
    [RelayCommand]
    public async Task DeleteMessage(Message message)
    {
        if (message != null && Messages.Contains(message))
        {
            // 1. Remove from the UI immediately so the user sees it disappear
            Messages.Remove(message);

            // 2. Remove permanently from local JSON storage
            if (Contact != null)
            {
                var history = await Storage.LoadMessagesAsync(Contact.Id.ToString());

                // Find the exact message by its unique ID
                var itemToDelete = history.FirstOrDefault(m => m.MessageId == message.MessageId);

                if (itemToDelete != null)
                {
                    history.Remove(itemToDelete);
                    // Save the updated list back to the file
                    await Storage.SaveMessagesListAsync(Contact.Id.ToString(), history);
                }
            }

            // 3. Clean up associated media files (if it's a recording)
            if (message.Type == MessageType.Recording && !string.IsNullOrEmpty(message.RecordingFileName))
            {
                await Storage.DeleteRecordingFileAsync(message.RecordingFileName);
            }

            // Note: You could also add a check here to delete files if message.Type == MessageType.File
        }
    }
}
