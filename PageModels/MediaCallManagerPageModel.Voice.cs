using EzzayEl7aL.Services;
using System.Diagnostics;

namespace EzzayEl7aL.PageModels;

public partial class MediaCallManagerPageModel
{
    /// <summary>True while the incoming-call screen is showing (the voice agent understands "رد" / "ارفض" then).</summary>
    public bool HasIncomingCallPrompt => IsIncomingCallDialogVisible;

    /// <summary>Voice "رد / اقبل": same as the Accept button.</summary>
    public void AcceptIncomingFromVoice()
    {
        if (IsIncomingCallDialogVisible) AcceptIncomingCall();
    }

    /// <summary>Voice "ارفض": same as the Decline button.</summary>
    public async Task DeclineIncomingFromVoiceAsync()
    {
        if (IsIncomingCallDialogVisible) await DeclineIncomingCall();
    }

    /// <summary>
    /// Voice command "end the call" ("انهاء المكالمة", "اقفل السكة", ...).
    /// Does exactly what the on-screen button for the CURRENT state would do:
    ///   incoming call screen showing -> Decline
    ///   ringing out / starting       -> Cancel outgoing call (sends the cancel signal)
    ///   audio or video call live     -> End call (sends the end-call signal)
    /// Safe to call when idle (does nothing).
    /// </summary>
    public async Task EndCallFromVoiceAsync()
    {
        try
        {
            if (IsIncomingCallDialogVisible)
            {
                await DeclineIncomingCall();
                return;
            }

            if (IsOutgoingCallPending || IsInitiatingCall)
            {
                await CancelOutgoingCall();
                return;
            }

            if (IsVideoCalling || IsAudioCalling)
            {
                await StopCallInternal();
                return;
            }

            Debug.WriteLine("🎤 EndCallFromVoice: no call in progress");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"❌ EndCallFromVoice: {ex}");
        }
    }
}