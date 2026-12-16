using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace ReplyMate;

internal sealed partial class WeChatDraftQa
{
    // Proof of the last single-picture paste made by this instance. Only
    // digests are retained, never the original PNG or a composer screenshot.
    StagedImage? stagedImage;

    internal enum ImageAction { Paste, UseExisting, Stop }
    internal sealed record StagedImage(nint Window,int Process,nint Editor,DesktopLink.Rect Bounds,
        byte[] Title,byte[] Source,ImageCue? Before,ImageCue? After,long Created)
    {
        internal bool Requested { get; set; }
        internal ImageAction Decide(nint window,int process,nint editor,DesktopLink.Rect bounds,byte[]? title,
            byte[] source,ImageCue? current,long now,Action<ArrowStage>? diagnostic=null)
        {
            if (window!=Window || process!=Process || title==null || !Title.AsSpan().SequenceEqual(title) ||
                !Source.AsSpan().SequenceEqual(source)) return ImageAction.Paste;
            // The previous paste is gone (e.g. manually sent). Allow a new
            // paste, but never infer that a different visible draft is ours.
            if (current is { Empty:true }) return ImageAction.Paste;
            ImageAction Stop(ArrowStage stage) { diagnostic?.Invoke(stage); return ImageAction.Stop; }
            if (Requested || now-Created is <0 or >300_000) return Stop(ArrowStage.ArrowImageExpired);
            if (editor==0 || editor!=Editor || !bounds.Equals(Bounds)) return Stop(ArrowStage.ArrowImageEditorChanged);
            if (Before==null || !Before.Empty) return Stop(ArrowStage.ArrowImageNoBlankBefore);
            if (After==null || After.Empty) return Stop(ArrowStage.ArrowImageNoCardAfter);
            if (current==null || !After.Same(current)) return Stop(ArrowStage.ArrowImageHashChanged);
            return ImageAction.UseExisting;
        }
    }

    internal sealed record ImageCue(byte[] Hash,bool Empty,int Divider)
    {
        internal bool Same(ImageCue? other)=>other!=null && CryptographicOperations.FixedTimeEquals(Hash,other.Hash);
        internal static ImageCue FromPixels(int[] pixels,int width,int height,int? divider=null)
        {
            // Normalize just a thin blinking insertion bar against its paper
            // on the right. Image color changes (including greens) must not
            // disappear as they would with the coarser change-only ink cue.
            static bool Green(int p)=> (byte)(p>>16)<=55 && (byte)(p>>8) is >=140 and <=220 &&
                (byte)p is >=52 and <=150 && (byte)(p>>8)-(byte)p>=50;
            static bool Paper(int p)
            {
                int r=(byte)(p>>16),g=(byte)(p>>8),b=(byte)p;
                int lo=Math.Min(r,Math.Min(g,b)),hi=Math.Max(r,Math.Max(g,b));
                return lo>=235 && hi-lo<=12;
            }
            // Screen capture's alpha is not compositor content. A neutral
            // white/light-gray paper or a focus-related wash on that paper
            // is not draft ink; preserve all darker or chromatic RGB exactly.
            var left=divider ?? FindDivider(pixels,width,height);
            for (int y=0;y<height;++y)
                for(int x=0;x<width;++x)
                {
                    int i=y*width+x;
                    pixels[i]=x<left || Paper(pixels[i]) ? 0xffffff : pixels[i]&0xffffff;
                }
            for (int x=3;x<width-3;++x)
            {
                int run=0;
                for (int y=0;y<=height;++y)
                {
                    int i=y*width+x;
                    if (y<height && Green(pixels[i]) && !Green(pixels[i-3]) &&
                        Paper(pixels[i+1]) && pixels[i+1]==pixels[i+2] && pixels[i+2]==pixels[i+3])
                    { run++; continue; }
                    if (run is >=12 and <=162)
                        for (int j=i-run*width;j<i;j+=width)
                            for(int k=0;k<3 && Green(pixels[j-k]);k++) pixels[j-k]=pixels[j+1];
                    run=0;
                }
            }
            bool empty=Array.TrueForAll(pixels,p=>p==0xffffff);
            return new(SHA256.HashData(MemoryMarshal.AsBytes(pixels.AsSpan())),empty,left);
        }

        // Find a neutral vertical pane separator continuing from the very top
        // to the very bottom. Its right is a continuous clear paper strip.
        // Never choose a content edge, glyph, or single sampled row. Keep the
        // divider measured from the before-frame for all later comparisons.
        static int FindDivider(int[] pixels,int width,int height)
        {
            static int Neutral(int pixel)
            {
                int r=(byte)(pixel>>16),g=(byte)(pixel>>8),b=(byte)pixel;
                int lo=Math.Min(r,Math.Min(g,b)),hi=Math.Max(r,Math.Max(g,b));
                return hi-lo<=12 ? lo : -1;
            }
            for (int x=Math.Min(width-5,22);x>=0;x--)
            {
                int first=Neutral(pixels[x]);
                if (first is <192 or >234) continue;
                int matches=0;
                for (int y=0;y<height;++y)
                {
                    int i=y*width+x;
                    int edge=Neutral(pixels[i]), inner=Neutral(pixels[i+1]);
                    if (Math.Abs(edge-first)<=5 && inner>=235 && inner-edge>=8 &&
                        Neutral(pixels[i+2])>=235 && Neutral(pixels[i+3])>=235)
                        matches++;
                }
                if (matches*100>=height*97) return x+1;
            }
            return 0;
        }
    }

    internal static Rectangle ImageReceiptArea(int width,int height,int composerY)
    {
        // The measured 792 x 944 Weixin window has a 7 px resize frame.
        // x=305 in the broader caret witness includes the left sidebar
        // divider, whose color varies when the borrowed focus returns.
        // The first actual content is at x~332 in this verified profile.
        // Keep the original left bound in all other window profiles.
        int left=width is >=791 and <=793 && height is >=943 and <=945 ? 320 : 305;
        return new Rectangle(left,composerY,width-left-24,Math.Min(176,height-composerY-65));
    }

    ImageCue? CurrentImage(int? divider=null)
    {
        var area=ImageReceiptArea(rect.Width,rect.Height,590+composerOffset);
        if (area.Width<250 || area.Width>WeChatMixedCaret.MaxBand+10 || area.Height<64 || !OwnPane(area)) return null;
        return Capture<ImageCue?>(area.X,area.Y,area.Width,area.Height,image=>{
            var pixels=new int[image.Width*image.Height];
            try
            {
                var map=image.LockBits(new Rectangle(0,0,image.Width,image.Height),ImageLockMode.ReadOnly,PixelFormat.Format32bppArgb);
                try
                {
                    if (map.Stride!=image.Width*4) return null;
                    Marshal.Copy(map.Scan0,pixels,0,pixels.Length);
                }
                finally { image.UnlockBits(map); }
                return ImageCue.FromPixels(pixels,image.Width,image.Height,divider);
            }
            finally { Array.Clear(pixels); }
        },null);
    }
}
