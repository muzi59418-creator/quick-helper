using System;
using System.Buffers;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace ReplyMate;

// One frame, two witnesses: a focus change can otherwise land between the two
// expensive screen reads. Include the available title beyond its initial
// prefix, reserving space for the changing toolbar at the right hand side.
// Keep no pixels and never persist the digest. Identical visible titles still
// cannot identify a recipient, so this is never a send authorization.
internal sealed record WeChatDraftHeader(bool SearchActive,byte[] Title)
{
    // The verified Weixin search strip is above the session list. A manually
    // sent message can promote its chat to the first row; the green selection
    // starts around local y=88 and is NOT an active search. Leave an inset
    // below the search strip so the first row never participates.
    internal const int X=119,Y=33,SearchWidth=235,SearchBottom=82,Height=SearchBottom-Y,TitleX=311,TitleY=45,
        TitleHeight=28,Toolbar=160,MinTitle=WeChatComposerLayout.MinFrameWidth-TitleX-Toolbar,
        MaxTitle=WeChatComposerLayout.MaxFrameWidth-TitleX-Toolbar;
    internal static int TitleWidth(int frameWidth,int shift=0) => Math.Clamp(frameWidth-TitleX-shift-Toolbar,MinTitle,MaxTitle);
    internal static int Width(int frameWidth,int shift=0) => TitleX+shift-X+TitleWidth(frameWidth,shift);

    internal DraftEvent? Failure(byte[]? expected) => SearchActive ? DraftEvent.RecheckSearch :
        expected==null || !CryptographicOperations.FixedTimeEquals(Title,expected) ? DraftEvent.RecheckTitle : null;

    internal static string? GestureFailure(WeChatDraftHeader? visible,byte[]? expected,bool sameForeground) =>
        visible==null || expected==null ? "操作期间未能确认微信会话标题，请重新选择话术" :
        visible.SearchActive ? "微信搜索仍处于活动状态，请退出搜索后重试" :
        visible.Failure(expected)==DraftEvent.RecheckTitle ? "操作期间微信会话已切换，请重新选择话术" :
        sameForeground ? null : "操作期间微信焦点已变化，请重新选择话术";

    internal static WeChatDraftHeader? Read(Bitmap frame,int shift=0)
    {
        int width=frame.Width, span=width-(TitleX+shift-X);
        if (span is <MinTitle or >MaxTitle || frame.Height!=Height) return null;
        return Sample<WeChatDraftHeader?>(frame,pixels =>
            new(Search(pixels,width),HashTitle(pixels,width,TitleX+shift-X,TitleY-Y,span)),null);
    }

    internal static WeChatDraftHeader? ReadVisibleTitle(Bitmap frame,int shift=0)
    {
        int width=frame.Width, x=TitleX+shift-X, span=width-x;
        if (span is <MinTitle or >MaxTitle || frame.Height!=Height) return null;
        return Sample<WeChatDraftHeader?>(frame,pixels=>
        {
            // Positive title ink, not a blank/loading frame or a washed-out
            // thumbnail. Capture no words and persist no image or value.
            int ink=0,y=TitleY-Y;
            for (int dy=0;dy<TitleHeight;dy++)
                for (int dx=0;dx<Math.Min(span,105);dx++)
                {
                    int p=pixels[(y+dy)*width+x+dx];
                    if ((byte)(p>>16)<130 && (byte)(p>>8)<130 && (byte)p<130) ink++;
                }
            return ink>=18 ? new(Search(pixels,width),HashTitle(pixels,width,x,y,span)) : null;
        },null);
    }

    internal static bool SearchOnly(Bitmap frame) => frame.Width!=SearchWidth || frame.Height!=Height ||
        Sample(frame,pixels => Search(pixels,SearchWidth),true);

    internal static byte[]? TitleOnly(Bitmap frame)
    {
        int span=frame.Width;
        return span is <MinTitle or >MaxTitle || frame.Height!=TitleHeight ?
            null : Sample<byte[]?>(frame,pixels => HashTitle(pixels,span,0,0,span),null);
    }

    static T Sample<T>(Bitmap frame,Func<int[],T> read,T unavailable)
    {
        int w=frame.Width,h=frame.Height;
        // With wider titles this scan exceeds the large object threshold.
        // Rent a scratch buffer and scrub it (including unused capacity).
        int[] pixels=ArrayPool<int>.Shared.Rent(w*h);
        try
        {
            var bits=frame.LockBits(new Rectangle(0,0,w,h),ImageLockMode.ReadOnly,PixelFormat.Format32bppArgb);
            try
            {
                if(bits.Stride!=w*4) return unavailable;
                Marshal.Copy(bits.Scan0,pixels,0,w*h);
            }
            finally { frame.UnlockBits(bits); }
            return read(pixels);
        }
        finally { ArrayPool<int>.Shared.Return(pixels,clearArray:true); }
    }

    static bool Search(int[] pixels,int stride)
    {
        for (int y=0;y<Height;y++)
        {
            int count=0;
            for (int x=0;x<SearchWidth;x++)
            {
                int value=pixels[y*stride+x],r=(byte)(value>>16),g=(byte)(value>>8),b=(byte)value;
                if (g-r>25 && g-b>6 && ++count>=132) return true;
            }
        }
        return false;
    }

    static byte[] HashTitle(int[] pixels,int stride,int x,int y,int span)
    {
        using var digest=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        for(int row=0; row<TitleHeight; ++row)
            digest.AppendData(MemoryMarshal.AsBytes(pixels.AsSpan((row+y)*stride+x,span)));
        return digest.GetHashAndReset();
    }
}
