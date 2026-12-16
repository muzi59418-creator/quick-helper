namespace ReplyMate;

internal static class FileHelperGuard
{
    internal const string Unavailable="微信直发不可用：无法核验当前会话的输入框和完整草稿（含附件）。\n请核对内容后在微信里手动发送。";
    internal const string Changed="会话、草稿或话术已变化，未发送。请检查输入框。";
    internal const string Uncertain="未能核对发送结果，请先检查当前微信会话，勿重复点击。";
    // This is intentionally not a persisted capability: a library cannot grant itself
    // a live adapter. Only an independently verified endpoint could enable this option.
    internal static IComposePort? VerifiedWindowsEndpoint { get; }
}
