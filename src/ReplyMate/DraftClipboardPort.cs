using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace ReplyMate;

// No IDataObject deserialization or delayed provider references. All accepted formats
// must be transferable as independently owned, bounded HGLOBALs before the first clear.
internal interface IDraftClipboard
{
    nint Window { get; }
    nint Owner { get; }
    uint Sequence { get; }
    uint Register(string name);
    string? RegisteredName(uint format);
    int ProcessOf(nint owner);
    bool Open();
    bool Close();
    const int NormalFormatLimit = 16;
    const int PersonalFormatLimit = 64;
    uint[]? Formats(int maximum = NormalFormatLimit);
    byte[]? Read(uint format, int limit);
    bool Empty();
    bool Put(uint format, nint movable); // takes ownership only on success
}

internal sealed class WinDraftClipboard(nint window) : IDraftClipboard
{
    public nint Window => window;
    public nint Owner => GetClipboardOwner();
    public uint Sequence => ClipboardAccess.GetClipboardSequenceNumber();
    public uint Register(string name) => RegisterClipboardFormat(name);
    public int ProcessOf(nint owner) => owner!=0 && GetWindowThreadProcessId(owner,out uint pid)!=0 &&
        pid is >0 and <=int.MaxValue ? (int)pid : 0;
    public string? RegisteredName(uint format)
    {
        if (format is <0xc000 or >0xffff) return null;
        var name=new System.Text.StringBuilder(257);
        var read=GetClipboardFormatName(format,name,name.Capacity);
        return read is >0 and <256 ? name.ToString() : null;
    }
    public bool Open()
    {
        if (window == 0 || GetWindowThreadProcessId(window, out var pid) == 0 ||
            pid != Environment.ProcessId || !OpenClipboard(window)) return false;
        if (GetOpenClipboardWindow() == window) return true;
        CloseClipboard();
        return false;
    }
    public bool Close() => CloseClipboard();
    public bool Empty() => EmptyClipboard();
    public bool Put(uint format, nint movable) => movable != 0 && SetClipboardData(format, movable) != 0;
    public byte[]? Read(uint format, int limit) => limit > 0 ? DraftBlock.Copy(GetClipboardData(format), limit) : null;

    public uint[]? Formats(int maximum=IDraftClipboard.NormalFormatLimit)
    {
        if (maximum is <0 or >IDraftClipboard.PersonalFormatLimit) return null;
        var formats = new List<uint>();
        uint last = 0;
        while (formats.Count <= maximum)
        {
            last = EnumClipboardFormats(last);
            if (last == 0)
                return Marshal.GetLastPInvokeError() == 0 && CountClipboardFormats() == formats.Count
                    ? formats.ToArray() : null;
            if (formats.Contains(last)) return null;
            formats.Add(last);
        }
        return null;
    }

    internal static DraftBitmap? CopyClipboardBitmap() => DraftBitmap.Copy(GetClipboardData(2));
    internal static byte[]? FingerprintClipboardBitmap() => DraftBitmap.Fingerprint(GetClipboardData(2));

    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint window, out uint pid);
    [DllImport("user32.dll")] static extern nint GetClipboardOwner();
    [DllImport("user32.dll")] static extern nint GetOpenClipboardWindow();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern uint RegisterClipboardFormat(string name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClipboardFormatName(uint format, System.Text.StringBuilder name, int capacity);
    [DllImport("user32.dll")] static extern bool OpenClipboard(nint window);
    [DllImport("user32.dll")] static extern bool CloseClipboard();
    [DllImport("user32.dll")] static extern bool EmptyClipboard();
    [DllImport("user32.dll", SetLastError = true)] static extern uint EnumClipboardFormats(uint last);
    [DllImport("user32.dll")] static extern int CountClipboardFormats();
    [DllImport("user32.dll")] static extern nint GetClipboardData(uint format);
    [DllImport("user32.dll")] static extern nint SetClipboardData(uint format, nint movable);
}

internal sealed class DraftBlock : SafeHandleZeroOrMinusOneIsInvalid
{
    DraftBlock() : base(true) { }
    protected override bool ReleaseHandle() => GlobalFree(handle) == 0;

    internal static DraftBlock? Create(byte[] bytes, bool exact)
    {
        var block = new DraftBlock();
        block.SetHandle(GlobalAlloc(0x42, (nuint)bytes.Length)); // GMEM_MOVEABLE | GMEM_ZEROINIT
        if (!block.IsInvalid && (!exact || GlobalSize(block.handle) == (nuint)bytes.Length))
        {
            var p = GlobalLock(block.handle);
            if (p != 0)
            {
                try { Marshal.Copy(bytes, 0, p, bytes.Length); }
                finally { GlobalUnlock(block.handle); }
                return block;
            }
        }
        block.Dispose();
        return null;
    }

    internal bool Transfer(IDraftClipboard bus, uint format)
    {
        if (IsInvalid || IsClosed || !bus.Put(format, handle)) return false;
        SetHandleAsInvalid();
        return true;
    }

    internal static byte[]? Copy(nint borrowed, int limit)
    {
        if (borrowed == 0 || limit <= 0) return null;
        nuint size = GlobalSize(borrowed);
        if (size == 0 || size > (nuint)limit) return null;
        var p = GlobalLock(borrowed);
        if (p == 0) return null;
        try
        {
            byte[] copy = new byte[(int)size];
            Marshal.Copy(p, copy, 0, copy.Length);
            return copy;
        }
        finally { GlobalUnlock(borrowed); }
    }

    [DllImport("kernel32.dll")] static extern nint GlobalAlloc(uint flags, nuint size);
    [DllImport("kernel32.dll")] static extern nuint GlobalSize(nint memory);
    [DllImport("kernel32.dll")] static extern nint GlobalLock(nint memory);
    [DllImport("kernel32.dll")] static extern bool GlobalUnlock(nint memory);
    [DllImport("kernel32.dll")] static extern nint GlobalFree(nint memory);
}


internal sealed class DraftBitmap : SafeHandleZeroOrMinusOneIsInvalid
{
    DraftBitmap() : base(true) { }
    protected override bool ReleaseHandle() => DeleteObject(handle);

    [StructLayout(LayoutKind.Sequential)]
    struct NativeBitmap { internal int Type,Width,Height,WidthBytes; internal ushort Planes,Bits; internal nint Pixels; }
    static bool Valid(nint h)
    {
        if(h==0 || GetObject(h,Marshal.SizeOf<NativeBitmap>(),out var b)==0) return false;
        return b.Width>0 && b.Height>0 && (long)b.Width*b.Height<=12_000_000;
    }
    internal static DraftBitmap? Copy(nint source)
    {
        if(!Valid(source)) return null;
        var h=CopyImage(source,0,0,0,0);
        if(h==0 || h==source) return null;
        var bmp=new DraftBitmap(); bmp.SetHandle(h);
        return bmp;
    }
    internal byte[]? Fingerprint() => IsInvalid || IsClosed ? null : Fingerprint(handle);
    internal static byte[]? Fingerprint(nint h)
    {
        if(!Valid(h)) return null;
        using var image=System.Drawing.Image.FromHbitmap(h);
        using var buffer=new System.IO.MemoryStream();
        image.Save(buffer,System.Drawing.Imaging.ImageFormat.Png);
        return System.Security.Cryptography.SHA256.HashData(buffer.GetBuffer().AsSpan(0,(int)buffer.Length));
    }
    internal bool Transfer(IDraftClipboard bus)
    {
        if(IsInvalid || IsClosed || !bus.Put(2,handle)) return false;
        SetHandleAsInvalid();
        return true;
    }
    [DllImport("user32.dll")] static extern nint CopyImage(nint h,uint type,int width,int height,uint flags);
    [DllImport("gdi32.dll",EntryPoint="GetObjectW")] static extern int GetObject(nint h,int size,out NativeBitmap bitmap);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(nint h);
}
