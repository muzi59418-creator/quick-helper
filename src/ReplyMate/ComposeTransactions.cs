using System;
using System.Threading.Tasks;

namespace ReplyMate;

// A provider-authenticated *current* compose surface. Conversation and editor
// are opaque lifetime IDs, not a window title, visible name, HWND or caret.
internal sealed record ComposeIdentity(string AccountSession,string ConversationSession,string Editor);
internal enum ComposeEvidence { Unknown, WindowOnly, AuthoritativeEditor }

internal sealed record ComposeSnapshot(ComposeIdentity Identity,IntPtr Window,int ProcessId,long Revision,
    bool Current,bool Focused,bool Allowed,string? Draft,int? PendingAttachments,ComposeEvidence Evidence=ComposeEvidence.Unknown)
{
    internal bool Ready(TargetWindow target) =>
        Evidence==ComposeEvidence.AuthoritativeEditor &&
        Current && Focused && Allowed && Window!=IntPtr.Zero && Window==target.Handle &&
        ProcessId>0 && ProcessId==target.ProcessId && Revision>=0 &&
        !string.IsNullOrWhiteSpace(Identity.AccountSession) &&
        !string.IsNullOrWhiteSpace(Identity.ConversationSession) && !string.IsNullOrWhiteSpace(Identity.Editor) &&
        Draft!=null && PendingAttachments==0;
}

internal enum ComposeDispatch { NotSent, Accepted, Unknown }
internal sealed record ComposeReceipt(Guid Operation,ComposeIdentity Identity,ComposeDispatch Dispatch);

// Capabilities are supplied only by a trusted, recipient-bound provider (or
// by the app-owned local fixture). These two methods must compare the whole
// expected revision and recheck current() at the point of mutation in the
// provider. Rejected operations must not touch a changed draft. Inspect() must
// never move focus or discover/select a different conversation.
internal interface IComposePort
{
    ComposeSnapshot? Inspect(TargetWindow target);
    Task<ComposeSnapshot?> PrefillIfCurrent(TargetWindow target,ComposeSnapshot initial,string text,Func<bool> current);
    Task<ComposeReceipt> SubmitIfCurrent(TargetWindow target,ComposeSnapshot staged,Guid operation,Func<bool> current);
}

internal static class ComposeTransactions
{
    // The shared text staging path serves both confirmed fill-only and direct
    // send. Send tightens the initial rule to an entirely empty compose box.
    internal static async Task<ComposeSnapshot?> Prefill(IComposePort port,TargetWindow target,
        ComposeSnapshot initial,string text,Func<bool> current,bool emptyOnly)
    {
        if (!initial.Ready(target) || string.IsNullOrWhiteSpace(text) ||
            (emptyOnly && initial.Draft!=string.Empty) || !current() ||
            port.Inspect(target)!=initial || !current()) return null;
        var staged=await port.PrefillIfCurrent(target,initial,text,current);
        if (staged==null || !current() || !staged.Ready(target) || staged.Identity!=initial.Identity ||
            staged.Revision<=initial.Revision || !DeliveryWorkflow.ExactDraft(staged.Draft,initial.Draft+text))
            return null;
        // Do not treat an accepted write or even the returned snapshot as
        // readback. Require the exact provider state still present.
        return port.Inspect(target)==staged && current() ? staged : null;
    }

    internal static async Task<ComposeDispatch> Send(IComposePort port,TargetWindow target,ComposeSnapshot initial,
        string text,Func<bool> current)
    {
        ComposeSnapshot? staged;
        try { staged=await Prefill(port,target,initial,text,current,emptyOnly:true); }
        catch { return ComposeDispatch.NotSent; } // No submit was requested; staged content may still exist.
        if (staged==null) return ComposeDispatch.NotSent;
        if (!current()) return ComposeDispatch.NotSent;
        var operation=Guid.NewGuid();
        try
        {
            // Exactly one call. Never retry a timeout, mismatched receipt,
            // consumed click or reentrant UI event.
            var receipt=await port.SubmitIfCurrent(target,staged,operation,current);
            return receipt.Operation==operation && receipt.Identity==staged.Identity ? receipt.Dispatch : ComposeDispatch.Unknown;
        }
        catch { return ComposeDispatch.Unknown; }
    }
}
