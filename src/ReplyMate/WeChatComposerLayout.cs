using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Buffers;
using System.Runtime.InteropServices;

namespace ReplyMate;

internal sealed partial class WeChatDraftQa
{
    // Measure only the visible Weixin surface, with native window ownership
    // and geometry checked on both sides of the scrape. Sidebar foreground is
    // permitted only by its own verified activation bridge.
    static WeChatComposerLayout.Profile? ResolvePersonalComposerLayout(nint hwnd,DesktopLink.Rect bounds,bool preview,
        Func<bool>? visibleFromPanel=null)
    {
        bool StillCurrent() => (visibleFromPanel?.Invoke() ?? (DesktopLink.GetForegroundWindow()==hwnd)) &&
            DesktopLink.GetDpiForWindow(hwnd)==96 && DesktopLink.GetWindowRect(hwnd,out var live) && live.Equals(bounds);
        if (!StillCurrent()) return null;
        var known=PersonalComposerOffset(bounds.Width,bounds.Height,preview);
        if (!preview) return known is int fixedOffset ? new(fixedOffset,0) : null;
        var area=WeChatComposerLayout.LiveProbe(bounds.Width,bounds.Height);
        if (area.IsEmpty) return null;
        bool PointOwned(int x,int y) => GetAncestor(WindowFromPoint(new Point{X=bounds.Left+x,Y=bounds.Top+y}),2)==hwnd;
        bool Owned()
        {
            foreach (int x in new[]{area.Left,area.Left+area.Width/2,area.Right-1})
            foreach (int y in new[]{area.Top,area.Top+area.Height/2,area.Bottom-1})
                if (!PointOwned(x,y)) return false;
            return StillCurrent();
        }
        if (!Owned()) return null;
        var measured=CaptureAbsolute(bounds.Left+area.Left,bounds.Top+area.Top,area.Width,area.Height,
            image=>WeChatComposerLayout.Measure(image,area),null);
        if (!Owned()) return null;
        if (measured!=null) return measured;
        return known is int legacy ? new(legacy,0) : null;
    }
}

internal static class WeChatComposerLayout
{
    internal const int MinFrameWidth=650,MaxFrameWidth=1450;
    internal const int ProbeLeft=260,LegacyLeft=305,MinStart=282,MaxStart=545,MaxIdleWidth=MaxFrameWidth-MinStart-10;
    internal readonly record struct Profile(int Offset,int Shift);
    internal static Rectangle LiveProbe(int width,int height)
    {
        if (width is <MinFrameWidth or >MaxFrameWidth || height is <680 or >1300) return Rectangle.Empty;
        // Includes potential pane seams and part of the typing surface, not
        // the lower button row. A seam may move with the session list.
        return new(ProbeLeft,height-352,Math.Min(width-105,725)-ProbeLeft,233);
    }

    internal static Profile? Measure(Bitmap image,Rectangle area)
    {
        var pixels=ArrayPool<int>.Shared.Rent(image.Width*image.Height);
        try
        {
            var bits=image.LockBits(new(0,0,image.Width,image.Height),ImageLockMode.ReadOnly,PixelFormat.Format32bppArgb);
            try
            {
                if (bits.Stride!=4*image.Width) return null;
                Marshal.Copy(bits.Scan0,pixels,0,image.Width*image.Height);
            }
            finally {image.UnlockBits(bits);}
            return Measure(area,(x,y)=>pixels[y*image.Width+x]);
        }
        finally {ArrayPool<int>.Shared.Return(pixels,clearArray:true);}
    }

    internal static Profile? Measure(Rectangle area,Func<int,int,int> pixel)
    {
        int w=area.Width,h=area.Height;
        if (area.Left!=ProbeLeft || w<275 || h!=233) return null;
        bool Top(int x,int y)
        {
            var edge=Neutral(pixel(x,y));
            var above=Neutral(pixel(x,y-3)); var below=Neutral(pixel(x,y+5));
            return edge is >=196 and <=237 && above>=235 && below>=235 &&
                above-edge>=7 && below-edge>=7;
        }
        bool Side(int x,int y)
        {
            var edge=Neutral(pixel(x,y));
            var inside=Neutral(pixel(x+5,y));
            return edge is >=196 and <=237 && inside>=238 && inside-edge>=7;
        }
        Point? found=null;
        for(int y=4;y<h-65;y++)
        for(int x=6;x<w-156;x+=4)
        {
            if (!Top(x+8,y) || !Top(x+72,y) || !Top(x+144,y)) continue;
            // Rounded corners turn down before the top becomes horizontal.
            int corner=-1;
            for (int sx=Math.Max(4,x-10);sx<=x+3;sx++)
            {
                int points=0;
                if(Side(sx,y+13)) points++; if(Side(sx,y+22)) points++; if(Side(sx,y+32)) points++;
                if(Side(sx,y+42)) points++; if(Side(sx,y+55)) points++;
                if(points<4) continue;
                if(corner>=0 && sx-corner>2) { corner=-1; break; }
                if(corner<0) corner=sx;
            }
            if(corner<0) continue;
            int count=0;
            for(int dx=9;dx<=145;dx+=8) if(Top(corner+dx,y)) count++;
            if(count<16) continue;
            if(found is {} prior && (Math.Abs(corner-prior.X)>2 || Math.Abs(y-prior.Y)>2)) return null;
            found ??= new(corner,y);
        }
        if(found is not {} hit) return null;
        int start=area.Left+hit.X-11;
        if (start is <MinStart or >MaxStart) return null;
        return new(area.Top+hit.Y+5-590,start-LegacyLeft);
    }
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
