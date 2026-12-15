using System;
using System.Threading.Tasks;

namespace ReplyMate;

// A recipient-bound operation must check the same peer and draft revision atomically
// when committing. A UI label, screenshot hash, caret or "press Enter" cannot do that.
// No current Windows chat client has demonstrated this contract; the ordinary build
// leaves the endpoint absent. Self-tests inject an in-process implementation only.
internal interface IFileHelperEndpoint
{
    FileHelperProof? Inspect(TargetWindow target);
    Task<bool> CommitIfUnchanged(TargetWindow target,FileHelperProof proof,string text,Func<bool> valid);
}

internal sealed record FileHelperProof(string Account,string Peer,bool IsOfficialSelfHelper,
    IntPtr Window,int ProcessId,string Session,long Revision,bool ComposerFocused,
    bool IsForeground,string? CompleteDraft,int? PendingAttachments)
{
    internal bool Valid(TargetWindow chat) =>
        chat.AppName=="微信" && chat.ProcessName.Equals("Weixin",StringComparison.OrdinalIgnoreCase) &&
        chat.Handle==Window && Window!=IntPtr.Zero && ProcessId>0 && ProcessId==chat.ProcessId &&
        !string.IsNullOrWhiteSpace(Account) && Peer=="filehelper" && IsOfficialSelfHelper &&
        !string.IsNullOrWhiteSpace(Session) && Revision>=0 && ComposerFocused && IsForeground &&
        CompleteDraft==string.Empty && PendingAttachments==0;
}

internal static class FileHelperGuard
{
    internal const string Unavailable="无法核对微信文件传输助手和完整空草稿，未发送。可先点输入框，再双击话术填入。";
    internal const string Changed="收件人、草稿或话术已变化，未发送。请重新核对。";
    internal const string Uncertain="未能核对发送结果，请先检查文件传输助手，勿重复点击。";
    // This is intentionally not a persisted capability: a library cannot grant itself
    // a live adapter. Only an independently verified endpoint could enable this option.
    internal static IFileHelperEndpoint? VerifiedWindowsEndpoint { get; }
}
