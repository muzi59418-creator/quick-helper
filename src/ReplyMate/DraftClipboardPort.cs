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
    bool Open();
    bool Close();
    uint[]? Formats();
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

    public uint[]? Formats()
    {
        var formats = new List<uint>();
        uint last = 0;
        while (formats.Count <= 16)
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

    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint window, out uint pid);
    [DllImport("user32.dll")] static extern nint GetClipboardOwner();
    [DllImport("user32.dll")] static extern nint GetOpenClipboardWindow();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern uint RegisterClipboardFormat(string name);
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
