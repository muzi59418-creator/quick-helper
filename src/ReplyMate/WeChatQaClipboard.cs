using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;

namespace ReplyMate;

// Single verified draft attempt; never sends Enter or retries a dispatched input.
internal static class WeChatQaClipboard
{
    internal static Task<string?> Paste(string text, Func<bool> stillSafe, Func<bool> hasCaret) =>
        WeChatQaSamples.CanType(text)
            ? WriteAndPaste(() => Clipboard.SetText(text), stillSafe, hasCaret)
            : Task.FromResult<string?>("测试文字未核对");

    internal static Task<string?> PastePreviewText(string text, nint sidebar,
        Func<bool> stillSafe, Func<bool> hasCaret, Action usedDirectInput, Action? accepted=null, Action? abandon=null,
        DraftClipboardPermit? permit=null,Action<string>? diagnostic=null,bool reacquiredCaret=false,bool arrow=false,bool freshTextEditor=false)
    {
        if (!WeChatQaSamples.CanUsePreviewText(text)) return Task.FromResult<string?>("话术文字格式不支持自动填入");
        if (!NeedsPreviewPacket(text,arrow))
            return TypeWithoutClipboard(text, stillSafe, hasCaret, usedDirectInput, accepted);
        // Never type separators as keys. Esc, Enter or held modifiers cancel before dispatch.
        return PreviewClipboard.Paste(text, new WinDraftClipboard(sidebar), stillSafe, hasCaret,
            () => ModifierHeld() || DesktopLink.KeyDown(0x1b) || DesktopLink.KeyDown(0x0d),
            () => { DesktopLink.PasteQaText(); accepted?.Invoke(); }, Task.Delay, () => Environment.TickCount64,permit,diagnostic,reacquiredCaret,freshTextEditor);
    }

    static async Task<string?> TypeWithoutClipboard(string text, Func<bool> safe, Func<bool> caret, Action direct, Action? accepted)
    {
        var issue = await TypeWithRichClipboard(text, safe, caret, ModifierHeld, DesktopLink.TypePreviewLine, Task.Delay);
        if (issue == null) { direct(); accepted?.Invoke(); }
        return issue;
    }

    internal static bool Unconfirmed(string? issue) => issue is PartialInput or UnknownInput or
        PreviewClipboard.RestoreIssue or PreviewClipboard.CleanupIssue or PreviewClipboard.ChangedAfterPaste;

    internal static Task<string?> PasteAttachment(DataObject data, Func<bool> stillSafe, Func<bool> hasCaret) =>
        WriteAndPaste(() => Clipboard.SetDataObject(data,true),stillSafe,hasCaret);

    // The native client can reorder surrogate pairs and treats line breaks
    // as actions. Don't partially type, strip or transform unsupported text.
    internal static bool CanTypePreviewLine(string? text) =>
        text != null && WeChatQaSamples.CanUsePreviewText(text) &&
        !text.Any(c => char.IsControl(c) || char.IsSurrogate(c) || c is '\ufffe' or '\uffff');

    // Key packets are delivered as a series of independent character events in
    // Qt. Do not use that series for long direct-send text: a visible prefix
    // could still have hundreds of characters queued behind it. Ctrl+V
    // commits one whole, guarded Unicode text packet in the same editor.
    internal static bool NeedsPreviewPacket(string text,bool arrow) =>
        !CanTypePreviewLine(text) || arrow && text.Length>48;

    static bool ModifierHeld() => DesktopLink.KeyDown(0x10) || DesktopLink.KeyDown(0x11) ||
        DesktopLink.KeyDown(0x12) || DesktopLink.KeyDown(0x5b) || DesktopLink.KeyDown(0x5c);

    internal const string UnknownInput = "未能确认是否填入，请先查看草稿";
    internal const string PartialInput = "未完整输入，请先核对微信草稿";
    internal static async Task<string?> TypeWithRichClipboard(string? text, Func<bool> safe,
        Func<bool> hasCaret, Func<bool> modifierHeld, Func<string,uint> type, Func<int,Task> delay)
    {
        if (text == null) return "剪贴板含非文字内容，已保留";
        if (!CanTypePreviewLine(text)) return "这段文字不能逐字输入，已保留剪贴板";
        for (int i = 0; i < 14; i++)
        {
            if (!safe()) return "微信会话、焦点或剪贴板已变化";
            if (hasCaret())
            {
                if (!safe()) return "输入前会话或剪贴板已变化";
                if (modifierHeld()) return "请松开组合键再试";
                var count = type(text);
                if (count == 0) return "系统未接受文字输入";
                return count == 2 * text.Length ? null : PartialInput;
            }
            await delay(45);
        }
        return "未看到微信消息输入框光标";
    }

    static async Task<string?> WriteAndPaste(Action stage, Func<bool> stillSafe, Func<bool> hasCaret,
        string? previewText = null, Action? usedDirectInput = null, Action? accepted=null, Action? abandon=null)
    {
        if (!stillSafe()) return "测试会话未核对";
        bool dispatchStarted = false;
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
                {
                    if (before != ClipboardAccess.GetClipboardSequenceNumber()) continue;
                    var issue = await TypeWithRichClipboard(previewText,
                        () => stillSafe() && before != 0 && before == ClipboardAccess.GetClipboardSequenceNumber(),
                        hasCaret, ModifierHeld, DesktopLink.TypePreviewLine, Task.Delay);
                    if (issue == null) { usedDirectInput?.Invoke(); accepted?.Invoke(); }
                    return issue;
                }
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
                    if (previewText != null && ModifierHeld()) return "请松开组合键再试";
                    dispatchStarted = true;
                    DesktopLink.PasteQaText();
                    accepted?.Invoke();
                    await Task.Delay(450);
                    return null;
                }
                await Task.Delay(45);
            }
            return "没有看到聊天输入框光标";
        }
        catch (Exception e) when (e is COMException or InvalidOperationException or System.Security.SecurityException)
        {
            // A rejected or partial OS batch is not proof that the draft stayed empty.
            return dispatchStarted ? UnknownInput : "系统剪贴板或输入忙";
        }
        finally
        {
            if (ownSequence is uint s)
                try
                {
                    await ClipboardAccess.Write(() =>
                    {
                        if (ClipboardAccess.GetClipboardSequenceNumber() != s) { abandon?.Invoke(); return; }
                        if (hadText && oldText.Length > 0) Clipboard.SetText(oldText);
                        else Clipboard.Clear();
                    });
                }
                catch (Exception e) when (e is COMException or InvalidOperationException or System.Security.SecurityException) { abandon?.Invoke(); }
        }
    }
}
