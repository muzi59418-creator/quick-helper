using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace ReplyMate;

internal sealed partial class WeChatDraftQa
{
    // After a paste, a real inline image can move the insertion point and
    // increase its height beyond the narrow starting caret witness box.
    bool MixedContinuationCaret(nint editor,bool ordinaryArrow=false,Point? nearPress=null)
    {
        if (editor==0 || EditorOwner()!=editor || !SameHeader()) return false;
        int y=590+composerOffset;
        var area=new Rectangle((ordinaryArrow?305:310)+composerShift,y,rect.Width-339-composerShift,Math.Min(176,rect.Height-y-65));
        if (area.Width is <300 or >WeChatMixedCaret.MaxBand || area.Height<64 || !OwnPane(area)) return false;
        bool found=Capture(area.X,area.Y,area.Width,area.Height,WeChatMixedCaret.HasVisibleCaret,false);
        if (!found && nearPress is {} hint &&
            WeChatMixedCaret.NearPressArea(area,hint.X,hint.Y) is {} near && OwnPane(near))
        {
            // Same bounded/unique caret test. A recent physical click in the
            // owned pane can resolve unrelated green shapes elsewhere, but
            // never turns a pointer into focus or changes existing content.
            found=Capture(near.X,near.Y,near.Width,near.Height,WeChatMixedCaret.HasVisibleCaret,false);
        }
        return found && Current() && EditorOwner()==editor;
    }
}

internal static class WeChatMixedCaret
{
    // The verified control, not the old 805px window, bounds continuations.
    internal const int MaxBand=WeChatComposerLayout.MaxFrameWidth-WeChatComposerLayout.MinStart-34;
    internal static Rectangle? NearPressArea(Rectangle owned,int x,int y)
    {
        if (!owned.Contains(x,y)) return null;
        var clip=Rectangle.Intersect(owned,new Rectangle(x-45,y-25,91,51));
        return clip.Width>=32 && clip.Height>=32 ? clip : null;
    }
    internal static bool HasVisibleCaret(Bitmap image) => ReadCaret(image,MaxBand,176);
    internal static bool HasTextTailCaret(Bitmap image) => ReadCaret(image,MaxBand+10,ArrowTextCue.MaxHeight);
    static bool ReadCaret(Bitmap image,int maxWidth,int maxHeight)
    {
        int width=image.Width,height=image.Height;
        if(width<32 || width>maxWidth || height<32 || height>maxHeight) return false;
        var pixels=new int[width*height];
        try
        {
            var bitmap=image.LockBits(new(0,0,width,height),ImageLockMode.ReadOnly,PixelFormat.Format32bppArgb);
            try
            {
                if(bitmap.Stride!=4*width) return false;
                Marshal.Copy(bitmap.Scan0,pixels,0,pixels.Length);
            }
            finally{image.UnlockBits(bitmap);}
            return FindCaret(pixels,width,height,maxWidth,maxHeight);
        }
        finally {Array.Clear(pixels);}
    }

    static bool Green(int color)
    {
        int r=(byte)(color>>16),g=(byte)(color>>8),b=(byte)color;
        return r<=55 && g is >=140 and <=220 && b is >=52 and <=150 && g-r>=85 && g-b>=50;
    }
    static bool Paper(int color)
    {
        int r=(byte)(color>>16),g=(byte)(color>>8),b=(byte)color;
        return Math.Min(r,Math.Min(g,b))>=221 && Math.Max(r,Math.Max(g,b))-Math.Min(r,Math.Min(g,b))<=18;
    }
    internal static bool HasVisibleCaret(int[] pixels,int width,int height) =>
        FindCaret(pixels,width,height,MaxBand,176);
    internal static bool HasTextTailCaret(int[] pixels,int width,int height) =>
        FindCaret(pixels,width,height,MaxBand+10,ArrowTextCue.MaxHeight);
    static bool FindCaret(int[] pixels,int width,int height,int maxWidth,int maxHeight)
    {
        if(width<32 || width>maxWidth || height<32 || height>maxHeight || pixels.Length!=width*height) return false;
        int runs=0;
        bool Edge(int x,int y)
        {
            int offset=y*width+x;
            return Green(pixels[offset]) && Paper(pixels[offset+1]) && Paper(pixels[offset+2]) &&
                Paper(pixels[offset+3]);
        }
        for(int x=3;x<width-5;x++)
        {
            int run=0;
            for(int y=1;y<=height;y++)
            {
                if(y<height && Edge(x,y)){run++;continue;}
                if(run is >=12 and <=162)
                {
                    int from=y-run, narrow=0;
                    for(int i=from;i<y;i++)
                    {
                        if(!Green(pixels[i*width+x-3])) narrow++;
                    }
                    // Reject green filled blocks and ambiguity, including
                    // back-to-back candidate lines disconnected by content.
                    if(narrow==run && ++runs>1) return false;
                }
                run=0;
            }
        }
        return runs==1;
    }
}
