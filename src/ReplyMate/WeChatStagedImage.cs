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
            byte[] source,ImageCue? current,long now)
        {
            if (window!=Window || process!=Process || title==null || !Title.AsSpan().SequenceEqual(title) ||
                !Source.AsSpan().SequenceEqual(source)) return ImageAction.Paste;
            // The previous paste is gone (e.g. manually sent). Allow a new
            // paste, but never infer that a different visible draft is ours.
            if (current is { Empty:true }) return ImageAction.Paste;
            if (Requested || now-Created is <0 or >60_000 || editor==0 || editor!=Editor || !bounds.Equals(Bounds) ||
                Before==null || After==null || current==null || !Before.Empty || After.Empty ||
                !After.Same(current)) return ImageAction.Stop;
            return ImageAction.UseExisting;
        }
    }

    internal sealed record ImageCue(byte[] Hash,bool Empty)
    {
        internal bool Same(ImageCue? other)=>other!=null && CryptographicOperations.FixedTimeEquals(Hash,other.Hash);
        internal static ImageCue FromPixels(int[] pixels,int width,int height)
        {
            // Normalize just a thin blinking insertion bar against its paper
            // on the right. Image color changes (including greens) must not
            // disappear as they would with the coarser change-only ink cue.
            static bool Green(int p)=> (byte)(p>>16)<=55 && (byte)(p>>8) is >=140 and <=220 &&
                (byte)p is >=52 and <=150 && (byte)(p>>8)-(byte)p>=50;
            static bool Paper(int p)=> Math.Min((byte)(p>>16),Math.Min((byte)(p>>8),(byte)p))>=221;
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
            bool empty=Array.TrueForAll(pixels,p=>p==pixels[0] && Paper(p));
            return new(SHA256.HashData(MemoryMarshal.AsBytes(pixels.AsSpan())),empty);
        }
    }

    ImageCue? CurrentImage()
    {
        int y=590+composerOffset;
        var area=new Rectangle(305,y,rect.Width-329,Math.Min(176,rect.Height-y-65));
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
                return ImageCue.FromPixels(pixels,image.Width,image.Height);
            }
            finally { Array.Clear(pixels); }
        },null);
    }
}
