using System;
using System.Drawing;

namespace ReplyMate;

internal sealed partial class WeChatDraftQa
{
    // Exact profiles remain the fallback for known light layouts. For a newly
    // sized foreground window, measure its editor border rather than assuming
    // that a screen coordinate still belongs to the composer.
    static int? ResolvePersonalComposerOffset(nint hwnd,DesktopLink.Rect bounds,bool preview)
    {
        if (PersonalComposerOffset(bounds.Width,bounds.Height,preview) is int known) return known;
        if (!preview || bounds.Width is <WeChatComposerLayout.MinFrameWidth or >WeChatComposerLayout.MaxFrameWidth || bounds.Height is <680 or >1300 ||
            DesktopLink.GetForegroundWindow()!=hwnd || DesktopLink.GetDpiForWindow(hwnd)!=96)
            return null;
        const int left=349,width=92;
        int top=bounds.Height-352,height=205;
        bool Owned(int x,int y)
        {
            var at=WindowFromPoint(new Point {X=bounds.Left+x,Y=bounds.Top+y});
            return at!=0 && GetAncestor(at,2)==hwnd;
        }
        if (!(Owned(left,top) && Owned(left+width-1,top) && Owned(left,top+height-1) &&
            Owned(left+width-1,top+height-1))) return null;
        try
        {
            using var bitmap=new Bitmap(width,height);
            using(var g=Graphics.FromImage(bitmap))
                g.CopyFromScreen(bounds.Left+left,bounds.Top+top,0,0,bitmap.Size);
            var border=WeChatComposerLayout.UniqueEditorBorder(width,height,(x,y)=>bitmap.GetPixel(x,y).ToArgb());
            return border is int y && DesktopLink.GetForegroundWindow()==hwnd &&
                DesktopLink.GetWindowRect(hwnd,out var current) && bounds.Equals(current)
                ? top+y+5-590 : null;
        }
        catch (Exception ex) when(ex is ArgumentException or InvalidOperationException or System.Runtime.InteropServices.ExternalException)
        { return null; }
    }
}

internal static class WeChatComposerLayout
{
    internal const int MinFrameWidth=650,MaxFrameWidth=1450;
    // A flat neutral horizontal stroke separating two light fields. Treat
    // ambiguity as unknown; text, photos and theme decorations do not count.
    internal static int? UniqueEditorBorder(int width,int height,Func<int,int,int> pixel)
    {
        if(width<64 || height<20) return null;
        int hit=-1;
        for(int y=4;y<height-7;y++)
        {
            int points=0;
            for(int x=6;x<width-6;x+=8)
            {
                var edge=Neutral(pixel(x,y));
                var above=Neutral(pixel(x,y-3));
                var below=Neutral(pixel(x,y+5));
                if(edge is >=196 and <=234 && above>=235 && below>=235 &&
                    above-edge>=7 && below-edge>=7) points++;
            }
            if(points<(width-13)/8) continue;
            if(hit>=0 && y-hit>2) return null;
            if(hit<0) hit=y;
        }
        return hit<0 ? null : hit;
    }

    static int Neutral(int pixel)
    {
        int r=(byte)(pixel>>16),g=(byte)(pixel>>8),b=(byte)pixel;
        int lo=Math.Min(r,Math.Min(g,b)),hi=Math.Max(r,Math.Max(g,b));
        return hi-lo>7 ? -1 : lo;
    }
}
