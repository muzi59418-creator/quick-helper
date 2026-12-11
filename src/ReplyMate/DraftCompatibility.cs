using System;

namespace ReplyMate;
internal enum DraftRoute { Blocked, VerifiedComposer, CopyOnly }

internal static class DraftCompatibility
{
    // This fallback never activates a window, moves the caret, pastes or sends.
    internal static DraftRoute For(string? appName, bool hasComposer, bool send = false)
    {
        if (string.IsNullOrEmpty(appName)) return DraftRoute.Blocked;
        if (hasComposer) return DraftRoute.VerifiedComposer;
        return !send && appName == "微信" ? DraftRoute.CopyOnly : DraftRoute.Blocked;
    }

    internal static bool ExternalAttachmentCopyOnly(string? appName, string kind) =>
        (appName is "微信" or "企业微信") && (kind is "image" or "file");

    internal static string CopiedStatus(string kind) => kind switch
    {
        "image" => "图片已复制到剪贴板，未放入微信、未发送。请确认会话后手动粘贴。",
        "file" => "文件已复制到剪贴板，未放入微信、未发送。请确认会话后手动粘贴。",
        _ => "文字已复制到剪贴板，未填入、未发送。切到微信输入框后按 Ctrl+V。"
    };
}
