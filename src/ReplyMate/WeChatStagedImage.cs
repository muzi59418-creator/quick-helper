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
        internal PictureSource? RenderedSource { get; init; }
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
            if (current==null) return Stop(ArrowStage.ArrowImageNoLiveFrame);
            if (!After.Same(current))
            {
                if(After.Picture==null && After.SourceMatch==null) return Stop(ArrowStage.ArrowImageInitialShapeUnknown);
                if(current.Picture==null && current.SourceMatch==null) return Stop(ArrowStage.ArrowImageLiveShapeUnknown);
                if((After.SourceMatch?.Box ?? After.Picture?.Box)!=(current.SourceMatch?.Box ?? current.Picture?.Box))
                return Stop(ArrowStage.ArrowImageCardMoved);
                return Stop(ArrowStage.ArrowImageHashChanged);
            }
            return ImageAction.UseExisting;
        }
    }

    internal sealed record PictureMark(Rectangle Box,byte[] Tiles)
    {
        internal bool Same(PictureMark? other)
        {
            // The same card sits in the same crop. Small render-pipeline
            // color shifts are immaterial; a moved/resized card isn't.
            if (other==null || Box!=other.Box || Tiles.Length!=other.Tiles.Length) return false;
            for(int i=0;i<Tiles.Length;++i) if(Math.Abs(Tiles[i]-other.Tiles[i])>3) return false;
            return true;
        }

        static int R(int p)=>(byte)(p>>16);
        static int G(int p)=>(byte)(p>>8);
        static int B(int p)=>(byte)p;
        internal static bool Ink(int p)
        {
            int lo=Math.Min(R(p),Math.Min(G(p),B(p))),hi=Math.Max(R(p),Math.Max(G(p),B(p)));
            return lo<224 || hi-lo>20;
        }
        static bool InsertionGreen(int p)=>R(p)<151 && G(p)>119 && G(p)-R(p)>54 && G(p)-B(p)>24;

        internal static PictureMark? FromPixels(int[] pixels,int width,int height)
        {
            // Identify one wide cluster of ink, not any lone caret, text
            // mark or scroll thumb. Constrain the entire remaining surface:
            // outside the card only paper and one narrow insertion bar.
            int inkStart=-1,left=-1,right=-1;
            for(int x=0;x<=width;++x)
            {
                int count=0;
                if(x<width) for(int y=0;y<height;++y) if(Ink(pixels[y*width+x])) count++;
                if(count>=16)
                {
                    if(inkStart<0) inkStart=x;
                    continue;
                }
                if(inkStart>=0 && x-inkStart>=36)
                {
                    if(left>=0) return null; // More than one visible card.
                    left=inkStart; right=x;
                }
                inkStart=-1;
            }
            if(left<0) return null;
            int top=-1,bottom=-1,occupied=0;
            for(int y=0;y<height;++y)
            {
                int count=0;
                for(int x=left;x<right;++x) if(Ink(pixels[y*width+x])) count++;
                occupied+=count;
                if(count>=12) { if(top<0) top=y; bottom=y+1; }
            }
            if(top<0 || bottom-top<28 || occupied*2<(right-left)*(bottom-top)) return null;
            var box=Rectangle.FromLTRB(left,top,right,bottom);
            if (!OutsideClear(pixels,width,height,box)) return null;

            // Preserve local color and contrast, not just a single average
            // or a color count. The summaries contain no screenshot pixels.
            const int tile=4;
            int rows=(box.Height-2+tile-1)/tile,cols=(box.Width-2+tile-1)/tile;
            var signature=new byte[rows*cols*4];
            int i=0;
            for(int y=top+1;y<bottom-1;y+=tile)
                for(int x=left+1;x<right-1;x+=tile)
                {
                    int r=0,g=0,b=0,contrast=0,n=0;
                    for(int py=y;py<Math.Min(y+tile,bottom-1);++py)
                        for(int px=x;px<Math.Min(x+tile,right-1);++px)
                        {
                            int p=pixels[py*width+px], q=pixels[py*width+px-1], s=pixels[(py-1)*width+px];
                            r+=R(p); g+=G(p); b+=B(p); n++;
                            contrast+=Math.Abs(R(p)-R(q))+Math.Abs(G(p)-G(q))+Math.Abs(B(p)-B(q))+
                                Math.Abs(R(p)-R(s))+Math.Abs(G(p)-G(s))+Math.Abs(B(p)-B(s));
                        }
                    signature[i++]=(byte)(r/n); signature[i++]=(byte)(g/n); signature[i++]=(byte)(b/n);
                    signature[i++]=(byte)(contrast/(6*n));
                }
            return new(box,signature);
        }

        internal static bool OutsideClear(int[] pixels,int width,int height,Rectangle box)
        {
            int top=box.Top,bottom=box.Bottom,right=box.Right;
            var fringe=box;
            fringe.Inflate(1,1); // one antialiased frame pixel, not a text line
            int gx=-1,ex=-1,gy=height,ey=-1,green=0;
            for(int y=0;y<height;++y)
                for(int x=0;x<width;++x)
                {
                    int p=pixels[y*width+x];
                    if(fringe.Contains(x,y) || !Ink(p)) continue;
                    if(x<right || x>right+11 || y<top-4 || y>bottom+6 || !InsertionGreen(p)) return false;
                    if(gx<0 || x<gx) gx=x;
                    ex=Math.Max(ex,x); gy=Math.Min(gy,y); ey=Math.Max(ey,y); green++;
                }
            int greenHeight=ey-gy+1;
            return green==0 || ex-gx<=2 && greenHeight>=12 && green>=greenHeight*0.85;
        }
    }

    internal sealed record ImageCue(byte[] Hash,bool Empty,int Divider,PictureMark? Picture,PictureSource.Match? SourceMatch)
    {
        internal bool Same(ImageCue? other)=>other!=null &&
            (CryptographicOperations.FixedTimeEquals(Hash,other.Hash) || Picture?.Same(other.Picture)==true ||
             SourceMatch?.Same(other.SourceMatch)==true);
        internal static ImageCue FromPixels(int[] pixels,int width,int height,int? divider=null,PictureSource? source=null)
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
            return new(SHA256.HashData(MemoryMarshal.AsBytes(pixels.AsSpan())),empty,left,
                empty ? null : PictureMark.FromPixels(pixels,width,height),
                empty ? null : source?.Find(pixels,width,height));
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

    ImageCue? CurrentImage(int? divider=null,PictureSource? source=null)
    {
                var area=ImageReceiptArea(rect.Width,rect.Height,590+composerOffset);
        if (composerShift!=0 && !area.IsEmpty)
            area = new Rectangle(area.Left+composerShift,area.Top,area.Width-composerShift,area.Height);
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
                return ImageCue.FromPixels(pixels,image.Width,image.Height,divider,source);
            }
            finally { Array.Clear(pixels); }
        },null);
    }
}
