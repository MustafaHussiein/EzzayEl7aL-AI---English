//using CommunityToolkit.Mvvm.ComponentModel;
//using CommunityToolkit.Mvvm.Input;
//using EzzayEl7aL.Models;
//using EzzayEl7aL.Services;
//using System.Diagnostics;
//using System.Net;

//namespace EzzayEl7aL.PageModels;

//public partial class MediaCallManagerPageModel
//{
//    private sealed class IncomingCallSession
//    {
//        public string RemoteIp { get; init; } = "";
//        public byte RequestType { get; init; }

//        public TaskCompletionSource<bool> Decision { get; } =
//            new(TaskCreationOptions.RunContinuationsAsynchronously);

//        public CancellationTokenSource Cancellation { get; } = new();

//        public object Gate { get; } = new();

//        public volatile bool RemoteCancelled;
//        public bool AcceptanceSent;

//        // Caller hung up AFTER we sent "accepted" (the call may be half started).
//        public volatile bool EndedAfterAcceptance;
//    }

//    private readonly object _incomingCallLock = new();

//    private IncomingCallSession? _pendingIncomingCall;

//    private volatile bool _outgoingCallCancelled;
//    private volatile bool _outgoingCallAccepted;

//    [ObservableProperty]
//    private bool isIncomingCallDialogVisible;

//    [ObservableProperty]
//    private string incomingCallMessage = "";

//    // Called by the incoming-call overlay.
//    [RelayCommand]
//    public void AcceptIncomingCall()
//    {
//        IncomingCallSession? session;

//        lock (_incomingCallLock)
//            session = _pendingIncomingCall;

//        if (session == null || session.RemoteCancelled)
//            return;

//        IsIncomingCallDialogVisible = false;

//        session.Decision.TrySetResult(true);
//    }

//    // Called by the incoming-call overlay or the hardware Back button.
//    [RelayCommand]
//    public async Task DeclineIncomingCall()
//    {
//        IncomingCallSession? session;

//        lock (_incomingCallLock)
//            session = _pendingIncomingCall;

//        if (session == null)
//            return;

//        IsIncomingCallDialogVisible = false;

//        session.Decision.TrySetResult(false);

//        StopRinging();

//        // The 0x09 rejection is sent ONCE, by HandleIncomingCallAsync (it sees Decision == false).
//        // Sending it here too produced a stale second 0x09 that could reject the caller's next call.
//        await Task.CompletedTask;
//    }

//    private bool TryStartIncomingSession(
//        byte requestType,
//        string remoteIp,
//        out IncomingCallSession? session)
//    {
//        lock (_incomingCallLock)
//        {
//            session = null;

//            if (IsAudioCalling ||
//                IsVideoCalling ||
//                IsInitiatingCall ||
//                IsOutgoingCallPending ||
//                _isHandlingIncoming ||
//                _pendingIncomingCall != null)
//            {
//                return false;
//            }

//            session = new IncomingCallSession
//            {
//                RequestType = requestType,
//                RemoteIp = remoteIp
//            };

//            _pendingIncomingCall = session;
//            _isHandlingIncoming = true;

//            return true;
//        }
//    }

//    private async Task HandleIncomingCallAsync(IncomingCallSession session)
//    {
//        try
//        {
//            var knownContact = MediaManager.Contacts
//                .FirstOrDefault(c => c.IPAddress == session.RemoteIp);

//            if (knownContact != null)
//            {
//                setContact(knownContact);
//            }
//            else
//            {
//                var contact = new ContactManagerPageModel
//                {
//                    IPAddress = session.RemoteIp
//                };

//                setContact(contact);
//            }

//            var contactName = knownContact?.Name
//                ?? _contact?.Name
//                ?? session.RemoteIp;

//            CallingContactName = contactName;

//            IncomingCallMessage = session.RequestType == 0x06
//                ? "📹 Incoming video call"
//                : "🎵 Incoming audio call";

//            // Open the call page BEFORE waiting for the user.
//            // This is what makes the incoming-call overlay visible.
//            await MainThread.InvokeOnMainThreadAsync(async () =>
//            {
//                await Shell.Current.GoToAsync(
//                    "mediacall",
//                    new Dictionary<string, object>
//                    {
//                        { "ViewModel", this }
//                    });

//                IsIncomingCallDialogVisible = true;
//            });

//            if (session.RemoteCancelled)
//            {
//                // The cancel may have arrived before the call page finished opening
//                // (so the cancel handler had nothing to close). Close it now.
//                await MainThread.InvokeOnMainThreadAsync(async () =>
//                {
//                    IsIncomingCallDialogVisible = false;
//                    if (Shell.Current?.CurrentState.Location.ToString().Contains("mediacall") == true)
//                        await Shell.Current.GoToAsync("..");
//                });
//                return;
//            }

//            await StartRinging();

//            var timeoutTask = Task.Delay(
//                TimeSpan.FromSeconds(20),
//                session.Cancellation.Token);

//            var completedTask = await Task.WhenAny(
//                session.Decision.Task,
//                timeoutTask);

//            if (completedTask != session.Decision.Task)
//            {
//                session.Decision.TrySetResult(false);
//            }

//            bool accepted = await session.Decision.Task;

//            StopRinging();

//            await MainThread.InvokeOnMainThreadAsync(() =>
//            {
//                IsIncomingCallDialogVisible = false;
//            });

//            if (session.RemoteCancelled)
//                return;

//            if (accepted)
//            {
//                var micStatus =
//                    await MainThread.InvokeOnMainThreadAsync(() =>
//                        MediaManager.CheckAndRequestPermissionAsync
//                            <Permissions.Microphone>());

//                var camStatus = PermissionStatus.Granted;

//                if (session.RequestType == 0x06)
//                {
//                    camStatus =
//                        await MainThread.InvokeOnMainThreadAsync(() =>
//                            MediaManager.CheckAndRequestPermissionAsync
//                                <Permissions.Camera>());
//                }

//                if (micStatus != PermissionStatus.Granted ||
//                    camStatus != PermissionStatus.Granted)
//                {
//                    accepted = false;

//                    await MediaManager.ShowAlert(
//                        "طلب سماحية",
//                        session.RequestType == 0x06
//                            ? "مطلوب السماح بالكاميرا والمايكروفون لقبول مكالمة فيديو."
//                            : "مطلوب السماح بالمايكروفون لقبول مكالمة صوتية.",
//                        "موافق");
//                }
//            }

//            if (session.RemoteCancelled)
//                return;

//            byte reply;

//            if (session.RequestType == 0x05)
//                reply = accepted ? (byte)0x07 : (byte)0x09;
//            else
//                reply = accepted ? (byte)0x08 : (byte)0x09;

//            // Establish the acceptance boundary.
//            lock (session.Gate)
//            {
//                if (session.RemoteCancelled)
//                    return;

//                if (accepted)
//                    session.AcceptanceSent = true;
//            }

//            if (MediaManager._messageServer != null)
//            {
//                await MediaManager._messageServer.SendAData(
//                    reply,
//                    session.RemoteIp,
//                    MediaManager.Ports["Message"]);
//            }

//            if (!accepted)
//            {
//                currentStatus = StatusC.callStopped;

//                await MainThread.InvokeOnMainThreadAsync(async () =>
//                {
//                    await Shell.Current.GoToAsync("..");
//                });

//                return;
//            }

//            if (session.EndedAfterAcceptance)
//            {
//                await MainThread.InvokeOnMainThreadAsync(async () =>
//                {
//                    if (Shell.Current?.CurrentState.Location.ToString().Contains("mediacall") == true)
//                        await Shell.Current.GoToAsync("..");
//                });
//                return;
//            }

//            currentStatus = StatusC.onCall;

//            if (session.RequestType == 0x06)
//            {
//                await MainThread.InvokeOnMainThreadAsync(() =>
//                {
//                    IsAudioCalling = true;
//                    IsVideoCalling = true;
//                });

//                await StartActualVideoCall();
//            }
//            else
//            {
//                await MainThread.InvokeOnMainThreadAsync(() =>
//                {
//                    IsAudioCalling = true;
//                });

//                await StartActualAudioCall();
//            }

//            // Caller hung up while the call was starting -> end it right away.
//            if (session.EndedAfterAcceptance)
//                await StopCallInternal(notifyRemote: false);
//        }
//        catch (OperationCanceledException)
//        {
//            Debug.WriteLine("Incoming call session cancelled.");
//        }
//        catch (Exception ex)
//        {
//            Debug.WriteLine(
//                $"Incoming call handling error: {ex.Message}");
//        }
//        finally
//        {
//            StopRinging();

//            await MainThread.InvokeOnMainThreadAsync(() =>
//            {
//                IsIncomingCallDialogVisible = false;
//            });

//            lock (_incomingCallLock)
//            {
//                if (ReferenceEquals(_pendingIncomingCall, session))
//                    _pendingIncomingCall = null;

//                _isHandlingIncoming = false;
//            }

//            session.Cancellation.Dispose();
//        }
//    }

//    private async Task HandleRemoteIncomingCancellationAsync(
//        IPEndPoint sender)
//    {
//        IncomingCallSession? session;

//        lock (_incomingCallLock)
//        {
//            session = _pendingIncomingCall;

//            if (session == null ||
//                session.RemoteIp != sender.Address.ToString())
//            {
//                Debug.WriteLine(
//                    "Cancellation without a pending incoming call.");

//                // Handler already finished and the call is running: the caller cancelled right after our accept.
//                if (_contact?.IPAddress == sender.Address.ToString() &&
//                    (IsAudioCalling || IsVideoCalling || currentStatus == StatusC.onCall))
//                {
//                    StopCallByAnotherSide();
//                }

//                return;
//            }

//            lock (session.Gate)
//            {
//                // 0x0A is specifically cancellation BEFORE acceptance.
//                // If acceptance has already been sent, this is no longer
//                // a pending incoming call.
//                if (session.AcceptanceSent)
//                {
//                    Debug.WriteLine(
//                        "Caller cancelled right after we accepted: ending the call.");

//                    session.EndedAfterAcceptance = true;
//                    StopCallByAnotherSide();   // no-op if the call hasn't started yet; the handler checks the flag

//                    return;
//                }

//                session.RemoteCancelled = true;
//            }

//            session.Decision.TrySetResult(false);
//        }

//        Debug.WriteLine(
//            $"Remote caller cancelled pending call: {session.RemoteIp}");

//        StopRinging();

//        await MainThread.InvokeOnMainThreadAsync(async () =>
//        {
//            IsIncomingCallDialogVisible = false;

//            // Return to the screen that was open before the incoming call.
//            if (Shell.Current?.CurrentState.Location
//                    .ToString().Contains("mediacall") == true)
//            {
//                await Shell.Current.GoToAsync("..");
//            }
//        });

//        // Wake the waiting incoming-call handler.
//        try
//        {
//            session.Cancellation.Cancel();
//        }
//        catch (ObjectDisposedException)
//        {
//            // The session may already have completed.
//        }
//    }

//    private async Task SendPendingCallCancellationAsync()
//    {
//        try
//        {
//            if (MediaManager._messageServer == null ||
//                string.IsNullOrWhiteSpace(TargetIp))
//            {
//                return;
//            }

//            // If the acceptance response has already arrived, this is
//            // an established call teardown. Otherwise it is cancellation.
//            byte signal = _outgoingCallAccepted
//                ? (byte)0x11
//                : (byte)0x0A;

//            await MediaManager._messageServer.SendAData(
//                signal,
//                TargetIp,
//                MediaManager.Ports["Message"]);
//        }
//        catch (Exception ex)
//        {
//            Debug.WriteLine(
//                $"Send pending-call cancellation error: {ex.Message}");
//        }
//    }
//}