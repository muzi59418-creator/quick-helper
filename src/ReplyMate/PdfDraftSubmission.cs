using System;
using System.Threading;

namespace ReplyMate;

// Local file eligibility only. This type will not query a composer, find a
// chat, or send. A caller must still prove the same live editor and a suitable
// native post-fill indication, then use the separate once-only keyboard path.
internal sealed class PdfDraftSubmission(PdfDraft draft,Func<bool> stillCurrent) : IDisposable
{
    static readonly MediaPastePacket OnlyPacket=new(MediaPasteKind.Pdf,1,1);
    enum Phase { New, Gated, Accepted, ClipboardComplete, Dead }
    Phase phase;
    int claimed;
    bool Stable()
    {
        if (phase==Phase.Dead) return false;
        if (!draft.LeaseOpen || !stillCurrent()) return Reject();
        return true;
    }

    bool Reject() { phase=Phase.Dead; return false; }

    internal MediaPasteObserver Follow(MediaPasteObserver downstream) => new(
        packet=>
        {
            if (phase!=Phase.New || packet!=OnlyPacket || !Stable() ||
                !draft.LockedPathMatches() || !downstream.BeforeDispatch(packet) || !Stable())
                return Reject();
            phase=Phase.Gated;
            return true;
        },
        packet=>
        {
            if (phase!=Phase.Gated || packet!=OnlyPacket || !Stable())
            { Reject(); return; }
            phase=Phase.Accepted;
            downstream.Accepted(packet);
        });

    // Call once, after awaiting PastePdf (including post-dispatch safety and
    // its clipboard restoration). An Accepted hook alone is insufficient.
    internal bool CompleteClipboard(string? issue)
    {
        if (phase!=Phase.Accepted || issue!=null || !Stable()) return Reject();
        phase=Phase.ClipboardComplete;
        return true;
    }

    // Optional cheap poll while waiting for native evidence. A failed poll
    // permanently invalidates this user action, including a later return to
    // the same foreground window/editor.
    internal bool KeepWhileCurrent()=>phase==Phase.ClipboardComplete && Stable();

    // Call exactly at the native request boundary, NOT as a repeating poll.
    // The caller must recheck its own editor/native guards before invoking
    // the configured send shortcut, with no wait or reactivation afterward.
    internal bool TryClaimFile()
    {
        if (Interlocked.Exchange(ref claimed,1)!=0 || phase!=Phase.ClipboardComplete ||
            !Stable() || !draft.LockedPathMatches() || !Stable()) return Reject();
        return true;
    }

    public void Dispose()
    {
        Reject();
        draft.Dispose();
    }
}
