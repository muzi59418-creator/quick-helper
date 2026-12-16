using System;
using System.Buffers;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;

namespace ReplyMate;

internal sealed partial class WeChatDraftQa
{
    // A bounded, coarse rendering of the clicked asset, never a screenshot
    // or OCR. White/sparse cards can lack a visible connected perimeter.
    internal sealed class PictureSource
    {
        const int Columns=20, Rows=14, PreviewMax=200;
        readonly int nativeWidth,nativeHeight;
        readonly Cell[] cells;
        readonly int strong;
        Rectangle preferred;
        readonly record struct Cell(int X,int Y,int R,int G,int B,bool Strong);
        internal sealed record Match(PictureSource Source,Rectangle Box)
        {
            internal bool Same(Match? other)=>other!=null && ReferenceEquals(Source,other.Source) &&
                Math.Abs(Box.Left-other.Box.Left)<=2 && Math.Abs(Box.Top-other.Box.Top)<=2 &&
                Math.Abs(Box.Right-other.Box.Right)<=2 && Math.Abs(Box.Bottom-other.Box.Bottom)<=2;
        }
        PictureSource(int width,int height,Cell[] cells,int strong)
        { nativeWidth=width; nativeHeight=height; this.cells=cells; this.strong=strong; }

        internal static PictureSource? FromPng(byte[] png)
        {
            try
            {
                using var stream=new MemoryStream(png,writable:false);
                using var asset=new Bitmap(stream);
                if ((long)asset.Width*asset.Height>12_000_000 || Math.Min(asset.Width,asset.Height)<24) return null;
                using var thumbnail=new Bitmap(Columns,Rows,PixelFormat.Format32bppArgb);
                using(var gfx=Graphics.FromImage(thumbnail))
                {
                    gfx.Clear(Color.White);
                    gfx.InterpolationMode=InterpolationMode.HighQualityBilinear;
                    gfx.PixelOffsetMode=PixelOffsetMode.HighQuality;
                    gfx.DrawImage(asset,new Rectangle(0,0,Columns,Rows),0,0,asset.Width,asset.Height,GraphicsUnit.Pixel);
                }
                var picked=new List<Cell>(); var rest=new List<Cell>();
                int upper=0,lower=0,left=0,right=0;
                for(int y=0;y<Rows;++y)
                    for(int x=0;x<Columns;++x)
                    {
                        var p=thumbnail.GetPixel(x,y);
                        int lo=Math.Min(p.R,Math.Min(p.G,p.B)),hi=Math.Max(p.R,Math.Max(p.G,p.B));
                        bool ink=lo<=212 || hi-lo>=24;
                        // Near-white page tones can differ with the editor focus.
                        var cell=lo>=235 && hi-lo<=12 ? new Cell(x,y,255,255,255,false) : new Cell(x,y,p.R,p.G,p.B,ink);
                        if (ink)
                        {
                            if(y<Rows/2) upper++; else lower++;
                            if(x<Columns/2) left++; else right++;
                            picked.Add(cell);
                        }
                        else rest.Add(cell);
                    }
                if (picked.Count<12 || upper<3 || lower<3 || left<3 || right<3) return null;
                int count=picked.Count;
                // Screen prospective rectangles on independent high-contrast
                // cells first; never match from one large color patch alone.
                picked.Sort((a,b)=>Math.Min(a.R,Math.Min(a.G,a.B)).CompareTo(Math.Min(b.R,Math.Min(b.G,b.B))));
                picked.AddRange(rest);
                return new(asset.Width,asset.Height,picked.ToArray(),count);
            }
            catch (Exception e) when (e is ArgumentException or OutOfMemoryException or ExternalException or IOException)
            { return null; }
        }

        internal Match? Find(int[] pixels,int width,int height)
        {
            double fit=Math.Min(1d,PreviewMax/(double)Math.Max(nativeWidth,nativeHeight));
            int nominalW=(int)Math.Round(nativeWidth*fit),nominalH=(int)Math.Round(nativeHeight*fit);
            if(nominalW<36 || nominalH<28 || nominalH>height+2 || nominalW>=width) return null;
            // Only the first known composer slot, not chat history or another
            // thumbnail elsewhere. Integral color sums compare whole tiles.
            const int xLimit=39,yLimit=24;
            int span=width+1,length=(height+1)*span;
            var data=ArrayPool<int>.Shared.Rent(length*3);
            try
            {
                Array.Clear(data,0,length*3);
                for(int y=0;y<height;++y)
                {
                    int r=0,g=0,b=0,now=(y+1)*span,prev=y*span;
                    for(int x=0;x<width;++x)
                    {
                        int pixel=pixels[y*width+x];
                        r+=(byte)(pixel>>16); g+=(byte)(pixel>>8); b+=(byte)pixel;
                        int at=now+x+1, above=prev+x+1;
                        data[at]=r+data[above]; data[length+at]=g+data[length+above];
                        data[2*length+at]=b+data[2*length+above];
                    }
                }

                int Score(Rectangle rect,int limit)
                {
                    int total=0,strongTotal=0,inliers=0,verified=0;
                    foreach(var c in cells)
                    {
                        int x=rect.Left+rect.Width*c.X/Columns, farX=rect.Left+rect.Width*(c.X+1)/Columns;
                        int y=rect.Top+rect.Height*c.Y/Rows, farY=rect.Top+rect.Height*(c.Y+1)/Rows;
                        int top=y*span,bot=farY*span,n=(farX-x)*(farY-y);
                        int Avg(int offset)=>
                            (data[offset+bot+farX]-data[offset+top+farX]-data[offset+bot+x]+data[offset+top+x])/n;
                        int distance=Math.Abs(Avg(0)-c.R)+Math.Abs(Avg(length)-c.G)+Math.Abs(Avg(length*2)-c.B);
                        if(c.Strong)
                        {
                            verified++; strongTotal+=distance;
                            if(distance<=72) inliers++;
                            if(verified-inliers>strong/5 || strongTotal>72*strong) return int.MaxValue;
                        }
                        total+=distance;
                        if(total>limit) return int.MaxValue;
                    }
                    return inliers*5>=strong*4 && strongTotal<=60*strong ? total : int.MaxValue;
                }

                Rectangle best=Rectangle.Empty;
                int bestScore=31*cells.Length;
                // Subsequent checkpoints are of one stable, already found
                // native card. Do not search for a new slot or replay it.
                if(!preferred.IsEmpty)
                    return preferred.Right<=width && preferred.Bottom<=height &&
                        Score(preferred,bestScore)!=int.MaxValue &&
                        PictureMark.OutsideClear(pixels,width,height,preferred) ? new(this,preferred) : null;
                // Measured native thumbnail cap is 200 in this verified app.
                // Permit thumbnail rounding/1-2 px frame inset rather than
                // weakening identity across arbitrary geometry.
                for(int w=nominalW-2;w<=nominalW+2;++w)
                    for(int h=nominalH-2;h<=nominalH+2;++h)
                        for(int y=0;y<=Math.Min(yLimit,height-h);++y)
                            for(int x=0;x<=Math.Min(xLimit,width-w);++x)
                            {
                                var area=new Rectangle(x,y,w,h);
                                int score=Score(area,bestScore-1);
                                if(score>=bestScore || !PictureMark.OutsideClear(pixels,width,height,area)) continue;
                                bestScore=score; best=area;
                            }
                if(best.IsEmpty) return null;
                preferred=best;
                return new(this,best);
            }
            finally { ArrayPool<int>.Shared.Return(data,clearArray:true); }
        }
    }
}
