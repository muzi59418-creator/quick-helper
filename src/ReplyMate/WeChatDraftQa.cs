using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Windows.Threading;

namespace ReplyMate;

// Independent preview only: synthetic fixtures, verified conversation, no send command.
internal sealed class WeChatDraftQa : IDisposable
{
    internal const int ArmKeyId = 73;
    internal const int CheckKeyId = 74;
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(16) };
    readonly IntPtr sidebar;
    TargetWindow? target;
    DesktopLink.Rect rect;
    Point origin;
    bool enterprise;
    byte[]? proof;
    long verifiedAt = -1;
    bool down;
    bool allowed;
    long lastEditorAt = -1;
    long pendingEditorClickAt = -1;
    readonly bool hasHotkeys;
    internal WeChatDraftQa(IntPtr sidebar, bool enableHotkeys = true)
    {
        this.sidebar = sidebar;
        hasHotkeys = enableHotkeys;
        if (enableHotkeys && !DesktopLink.RegisterHotKey(sidebar, ArmKeyId, 0x4007, 0x7A))
            throw new InvalidOperationException("测试快捷键已占用，未开启微信测试入口。");
        if (enableHotkeys && !DesktopLink.RegisterHotKey(sidebar, CheckKeyId, 0x4007, 0x79))
        {
            DesktopLink.UnregisterHotKey(sidebar, ArmKeyId);
            throw new InvalidOperationException("复测快捷键已占用，未开启微信测试入口。");
        }
        timer.Tick += (_, _) => Observe();
        timer.Start();
    }

    internal bool Arm(TargetWindow? supplied, bool requireVisibleCaret = false)
    {
        Disarm();
        if (supplied == null || !Supported(supplied) || DesktopLink.GetForegroundWindow() != supplied.Handle ||
            !DesktopLink.Alive(supplied) || !DesktopLink.GetWindowRect(supplied.Handle, out rect) ||
            DesktopLink.GetDpiForWindow(supplied.Handle) != 96) return false;
        enterprise = string.Equals(supplied.ProcessName, "WXWork", StringComparison.OrdinalIgnoreCase);
        if (enterprise)
        {
            origin = default;
            if (!GetClientRect(supplied.Handle, out var client) || !ClientToScreen(supplied.Handle, ref origin) ||
                !WeChatQaSamples.WeComLayoutSupported(client.Width, client.Height) ||
                !IsWeComEditor(supplied.Handle, supplied.ProcessId)) return false;
        }
        else
        {
            if (Math.Abs(rect.Width - 806) >= 18 || Math.Abs(rect.Height - 836) >= 18) return false;
            origin = new Point { X = rect.Left, Y = rect.Top };
            if (SearchActive() || (requireVisibleCaret && !Caret())) return false;
        }
        proof = CaptureTitle();
        if (proof == null) return false;
        verifiedAt = Environment.TickCount64;
        target = supplied;
        return true;
    }

    internal static bool Supported(TargetWindow? w) => w != null &&
        (w.AppName == "微信" && string.Equals(w.ProcessName,"Weixin",StringComparison.OrdinalIgnoreCase) ||
         w.AppName == "企业微信" && string.Equals(w.ProcessName,"WXWork",StringComparison.OrdinalIgnoreCase));
    internal string AppLabel => enterprise ? "企微" : "微信";

    internal void Disarm()
    {
        target = null; proof = null; verifiedAt = -1;
        allowed = false; lastEditorAt = -1; pendingEditorClickAt = -1;
    }

    bool TargetMatches() => target != null && proof != null && WeChatQaSamples.VerifiedSessionIsCurrent(verifiedAt, Environment.TickCount64) &&
        DesktopLink.Alive(target) &&
        !DesktopLink.IsIconic(target.Handle) && DesktopLink.IsWindowVisible(target.Handle) &&
        DesktopLink.GetDpiForWindow(target.Handle) == 96 && DesktopLink.GetWindowRect(target.Handle,out var r) &&
        r.Left == rect.Left && r.Top == rect.Top && r.Right == rect.Right && r.Bottom == rect.Bottom;

    bool Current() => TargetMatches() && DesktopLink.GetForegroundWindow() == target!.Handle;
    internal bool ProtectMouseActivation() => Current();
    internal bool QaListGestureAllowed()
    {
        if (!TargetMatches()) { GestureBlock = "测试会话或窗口位置已变化"; return false; }
        var foreground = DesktopLink.GetForegroundWindow();
        if (foreground == target!.Handle ||
            WeChatQaSamples.CanReturnToBoundEditor(foreground == sidebar, lastEditorAt, Environment.TickCount64)) return true;
        GestureBlock = foreground == sidebar ? "侧栏没有收到本次输入框的有效光标" : "已切到其他窗口";
        return false;
    }
    internal string? GestureBlock { get; private set; }
    void Observe()
    {
        bool pressed = (GetAsyncKeyState(1) & 0x8000) != 0;
        var foreground = DesktopLink.GetForegroundWindow();
        if (!TargetMatches() || (foreground != target!.Handle && foreground != sidebar))
        {
            allowed = false; lastEditorAt = -1; pendingEditorClickAt = -1;
        }
        else if (foreground == target.Handle)
        {
            var now = Environment.TickCount64;
            var enterpriseFocus = enterprise ? NativeWeComFocus(target.Handle, target.ProcessId) : -1;
            if (pressed && !down && GetCursorPos(out var p))
            {
                bool sidebarClick = DesktopLink.GetWindowRect(sidebar,out var side) &&
                    p.X >= side.Left && p.X < side.Right && p.Y >= side.Top && p.Y < side.Bottom;
                if (!sidebarClick)
                {
                    lastEditorAt = -1;
                    if (enterprise)
                    {
                        // Observe the press first; native focus can still be on
                        // search until this click is dispatched by the app.
                        pendingEditorClickAt = WeChatQaSamples.WeComPointerInComposer(p.X-origin.X,p.Y-origin.Y) && SameTitle() ? now : -1;
                        allowed = false;
                    }
                    else
                    {
                        allowed = p.X >= rect.Left+310 && p.X < rect.Left+778 && p.Y >= rect.Top+590 && p.Y < rect.Top+755 && SameTitle();
                    }
                }
            }

            if (enterprise)
            {
                if (WeChatQaSamples.FreshWeComClick(pendingEditorClickAt,now) && enterpriseFocus == 1)
                {
                    allowed = SameTitle();
                    pendingEditorClickAt = -1;
                }
                else if (!WeChatQaSamples.FreshWeComClick(pendingEditorClickAt,now))
                    pendingEditorClickAt = -1;
                if (enterpriseFocus == 0 || (enterpriseFocus < 0 &&
                    !WeChatQaSamples.CanReturnToBoundEditor(true,lastEditorAt,now)))
                { allowed = false; lastEditorAt = -1; }
                if (allowed && enterpriseFocus == 1) lastEditorAt = now;
            }
            else
            {
                if (SearchActive()) { allowed = false; lastEditorAt = -1; }
                if (allowed && Caret()) lastEditorAt = now;
            }
        }
        else
        {
            pendingEditorClickAt = -1;
            if (!WeChatQaSamples.CanReturnToBoundEditor(true,lastEditorAt,Environment.TickCount64))
                allowed = false;
        }
        down = pressed;
    }

    internal string? ClipboardBlock { get; private set; }

    internal System.Threading.Tasks.Task<bool> TryFill(string text, bool fromListGesture = false) =>
        WeChatQaSamples.CanType(text)
            ? TryFillCore((safe,caret) => WeChatQaClipboard.Paste(text,safe,caret),fromListGesture)
            : System.Threading.Tasks.Task.FromResult(false);

    internal System.Threading.Tasks.Task<bool> TryFillAttachment(System.Windows.DataObject data, bool fromListGesture)
    {
        if (target == null || !WeChatAttachmentTrial.ClientVersionMatches(target.ProcessId, enterprise))
            return System.Threading.Tasks.Task.FromResult(false);
        return TryFillCore((safe,caret) => WeChatQaClipboard.PasteAttachment(data,safe,caret),fromListGesture);
    }

    async System.Threading.Tasks.Task<bool> TryFillCore(
        Func<Func<bool>,Func<bool>,System.Threading.Tasks.Task<string?>> paste, bool fromListGesture)
    {
        ClipboardBlock = null;
        if (!allowed) return false;
        if (!Current())
        {
            // This route is confined to the isolated synthetic QA library and the actual row double-click.
            // Never reactivate another chat while a different app has the foreground.
            if (!fromListGesture || !QaListGestureAllowed() || DesktopLink.GetForegroundWindow() != sidebar ||
                !DesktopLink.SetForegroundWindow(target!.Handle) || !Current()) return false;
        }
        pendingEditorClickAt = -1; lastEditorAt = -1; // consume this attempt; every write still needs fresh on-screen evidence below
        for (int i = 0; i < 16; i++)
        {
            if (!allowed || !Current()) return false;
            if (enterprise && target != null && NativeWeComFocus(target.Handle,target.ProcessId) < 0)
            { await System.Threading.Tasks.Task.Delay(55); continue; }
            if (SearchActive()) return false;
            if (Caret())
            {
                var read = CaptureTitle();
                if (read == null || proof == null || !CryptographicOperations.FixedTimeEquals(read,proof) ||
                    !Current() || SearchActive() || !Caret()) return false;
                allowed = false; // one click, one attempt
                ClipboardBlock = await paste(
                    () => Current() && !SearchActive() && SameTitle(), Caret);
                return ClipboardBlock == null;
            }
            await System.Threading.Tasks.Task.Delay(55);
        }
        allowed = false;
        return false;
    }

    bool SameTitle()
    {
        var read = CaptureTitle();
        return read != null && proof != null && CryptographicOperations.FixedTimeEquals(read,proof);
    }

    byte[]? CaptureTitle() => Capture(enterprise ? 422 : 311, enterprise ? 26 : 45, 128, 28, b => {
        using var output = new MemoryStream();
        b.Save(output, System.Drawing.Imaging.ImageFormat.Bmp);
        return SHA256.HashData(output.ToArray());
    },null);

    static bool IsWeComEditor(IntPtr hwnd, int expectedProcessId) => NativeWeComFocus(hwnd, expectedProcessId) == 1;

    // -1: OS does not expose a caret during activation; 0: another control;
    // 1: the owned, native caret is in the measured composer. No text is read.
    static int NativeWeComFocus(IntPtr hwnd, int expectedProcessId)
    {
        var thread = GetWindowThreadProcessId(hwnd,out var actualPid);
        if (thread == 0 || actualPid != expectedProcessId) return 0;
        var info = new GuiThreadInfo { Size = (uint)Marshal.SizeOf<GuiThreadInfo>() };
        if (!GetGUIThreadInfo(thread,ref info) || info.Focus == IntPtr.Zero || info.Caret == IntPtr.Zero) return -1;
        return info.Focus == hwnd && info.Caret == hwnd && (info.Flags & 1u) != 0 &&
            WeChatQaSamples.WeComComposerCaret(info.CaretRect.Left, info.CaretRect.Top, info.CaretRect.Width, info.CaretRect.Height) ? 1 : 0;
    }

    bool SearchActive() => enterprise ? (target != null && !IsWeComEditor(target.Handle,target.ProcessId)) : Capture(119,33,235,58, b => {
        for (var y=0;y<b.Height;y++) { int count=0; for (var x=0;x<b.Width;x++)
            { var c=b.GetPixel(x,y); if(c.G-c.R>25 && c.G-c.B>6) count++; }
            if(count>=132)return true; }
        return false;
    },true);
    bool Caret() => enterprise ? (target != null && IsWeComEditor(target.Handle,target.ProcessId)) : Capture(305,590,44,44,b => {
        for(int x=0;x<b.Width;x++) { int run=0; for(int y=0;y<b.Height;y++)
            { var c=b.GetPixel(x,y); if(c.G-c.R>38 && c.G-c.B>23) { if(++run>=12)return true; } else run=0; }}
        return false;
    },false);
    T Capture<T>(int x,int y,int w,int h, Func<Bitmap,T> visit,T fallback)
    {
        try { using var bitmap = new Bitmap(w,h); using var screen = Graphics.FromImage(bitmap);
            screen.CopyFromScreen(origin.X+x,origin.Y+y,0,0,bitmap.Size); return visit(bitmap); }
        catch { return fallback; }
    }
    [StructLayout(LayoutKind.Sequential)] internal struct Point { public int X,Y; }
    [DllImport("user32.dll")] internal static extern bool GetCursorPos(out Point point);
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] static extern bool GetGUIThreadInfo(uint thread, ref GuiThreadInfo info);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] static extern bool GetClientRect(IntPtr hwnd, out DesktopLink.Rect box);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] static extern bool ClientToScreen(IntPtr hwnd, ref Point point);
    [StructLayout(LayoutKind.Sequential)] struct GuiThreadInfo
    {
        public uint Size, Flags;
        public IntPtr Active, Focus, Capture, Menu, MoveSize, Caret;
        public DesktopLink.Rect CaretRect;
    }
    public void Dispose() { timer.Stop(); if (hasHotkeys) { DesktopLink.UnregisterHotKey(sidebar,ArmKeyId); DesktopLink.UnregisterHotKey(sidebar,CheckKeyId); } }
}
