using System;

namespace ReplyMate;

internal enum MediaPasteKind { Text, Image, Pdf }

internal readonly record struct MediaPastePacket(MediaPasteKind Kind,int Number,int Total)
{
    internal bool Final => Number==Total;
}

// Called only for an explicit observer; normal fill and all clipboard policy
// are unchanged. These synchronous signals contain no clipboard payload, window
// text, conversation name, or desktop identity. Accepted only means Windows
// accepted one whole native paste, not that WeChat processed it or it was sent.
internal sealed record MediaPasteObserver(Func<MediaPastePacket,bool> BeforeDispatch,
    Action<MediaPastePacket> Accepted);

// Counts the already approved, ordered native stages only. Final eligibility
// remains contingent on the independent whole-fill result and current editor.
internal sealed class MediaSendProgress
{
    MediaPastePacket? pending;
    int accepted,total;
    bool containsImage,invalid;
    internal bool DispatchComplete=>!invalid && pending==null && total>0 &&
        accepted==total && containsImage;

    internal bool Before(MediaPastePacket packet)
    {
        bool expected=!invalid && pending==null && packet.Kind is MediaPasteKind.Text or MediaPasteKind.Image &&
            packet.Number==accepted+1 && packet.Total is >=1 and <=13 &&
            packet.Number<=packet.Total && (accepted==0 || total==packet.Total);
        if (!expected) { invalid=true; return false; }
        total=packet.Total;
        pending=packet;
        return true;
    }

    internal bool Accept(MediaPastePacket packet)
    {
        if (invalid || pending!=packet) { invalid=true; return false; }
        containsImage|=packet.Kind==MediaPasteKind.Image;
        pending=null;
        accepted++;
        return DispatchComplete;
    }
}
