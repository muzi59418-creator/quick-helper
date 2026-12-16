using System;
using System.Linq;

namespace ReplyMate;

// Never enables live sending or reads from a real reply library.
internal static class WeChatQaSamples
{
    internal const string FirstId = "qa-wechat-double-click-a";
    internal const string SecondId = "qa-wechat-double-click-b";
    internal const string FirstText = "【测试草稿】双击填入样例 A";
    internal const string SecondText = "【测试草稿】双击填入样例 B";
    internal const string ButtonText = "【测试草稿】快捷小助手侧栏一键填入验证";

    // Separate the verified session from the short-lived editor evidence. A draft
    // still requires a new composer click and the same title before every write.
    internal const long VerifiedSessionMs = 30 * 60_000;
    internal static bool VerifiedSessionIsCurrent(long timestamp, long now) =>
        timestamp >= 0 && now >= timestamp && now - timestamp < VerifiedSessionMs;

    internal static bool CanReturnToBoundEditor(bool ownSidebarForeground, long lastEditorAt, long now) =>
        ownSidebarForeground && lastEditorAt >= 0 && now >= lastEditorAt && now - lastEditorAt <= 1000;

    // A timer tick can see WeChat first, then our own sidebar while checking
    // the exact same live binding. This preserves the already-measured lease,
    // identical to a tick that sees the sidebar on its first sample.
    internal static bool CanParkFreshProofOnOwnSidebar(nint before,nint failed,nint after,nint bound,nint sidebar,
        bool sameWindowAtFailure,bool sameLiveBinding,bool ownVisibleSidebar,long lastEditorAt,long now) =>
        before==bound && bound!=0 && bound!=sidebar && sidebar!=0 && failed==sidebar && after==sidebar &&
        sameWindowAtFailure && sameLiveBinding && ownVisibleSidebar && CanReturnToBoundEditor(true,lastEditorAt,now);

    // Measured against the client coordinates of the isolated 96-dpi enterprise
    // test window. Unknown geometries remain blocked until separately tested.
    internal static bool WeComLayoutSupported(int width,int height) =>
        Math.Abs(width-1130) <= 30 && Math.Abs(height-930) <= 30;
    internal static bool WeComPointerInComposer(int x,int y) =>
        x >= 431 && x < 1080 && y >= 706 && y < 870;
    internal static bool FreshWeComClick(long pressedAt, long now) => pressedAt >= 0 && now >= pressedAt && now - pressedAt <= 750;
    internal static bool WeComComposerCaret(int x,int y,int width,int height) =>
        WeComPointerInComposer(x,y) && width is >= 1 and <= 5 && height is >= 12 and <= 32;

    const string DraftMarker = "【测试草稿】";
    internal static bool CanType(string? text) => text != null &&
        text.Length > DraftMarker.Length && text.Length <= 200 &&
        text.StartsWith(DraftMarker, StringComparison.Ordinal) &&
        !string.IsNullOrWhiteSpace(text[DraftMarker.Length..]) &&
        !text.Any(c => (char.IsControl(c) && c is not ('\r' or '\n' or '\t')) || c is '\u2028' or '\u2029' or '\u202e');
    internal static bool CanUsePreviewText(string? text) => text != null &&
        text.Length is > 0 and <= 5000 && !string.IsNullOrWhiteSpace(text) &&
        !text.Any(c => (char.IsControl(c) && c is not ('\r' or '\n' or '\t')) ||
            c is '\u2028' or '\u2029' or '\u202d' or '\u202e' or >= '\u2066' and <= '\u2069');
    internal static string? PreviewDraft(string action, Entry? row)
    {
        if (action != "fill" || row == null || row.DeletedAt != null || row.Parts.Count == 0 ||
            !row.Parts.All(part => part.Kind == "text")) return null;
        return CanUsePreviewText(row.PlainText) ? row.PlainText : null;
    }
    internal static string? DoubleClickDraft(string action, Entry? row)
    {
        if (action != "fill" || row == null || row.DeletedAt != null ||
            row.Parts.Count != 1 || row.Parts[0].Kind != "text") return null;
        var text = row.Parts[0].Text;
        return CanType(text) ? text : null;
    }
}

// The operating system supplies clickCount; associate it with the same actual row,
// not the currently selected item or a separate button.
internal sealed class WeChatQaGesture
{
    string? firstRow;
    internal bool Observe(string row, int clickCount)
    {
        if (clickCount == 1) { firstRow = row; return false; }
        bool matched = clickCount == 2 && firstRow == row;
        Reset();
        return matched;
    }
    internal void Reset() => firstRow = null;
}
