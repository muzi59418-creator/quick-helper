using System;
using System.Drawing;
using System.Security.Cryptography;

namespace ReplyMate;

internal sealed partial class WeChatDraftQa
{
    // Long wrapped plaintext can scroll the caret below y+176. Observe only
    // the live horizontal composer span above the toolbar, not a fixed 805px
    // profile or content in chat history.
    bool ArrowTextTailCaret(nint editor)
    {
        if (editor==0 || EditorOwner()!=editor || !SameHeader()) return false;
        var pane=ArrowTextCue.Area(rect.Width,rect.Height,590+composerOffset,composerShift);
        return !pane.IsEmpty && OwnPane(pane) &&
            Capture(pane.X,pane.Y,pane.Width,pane.Height,WeChatMixedCaret.HasTextTailCaret,false) &&
            Current() && EditorOwner()==editor;
    }
}

internal sealed class ArrowTextCue(byte[] before)
{
    internal const int MaxHeight=300;
    internal static Rectangle Area(int width,int height,int y,int shift=0)
    {
        // Twelve extra pixels below the old cap, stopping before the toolbar
        // in the short profiles and preserving an inset from the pane divider.
        int left=shift==0 && width is >=791 and <=793 && height is >=943 and <=945 ? 320 : 313+shift;
        int h=Math.Min(MaxHeight,height-y-52);
        if (width is <WeChatComposerLayout.MinFrameWidth or >WeChatComposerLayout.MaxFrameWidth ||
            y<height-355 || y<0 || h<64)
            return Rectangle.Empty;
        return new Rectangle(left,y,width-left-24,h);
    }

    byte[]? last;
    long since;
    internal bool Stable(byte[]? after,long now)
    {
        if (after==null || CryptographicOperations.FixedTimeEquals(before,after))
        { last=null; return false; }
        if (last==null || !CryptographicOperations.FixedTimeEquals(last,after) || now<since)
        { last=after; since=now; return false; }
        return now-since>=40;
    }
}
