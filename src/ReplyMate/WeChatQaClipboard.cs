using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;

namespace ReplyMate;

// Sends one Ctrl+V to the verified draft only; never sends Enter.
internal static class WeChatQaClipboard
{
    internal static Task<string?> Paste(string text, Func<bool> stillSafe, Func<bool> hasCaret) =>
        WeChatQaSamples.CanType(text)
            ? WriteAndPaste(() => Clipboard.SetText(text), stillSafe, hasCaret)
            : Task.FromResult<string?>("测试文字未核对");

    internal static Task<string?> PastePreviewText(string text, Func<bool> stillSafe, Func<bool> hasCaret) =>
        WeChatQaSamples.CanUsePreviewText(text)
            ? WriteAndPaste(() => Clipboard.SetText(text), stillSafe, hasCaret)
            : Task.FromResult<string?>("话术文字格式不支持自动填入");

    internal static Task<string?> PasteAttachment(DataObject data, Func<bool> stillSafe, Func<bool> hasCaret) =>
        WriteAndPaste(() => Clipboard.SetDataObject(data,true),stillSafe,hasCaret);

    static async Task<string?> WriteAndPaste(Action stage, Func<bool> stillSafe, Func<bool> hasCaret)
    {
        if (!stillSafe()) return "测试会话未核对";
        uint? ownSequence = null;
        bool hadText = false;
        string oldText = "";
        try
        {
            uint verifiedSnapshot = 0;
            bool snapshotReady = false;
            // Reading delayed-rendered clipboard text can itself advance the
            // Windows sequence. Re-read, without writing, until the snapshot is
            // stable across the complete read. Rich data is never replaced.
            for (int i = 0; i < 3 && stillSafe(); i++)
            {
                var before = ClipboardAccess.GetClipboardSequenceNumber();
                var existing = Clipboard.GetDataObject();
                var formats = existing?.GetFormats(false) ?? Array.Empty<string>();
                if (formats.Any(f => f != DataFormats.UnicodeText && f != DataFormats.Text &&
                                     f != DataFormats.OemText && f != DataFormats.Locale))
                    return "剪贴板含非文字内容，已保留";
                hadText = formats.Length != 0;
                oldText = hadText ? Clipboard.GetText() : "";
                verifiedSnapshot = ClipboardAccess.GetClipboardSequenceNumber();
                if (verifiedSnapshot != 0 && verifiedSnapshot == before)
                { snapshotReady = true; break; }
            }
            if (!stillSafe()) return "写入前会话焦点或标题未能复核";
            if (!snapshotReady) return "剪贴板内容正在变化，已保留";
            string? stageBlock = null;
            await ClipboardAccess.Write(() =>
            {
                if (!stillSafe())
                { stageBlock = "写入前会话焦点或标题未能复核"; return; }
                if (ClipboardAccess.GetClipboardSequenceNumber() != verifiedSnapshot)
                { stageBlock = "剪贴板已由其他操作更新，已保留"; return; }
                stage();
                ownSequence = ClipboardAccess.GetClipboardSequenceNumber();
            });
            if (ownSequence is not uint pasted) return stageBlock ?? "未能准备剪贴板";
            // A blinking caret may disappear briefly between staging and Ctrl+V.
            // Only the caret can be retried; mismatched session or clipboard cancels immediately.
            for (int i = 0; i < 14; i++)
            {
                if (!stillSafe()) return "微信会话已切换或搜索框已打开";
                if (ClipboardAccess.GetClipboardSequenceNumber() != pasted) return "剪贴板已被其他操作更新";
                if (hasCaret())
                {
                    if (!stillSafe() || ClipboardAccess.GetClipboardSequenceNumber() != pasted)
                        return "写入前复核未通过";
                    DesktopLink.PasteQaText();
                    await Task.Delay(450);
                    return null;
                }
                await Task.Delay(45);
            }
            return "没有看到聊天输入框光标";
        }
        catch (Exception e) when (e is COMException or InvalidOperationException or System.Security.SecurityException)
        {
            return "系统剪贴板或输入忙";
        }
        finally
        {
            if (ownSequence is uint s)
                try
                {
                    await ClipboardAccess.Write(() =>
                    {
                        if (ClipboardAccess.GetClipboardSequenceNumber() != s) return;
                        if (hadText && oldText.Length > 0) Clipboard.SetText(oldText);
                        else Clipboard.Clear();
                    });
                }
                catch (Exception e) when (e is COMException or InvalidOperationException or System.Security.SecurityException) { }
        }
    }
}
