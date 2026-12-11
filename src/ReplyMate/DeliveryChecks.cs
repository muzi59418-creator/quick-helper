using System;
using System.Linq;
using System.Threading.Tasks;

namespace ReplyMate;
public static class DeliveryChecks
{
    public static void EnsureClipboardUnchanged(uint prepared, uint current)
    {
        if (prepared == 0 || current != prepared)
            throw new InvalidOperationException("剪贴板内容发生变化或无法核对，已停止填入。请重新操作。");
    }

    public static void EnsureClipboardText(string expected, string? actual)
    {
        if (!string.Equals(expected, actual, StringComparison.Ordinal))
            throw new InvalidOperationException("剪贴板内容发生变化，已停止填入。请重新操作。");
    }

    public static bool CanFillPart(Entry? entry, bool hasTarget, bool hasComposer) =>
        entry != null && entry.DeletedAt == null && hasTarget && hasComposer;

    public static bool CanFillEntry(Entry? entry, bool hasTarget, bool hasComposer) =>
        CanFillPart(entry, hasTarget, hasComposer) &&
        (entry!.Parts.Count <= 1 || entry.Parts.All(part => part.Kind == "text"));
}

public sealed class DeliveryFixture
{
    public bool Available = true, Foreground = true, Focused = true, Readable = true;
    public bool CanActivateTarget = true;
    public string Draft = "", ClipboardText = "测试回复", Replacement = "";
    public bool RejectPaste, HasPendingAttachments;
    public int PasteCount, SendCount, ReadCount, FocusChecks, ActivationCount;
    public Action<DeliveryFixture>? OnRead, OnFocusCheck, OnActivate;
    public Func<Task> PrepareClipboard = () => Task.CompletedTask;
    public Action VerifyClipboard = () => { };
    public DeliveryPort Port() => new() {
        Available = () => Available,
        CanActivateTarget = () => CanActivateTarget,
        PrepareClipboard = PrepareClipboard,
        VerifyClipboard = VerifyClipboard,
        Foreground = () => Foreground,
        ActivateTarget = () => { ActivationCount++; OnActivate?.Invoke(this); return Task.CompletedTask; },
        InputFocused = () => { FocusChecks++; OnFocusCheck?.Invoke(this); return Task.FromResult(Focused); },
        ReadDraft = () => { ReadCount++; OnRead?.Invoke(this); return Task.FromResult(Readable ? (string?)Draft : null); },
        HasPendingAttachments = () => HasPendingAttachments,
        PasteAtEnd = () => { PasteCount++; if (!RejectPaste) Draft += Replacement.Length > 0 ? Replacement : ClipboardText; },
        Send = () => { SendCount++; Draft = ""; },
        Delay = _ => Task.CompletedTask
    };
    public bool Deliver(bool send = true) => DeliveryWorkflow.Execute(Port(),ClipboardText,send).GetAwaiter().GetResult();
}
