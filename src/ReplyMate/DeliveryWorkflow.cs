using System;
using System.Threading.Tasks;

namespace ReplyMate;
public sealed class DeliveryPort
{
    public required Func<bool> Available { get; init; }
    public required Func<bool> CanActivateTarget { get; init; }
    public required Func<Task> PrepareClipboard { get; init; }
    public required Action VerifyClipboard { get; init; }
    public required Func<bool> Foreground { get; init; }
    public required Func<Task> ActivateTarget { get; init; }
    public required Func<Task<bool>> InputFocused { get; init; }
    public required Func<Task<string?>> ReadDraft { get; init; }
    public required Func<bool> HasPendingAttachments { get; init; }
    public required Action PasteAtEnd { get; init; }
    public required Action Send { get; init; }
    public Func<int,Task> Delay { get; init; } = Task.Delay;
}
public static class DeliveryWorkflow
{
    public static async Task<bool> Execute(DeliveryPort port, string? expectedText, bool send)
    {
        if (send && string.IsNullOrWhiteSpace(expectedText))
            throw new InvalidOperationException("只允许直接发送非空纯文字。");
        RequireTarget(port);
        await port.ActivateTarget();
        await port.Delay(180);
        await RequireFocus(port,"原聊天输入框没有恢复焦点。请先点击正确的输入框，再重新填入。");
        await port.PrepareClipboard();
        RequireTarget(port);

        const string focusChanged = "输入焦点发生变化，已停止填入。";
        string? originalDraft = null;
        if (send || expectedText != null)
        {
            await RequireFocus(port, focusChanged);
            originalDraft = await port.ReadDraft();
        }
        if (send)
        {
            if (originalDraft == null) throw new InvalidOperationException("无法确认当前草稿，请先填入检查，再手动发送。");
            if (originalDraft.Length != 0) throw new InvalidOperationException("聊天框已有草稿，请先处理草稿，或使用“填入”。");
        }
        await RequireFocus(port, focusChanged);
        if (send && port.HasPendingAttachments()) throw new InvalidOperationException("聊天框已有待发送附件，请在聊天窗口检查。");
        port.VerifyClipboard();
        port.PasteAtEnd();
        await port.Delay(220);
        if (!send)
        {
            // Files and editors without readable text cannot confirm delivery. Never report
            // verified success merely because the operating system accepted the key input.
            if (expectedText == null || originalDraft == null) return false;
            var filled = await port.ReadDraft();
            if (filled == null) return false;
            if (NormalizeDraft(filled) != NormalizeDraft(originalDraft + expectedText))
                throw new InvalidOperationException("填入后的内容与预期不一致。请检查聊天框；不要重复点击，以免重复追加。");
            return true;
        }
        var pasted = await port.ReadDraft();
        if (!ExactDraft(pasted,expectedText)) throw new InvalidOperationException("未确认完整内容已填入，因此没有按发送键。请在聊天框检查。");
        // Check after asynchronous draft reading. A foreground check before the await is insufficient.
        await RequireFocus(port,"内容已填入，但焦点变化，未自动发送。请检查聊天框。");
        if (port.HasPendingAttachments()) throw new InvalidOperationException("聊天框出现待发送附件，未自动发送。请检查聊天框。");
        port.Send();
        return true;
    }
    // A display-only text provider can add a final line ending. Never trim that ambiguity for sending.
    internal static bool ExactDraft(string? actual, string? expected) =>
        actual != null && !string.IsNullOrWhiteSpace(expected) && actual.Replace("\r\n","\n") == expected.Replace("\r\n","\n");
    public static string NormalizeDraft(string text) => text.Replace("\r\n","\n").Replace('\r','\n').TrimEnd('\n');
    static void RequireTarget(DeliveryPort port)
    {
        if (!port.Available()) throw new InvalidOperationException("目标窗口已关闭、最小化或解绑，请重新选择。");
        if (!port.CanActivateTarget()) throw new InvalidOperationException("已切换到其他窗口，本次填入已停止。请在当前会话重新操作。");
    }

    static async Task RequireFocus(DeliveryPort port, string message)
    {
        if (!port.Available() || !port.Foreground() || !await port.InputFocused() ||
            !port.Available() || !port.Foreground())
            throw new InvalidOperationException(message);
    }
}
