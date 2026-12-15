using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace ReplyMate;

// One frame, two witnesses: a focus change can otherwise land between the two
// expensive screen reads. Only the same search band and title as before take
// part in the decision. Keep no pixels and never persist the digest.
internal sealed record WeChatDraftHeader(bool SearchActive,byte[] Title)
{
    internal const int X=119,Y=33,SearchWidth=235,Height=58,TitleX=311,TitleY=45,
        TitleWidth=128,TitleHeight=28,Width=TitleX-X+TitleWidth;

    internal DraftEvent? Failure(byte[]? expected) => SearchActive ? DraftEvent.RecheckSearch :
        expected==null || !CryptographicOperations.FixedTimeEquals(Title,expected) ? DraftEvent.RecheckTitle : null;

    internal static WeChatDraftHeader? Read(Bitmap frame)
    {
        if (frame.Width!=Width || frame.Height!=Height) return null;
        return Sample<WeChatDraftHeader?>(frame,pixels =>
            new(Search(pixels,Width),HashTitle(pixels,Width,TitleX-X,TitleY-Y)),null);
    }

    internal static bool SearchOnly(Bitmap frame) => frame.Width!=SearchWidth || frame.Height!=Height ||
        Sample(frame,pixels => Search(pixels,SearchWidth),true);

    internal static byte[]? TitleOnly(Bitmap frame) => frame.Width!=TitleWidth || frame.Height!=TitleHeight ?
        null : Sample<byte[]?>(frame,pixels => HashTitle(pixels,TitleWidth,0,0),null);

    static T Sample<T>(Bitmap frame,Func<int[],T> read,T unavailable)
    {
        int w=frame.Width,h=frame.Height;
        int[] pixels=new int[w*h];
        try
        {
            var bits=frame.LockBits(new Rectangle(0,0,w,h),ImageLockMode.ReadOnly,PixelFormat.Format32bppArgb);
            try
            {
                if(bits.Stride!=w*4) return unavailable;
                Marshal.Copy(bits.Scan0,pixels,0,pixels.Length);
            }
            finally { frame.UnlockBits(bits); }
            return read(pixels);
        }
        finally { Array.Clear(pixels); }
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

    static byte[] HashTitle(int[] pixels,int stride,int x,int y)
    {
        using var digest=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        for(int row=0; row<TitleHeight; ++row)
            digest.AppendData(MemoryMarshal.AsBytes(pixels.AsSpan((row+y)*stride+x,TitleWidth)));
        return digest.GetHashAndReset();
    }
}
