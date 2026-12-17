using System;
using System.Buffers;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading.Tasks;

namespace ReplyMate;

// In-memory, foreground-only evidence for continuing a draft. Not an editor
// authorization: no text, clipboard, coordinates outside the editor or saved pixels.
internal sealed record DraftSurface(int X,int Y,int Height,byte[] Ink,bool Blank)
{
    // The first caret is measured in [305,349). The band starts at most
    // two pixels before it. Keep the original right and bottom exclusions;
    // never truncate a wide draft, as that could hide ink after the caret.
    const int FirstX=305, LastX=FirstX+44-1-2, RightInset=24;
    const int MinBand=WeChatComposerLayout.MinFrameWidth-LastX-RightInset,
        MaxBand=WeChatComposerLayout.MaxFrameWidth-FirstX-RightInset;
    internal static Rectangle? Band(int width,int height,int left,int top,int shift=0)
    {
        if (width is <WeChatComposerLayout.MinFrameWidth or >WeChatComposerLayout.MaxFrameWidth ||
            height is <680 or >1300 || (left<FirstX+shift || left>LastX+shift) || top<height-352 || top>height-176) return null;
        return new Rectangle(left,top,width-left-RightInset,Math.Min(114,height-top-106));
    }
    internal bool Same(DraftSurface? other) => other!=null && X==other.X && Y==other.Y &&
        Height==other.Height && Blank==other.Blank && CryptographicOperations.FixedTimeEquals(Ink,other.Ink);

    // Only the measured light Weixin editor. An ambiguous caret, selection,
    // colored block, hidden continuation or ink after the caret cannot qualify.
    internal static DraftSurface? Read(Bitmap image)=>Read(image,out _);
    internal static DraftSurface? Read(Bitmap image,out bool blinking,int shift=0)
    {
        blinking=false;
        int w=image.Width,h=image.Height;
        if (w<MinBand || w>MaxBand-shift || h is <70 or >114) return null;
        int count=w*h;
        var rgba=ArrayPool<int>.Shared.Rent(count);
        try
        {
            var bits=image.LockBits(new Rectangle(0,0,w,h),ImageLockMode.ReadOnly,PixelFormat.Format32bppArgb);
            try
            {
                if (bits.Stride!=4*w) return null;
                Marshal.Copy(bits.Scan0,rgba,0,count);
            }
            finally { image.UnlockBits(bits); }
            int left=w,right=-1,top=h,bottom=-1,green=0;
            int last=-1;
            for(int i=0;i<count;i++)
            {
                int c=rgba[i], r=(byte)(c>>16), g=(byte)(c>>8), b=(byte)c;
                if (g-r>38 && g-b>23)
                {
                    int x=i%w,y=i/w;
                    left=Math.Min(left,x); right=Math.Max(right,x);
                    top=Math.Min(top,y); bottom=Math.Max(bottom,y); green++;
                }
                else if (Math.Max(r,Math.Max(g,b))-Math.Min(r,Math.Min(g,b))>85)
                    return null; // selection / non-text content
                else if (Math.Min(r,Math.Min(g,b))<214) last=i;
            }
            if (green==0) { blinking=true; return null; }
            int height=bottom-top+1,width=right-left+1;
            if (width is <1 or >3 || height is <12 or >28 || green!=width*height) return null;
            if (last>=0)
            {
                if (last/w>bottom+2 || bottom>=h-2 || right>=w-1) return null;
                int tail=-1;
                for(int y=0;y<h;y++)
                {
                    int run=0;
                    for (int x=0;x<w;x++)
                    {
                        int c=rgba[y*w+x],r=(byte)(c>>16),g=(byte)(c>>8),b=(byte)c;
                        if (x>=left && x<=right && y>=top && y<=bottom || Math.Min(r,Math.Min(g,b))>=214)
                            { run=0; continue; }
                        if (++run>32) return null;
                        if (y>=top+2 && y<=bottom-2) tail=Math.Max(tail,x);
                    }
                }
                if (tail<0 || tail>=left || left-tail>18) return null;
            }
            return new(left,top,height,SHA256.HashData(MemoryMarshal.AsBytes(rgba.AsSpan(0,count))),last<0);
        }
        finally { ArrayPool<int>.Shared.Return(rgba,clearArray:true); }
    }
}

internal sealed class DraftAppend(TargetWindow owner,DesktopLink.Rect bounds,byte[] title,long epoch,
    IntPtr focus,Rectangle area,DraftSurface before,long now,bool endsWithNonWhitespace=false)
{
    internal readonly Rectangle Area=area;
    internal readonly long Started=now;
    internal long LastVisible {get;private set;}=-1;
    internal long LastCheck=-1;
    internal long Inserted {get;private set;}=-1;
    internal DraftSurface? Result { get; private set; }
    bool completed,claimed,revoked;
    internal bool Ready=>completed && !claimed && !revoked && Result!=null && heldRow==null && !AwaitingSecond;
    // WPF can receive the first down and queue its up entirely between two
    // timer samples. A changed input tick with no pointer motion in that gap
    // is ambiguous, not proof of a keyboard edit or proof of a valid release.
    // Suspend this ticket until a real same-row up matches that exact tick.
    string? heldRow,routedRow;
    uint? pendingUp;
    long pendingSince;
    uint? downTick,upTick;
    long downTime=-1;
    bool ownSidebar,sidebarPulse;
    internal bool Held => heldRow!=null;
    internal bool RowDown(string id,int timestamp,long time,bool sidebarOwnsFocus)
    {
        if (!Ready || string.IsNullOrEmpty(id) || sidebarPulse) return false;
        heldRow=routedRow=id;
        downTick=unchecked((uint)timestamp);
        downTime=time;
        upTick=null;
        ownSidebar=sidebarOwnsFocus;
        return true;
    }
    // GetLastInputInfo is asynchronous: the tick for a real WPF event
    // sometimes lands *after* its handler. Consume a late stamp once only.
    internal bool MatchRowTick(uint tick,long time)
    {
        if (claimed || revoked || downTime<0 || time<downTime || time-downTime>100) return false;
        if (tick==downTick) { downTick=null; return true; }
        if (tick==upTick) { upTick=null; return true; }
        return false;
    }
    // When our sidebar itself owns keyboard focus, a stationary pointer can
    // also report one unclassified input during its routed click. WPF cancels
    // the ticket on any key/wheel/other row. It cannot leave the panel until
    // the real same-row up and matching second down have completed. This is
    // never applicable while the chat itself could be accepting user input.
    internal bool HoldPanelPulse(bool onSidebar,bool pressed,long time)
    {
        if (!ownSidebar || !onSidebar || sidebarPulse || claimed || revoked || PendingUp ||
            !pressed || !Held || downTime<0 || time<downTime || time-downTime>100) return false;
        sidebarPulse=true;
        return true;
    }
    internal bool PanelCurrent(bool onSidebar) => !sidebarPulse && !AwaitingSecond || claimed || onSidebar;
    // In a fast double-click the native timestamp can change just before WPF
    // routes its second down. This is not an authorization. Suspend one
    // stationary sample on our own panel and require the actual paired row
    // within 64ms; no polling or first click can claim the ticket.
    uint? secondTick;
    long secondSince;
    Point secondAt;
    internal bool AwaitingSecond=>secondTick.HasValue;
    internal bool HoldSecond(bool onSidebar,uint tick,Point point,long time)
    {
        if (!ownSidebar || !onSidebar || !Ready || routedRow==null ||
            downTime<0 || time<downTime || time-downTime>500) return false;
        secondTick=tick; secondSince=time; secondAt=point;
        return true;
    }
    internal bool SameSecond(bool onSidebar,Point point,long time) =>
        onSidebar && AwaitingSecond && !revoked && !claimed && point==secondAt &&
        time>=secondSince && time-secondSince<=64;
    internal bool PairSecond(bool onSidebar,string id,int timestamp,Point point,long time)
    {
        if (!SameSecond(onSidebar,point,time) || routedRow!=id || secondTick is not uint tick ||
            unchecked((uint)timestamp-tick)>64) { Revoke(); return false; }
        secondTick=null; sidebarPulse=true;
        return true;
    }
    internal bool PendingUp => pendingUp.HasValue;
    internal bool WithinUpDeadline(long time) => !PendingUp || time>=pendingSince && time-pendingSince<=100;
    internal bool HoldUp(uint tick,long time)
    {
        if (heldRow==null || PendingUp || claimed || revoked) return false;
        pendingUp=tick;
        pendingSince=time;
        return true;
    }
    internal bool RowUp(string id,int timestamp,long time)
    {
        if (heldRow==null) return !PendingUp;
        if (heldRow!=id || !WithinUpDeadline(time) || pendingUp is uint tick && unchecked((uint)timestamp)!=tick)
        { Revoke(); return false; }
        heldRow=null;
        upTick=unchecked((uint)timestamp);
        pendingUp=null;
        return true;
    }
    internal bool Valid(TargetWindow? bound,DesktopLink.Rect box,byte[]? session,long currentEpoch,long time)=>
        !revoked && ReferenceEquals(bound,owner) && owner.AppName=="微信" && epoch==currentEpoch &&
        session!=null && CryptographicOperations.FixedTimeEquals(title,session) && bounds.Equals(box) &&
        time>=Started && time-Started<=5000;
    internal bool Focused(IntPtr current)=>current!=IntPtr.Zero && current==focus;
    internal bool ConfirmSession(IntPtr current,byte[]? stamp,bool foreground,bool search)=>
        foreground && !search && Focused(current) && stamp!=null &&
        CryptographicOperations.FixedTimeEquals(title,stamp);
    internal bool IsTailHit(int x,int y) => Ready && Result is { } end && Area.Contains(x,y) &&
        x>=Area.X+end.X-3 && x<=Area.X+end.X+7 &&
        y>=Area.Y+end.Y-2 && y<=Area.Y+end.Y+end.Height+1;
    internal bool ConfirmTailPress(DraftSurface? nowVisible,long time)
    {
        // Never re-seed from a user draft or an edited/screen-shifted tail.
        // The new physical click can attest only what the original write proved.
        if (!Ready || Result?.Same(nowVisible)!=true || !Witness(nowVisible,time)) return false;
        routedRow=null;
        downTick=upTick=null;
        downTime=-1;
        ownSidebar=sidebarPulse=false;
        return true;
    }
    internal bool Claim() { if (!Ready) return false; claimed=true; return true; }

    // The next segment receives a single separator only when this ticket
    // represents a completed, witnessed insertion from our own library.
    // Do not retain the preceding text or infer anything from a user's draft.
    internal string ContinuationText(string upcoming) =>
        claimed && completed && !revoked && Result!=null && endsWithNonWhitespace &&
        upcoming.Length!=0 && !char.IsWhiteSpace(upcoming[0]) ? " "+upcoming : upcoming;
    internal void Revoke()=>revoked=true;
    internal void Accepted(long time) => Inserted=time;
    internal void Complete(string? issue)
    {
        if (issue!=null || Inserted<0) revoked=true;
        else completed=true;
    }
    internal bool Witness(DraftSurface? surface,long time)
    {
        if (!Check(surface,time)) revoked=true;
        return !revoked;
    }
    bool Check(DraftSurface? surface,long time)
    {
        if (revoked || Inserted<0 || time<Inserted || time<Started || time-Started>5000 ||
            Result==null && time-Inserted>850) return false;
        if (surface==null) return true; // blinker off: cannot authorize or refresh
        if (surface.Blank || surface.Same(before) || Result!=null && !Result.Same(surface)) return false;
        if (surface.Y<before.Y || surface.Y==before.Y && surface.X<=before.X ||
            Math.Abs(surface.Height-before.Height)>2) return false;
        Result??=surface; LastVisible=time;
        return true;
    }
}

internal sealed class DraftTailPress(DraftAppend ticket,nint chat,nint sidebar,Point down,long started)
{
    internal DraftAppend Ticket {get;}=ticket;
    bool foregroundSeen,released;
    // true: released in this exact editor; false: wait on the real press;
    // null: cancel. No waiting after outside actions, no synthesized presses.
    internal bool? Observe(nint foreground,nint hit,Point point,bool pressed,long now)
    {
        if (chat==0 || sidebar==0 || chat==sidebar || hit!=chat || now<started || now-started>850 ||
            Math.Abs((long)point.X-down.X)>3 || Math.Abs((long)point.Y-down.Y)>3 || released && pressed) return null;
        if (!foregroundSeen && foreground==sidebar && pressed && now-started<=100) return false;
        if (foreground!=chat) return null;
        foregroundSeen=true;
        if (pressed) return false;
        released=true;
        return true;
    }
    internal bool Released=>released;
}

internal sealed partial class WeChatDraftQa
{
    DraftAppend? append;
    DraftTailPress? tailPress;
    // No keyboard hooks or text collection. While a candidate is alive, a new
    // input timestamp without pointer motion must match an actual panel press.
    [StructLayout(LayoutKind.Sequential)] struct LastInput { public uint Size,Tick; }
    [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LastInput input);
    uint inputAt;
    Point cursorAt;
    bool InputUnchanged(bool panelEvent) => InputUnchanged(panelEvent,out _);
    bool InputUnchanged(bool panelEvent,out uint? changed)
    {
        changed=null;
        var input=new LastInput{ Size=(uint)Marshal.SizeOf<LastInput>() };
        if (!GetLastInputInfo(ref input) || !GetCursorPos(out var cursor)) return false;
        bool ok=panelEvent || input.Tick==inputAt || cursor.X!=cursorAt.X || cursor.Y!=cursorAt.Y;
        if (!ok) changed=input.Tick;
        inputAt=input.Tick; cursorAt=cursor;
        return ok;
    }
    public void RowPress(string id,int timestamp)
    {
        if (append is not {} item) return;
        if (!item.RowDown(id,timestamp,Environment.TickCount64,DesktopLink.GetForegroundWindow()==sidebar))
            CancelAppend();
        else DraftTrace.Mark(DraftEvent.AppendRowDown);
    }
    public void RowRelease(string id,int timestamp)
    {
        if (append is not {} item) return;
        bool pending=item.PendingUp;
        if (!item.RowUp(id,timestamp,Environment.TickCount64) || !InputUnchanged(true))
        { DraftTrace.Mark(DraftEvent.AppendUnpairedUp); CancelAppend(); }
        else if (pending) DraftTrace.Mark(DraftEvent.AppendPairedUp);
        else DraftTrace.Mark(DraftEvent.AppendRowUp);
    }


    public void CancelAppend()
    {
        tailPress=null;
        inputAt=0; cursorAt=default;
        if (append==null) return;
        DraftTrace.Mark(DraftEvent.AppendCancelled);
        append.Revoke();
        append=null;
    }

    internal enum EditorOwnerProbeKind { BindingInvalid, NotForeground, ThreadChanged, NoGuiInfo, DifferentNativeControl, Unfocused, Read }
    internal readonly record struct EditorOwnerProbe(EditorOwnerProbeKind Kind,nint ObservedForeground,nint Editor)
    {
        // Positive evidence means *this* sample saw the sidebar before touching
        // native focus info. A later foreground read cannot undo a native denial.
        internal bool CanInspectIdle => Kind is EditorOwnerProbeKind.Read or EditorOwnerProbeKind.Unfocused;
        internal bool UnreadOnOwnSidebar(nint sidebar) =>
            Kind==EditorOwnerProbeKind.NotForeground && sidebar!=0 && ObservedForeground==sidebar && Editor==0;
    }
    IntPtr EditorOwner()=>ProbeEditorOwner().Editor;
    // Focus must be owned by the same client, not a menu, popup or dialog.
    EditorOwnerProbe ProbeEditorOwner()
    {
        if (!TargetMatches()) return new(EditorOwnerProbeKind.BindingInvalid,0,0);
        return ProbeEditorOwner(target!,DesktopLink.GetForegroundWindow());
    }

    static EditorOwnerProbe ProbeEditorOwner(TargetWindow owner,nint foreground)
    {
        if (foreground!=owner.Handle) return new(EditorOwnerProbeKind.NotForeground,foreground,0);
        var thread=GetWindowThreadProcessId(owner.Handle,out var pid);
        if (thread==0 || pid!=owner.ProcessId) return new(EditorOwnerProbeKind.ThreadChanged,foreground,0);
        var info=new GuiThreadInfo { Size=(uint)Marshal.SizeOf<GuiThreadInfo>() };
        if (!GetGUIThreadInfo(thread,ref info)) return new(EditorOwnerProbeKind.NoGuiInfo,foreground,0);
        var latest=DesktopLink.GetForegroundWindow();
        if (latest!=owner.Handle) return new(EditorOwnerProbeKind.NotForeground,latest,0);
        if (info.Active!=owner.Handle || (info.Flags&0x1e)!=0)
            return new(EditorOwnerProbeKind.DifferentNativeControl,foreground,0);
        if (info.Focus==IntPtr.Zero)
            return new(EditorOwnerProbeKind.Unfocused,foreground,0);
        return info.Focus==owner.Handle || GetAncestor(info.Focus,2)==owner.Handle
            ? new(EditorOwnerProbeKind.Read,foreground,info.Focus)
            : new(EditorOwnerProbeKind.DifferentNativeControl,foreground,0);
    }

    static bool Interrupt()=>DesktopLink.KeyDown(2) || DesktopLink.KeyDown(4) ||
        DesktopLink.KeyDown(0x10) || DesktopLink.KeyDown(0x11) || DesktopLink.KeyDown(0x12) ||
        DesktopLink.KeyDown(0x1b) || DesktopLink.KeyDown(0x0d) || DesktopLink.KeyDown(0x09) ||
        DesktopLink.KeyDown(0x08) || DesktopLink.KeyDown(0x2e);

    bool AppendCurrent(DraftAppend item) => ReferenceEquals(append,item) &&
        item.Valid(target,rect,proof,GestureEpoch,Environment.TickCount64) && TargetMatches() && !Interrupt() &&
        DesktopLink.IsWindowVisible(sidebar) && !DesktopLink.IsIconic(sidebar);

    bool OwnPane(Rectangle area)
    {
        if (!Current()) return false;
        bool Owns(int x,int y)
        {
            var h=WindowFromPoint(new Point{X=origin.X+x,Y=origin.Y+y});
            return h!=IntPtr.Zero && GetAncestor(h,2)==target!.Handle;
        }
        return Owns(area.Left,area.Top) && Owns(area.Right-1,area.Top) &&
            Owns(area.Left,area.Bottom-1) && Owns(area.Right-1,area.Bottom-1) &&
            Owns(area.Left+area.Width/2,area.Top+area.Height/2) && Current();
    }

    DraftSurface? Pane(Rectangle area) => OwnPane(area)
        ? Capture(area.X,area.Y,area.Width,area.Height,b=>DraftSurface.Read(b,out _,composerShift),null) : null;

    void PrepareAppend(DraftAppend? prior,Action<DraftSurface,Rectangle,IntPtr> seed)
    {
        var focus=EditorOwner();
        if (focus==IntPtr.Zero || !SameTitle() || SearchActive())
        { DraftTrace.Mark(DraftEvent.AppendOwner); return; }
        if (prior!=null)
        {
            if (prior.Focused(focus) && prior.Result!=null) seed(prior.Result,prior.Area,focus);
            return;
        }
        // Locate the original empty insertion point using the existing witness
        // box, then restrict all work to the text band (no history or toolbar).
        int y=590+composerOffset;
        if (!OwnPane(StartingCaretPane())) return;
        var start=Capture(305+composerShift,y,44,44,b=>{
            for (int x=0;x<b.Width;x++)
            {
                int run=0;
                for (int j=0;j<b.Height;j++)
                {
                    var c=b.GetPixel(x,j);
                    if (c.G-c.R>38 && c.G-c.B>23)
                    { if (++run==12) return (x,j-11); }
                    else run=0;
                }
            }
            return (-1,-1);
        },(-1,-1));
        if (start.Item1<0) { DraftTrace.Mark(DraftEvent.AppendAnchor); return; }
        int left=305+composerShift+Math.Max(0,start.Item1-2), top=y+Math.Max(0,start.Item2-2);
        if (DraftSurface.Band(rect.Width,rect.Height,left,top,composerShift) is not Rectangle area ||
            Pane(area) is not {Blank:true} blank ||
            blank.X>2 || blank.Y>2 || EditorOwner()!=focus)
        { DraftTrace.Mark(DraftEvent.AppendNotEmpty); return; }
        seed(blank,area,focus);
    }

    bool StillEditor(DraftAppend item)
    {
        if (!AppendCurrent(item)) return false;
        var focus=EditorOwner();
        if (!item.Focused(focus)) return false;
        var title=CaptureTitle();
        var search=SearchActive();
        return item.ConfirmSession(focus,title,Current(),search);
    }

    DraftSurface? ReadDraftBand(Rectangle a,out bool blinking)
    {
        bool off=false;
        var actual=OwnPane(a) ? Capture(a.X,a.Y,a.Width,a.Height,
            b=>DraftSurface.Read(b,out off,composerShift),null) : null;
        blinking=off;
        return actual;
    }

    bool AppendVisible(DraftAppend item)
    {
        if (!StillEditor(item)) { CancelAppend(); return false; }
        var actual=ReadDraftBand(item.Area,out bool blinking);
        if (actual==null)
        {
            if (!blinking) { DraftTrace.Mark(DraftEvent.AppendAmbiguous); CancelAppend(); }
            return false;
        }
        if (!item.Witness(actual,Environment.TickCount64) || !item.Focused(EditorOwner()))
        { DraftTrace.Mark(DraftEvent.AppendMismatch); CancelAppend(); return false; }
        return true;
    }

    // Explicit click on the currently app-owned nonempty tail, not "a green
    // pixel anywhere in the editor". With no matching ticket the existing
    // empty-editor route still runs and retains its original narrow limits.
    bool ObserveTailPress(bool pressed,nint foreground,long now)
    {
        if (tailPress==null)
        {
            if (!pressed || down || append is not {Ready:true} ticket || target is not {} bound ||
                foreground!=bound.Handle && foreground!=sidebar || !AppendCurrent(ticket) ||
                !ReferenceEquals(boundCandidate?.Invoke(foreground,true),bound) ||
                !GetCursorPos(out var p) || !ticket.IsTailHit(p.X-origin.X,p.Y-origin.Y) ||
                GetAncestor(WindowFromPoint(p),2)!=bound.Handle) return false;
            tailPress=new(ticket,bound.Handle,sidebar,new(p.X,p.Y),now);
            DraftTrace.Mark(DraftEvent.AppendTailPressed);
        }
        var gesture=tailPress;
        var item=gesture.Ticket;
        if (!AppendCurrent(item) || !GetCursorPos(out var cursor) ||
            !InputUnchanged(!gesture.Released) ||
            gesture.Observe(foreground,GetAncestor(WindowFromPoint(cursor),2),new(cursor.X,cursor.Y),pressed,now) is not bool ready)
        {
            DraftTrace.Mark(DraftEvent.AppendTailDenied);
            Disarm();
            return true;
        }
        if (!ready) return true;
        if (!StillEditor(item))
        {
            DraftTrace.Mark(DraftEvent.AppendTailDenied);
            Disarm();
            return true;
        }
        var surface=ReadDraftBand(item.Area,out bool blinking);
        if (surface==null && blinking) return true;
        if (!StillEditor(item) || !item.ConfirmTailPress(surface,Environment.TickCount64))
        {
            DraftTrace.Mark(DraftEvent.AppendTailDenied);
            Disarm();
        }
        else
        {
            tailPress=null;
            DraftTrace.Mark(DraftEvent.AppendTailConfirmed,item.LastVisible);
        }
        return true;
    }

    void ObserveAppend(bool pressed,IntPtr foreground,long now)
    {
        if (append is not {} item) return;
        bool onPanel=GetCursorPos(out var pt) &&
            DesktopLink.GetWindowRect(sidebar,out var box) && pt.X>=box.Left && pt.Y>=box.Top &&
            pt.X<box.Right && pt.Y<box.Bottom;
        if (!AppendCurrent(item) || !item.WithinUpDeadline(now))
        { DraftTrace.Mark(DraftEvent.AppendExpired); CancelAppend(); return; }
        if (!item.PanelCurrent(foreground==sidebar))
        { DraftTrace.Mark(DraftEvent.AppendPanelLost); CancelAppend(); return; }
        if (item.AwaitingSecond && (!onPanel || !item.SameSecond(foreground==sidebar,new(pt.X,pt.Y),now)))
        { DraftTrace.Mark(DraftEvent.AppendPendingExpired); CancelAppend(); return; }
        if (pressed && !down && (!onPanel || item.PendingUp))
        { DraftTrace.Mark(DraftEvent.AppendOutside); CancelAppend(); return; }
        if (!InputUnchanged(pressed!=down && onPanel,out var changed))
        {
            if (!onPanel || changed is not uint tick)
            {
                DraftTrace.Mark(!onPanel ? DraftEvent.AppendStationaryOutside : DraftEvent.AppendSampleFailed);
                CancelAppend(); return;
            }
            if (item.MatchRowTick(tick,now)) DraftTrace.Mark(DraftEvent.AppendRoutedTick);
            else if (item.HoldPanelPulse(foreground==sidebar,pressed,now)) DraftTrace.Mark(DraftEvent.AppendSidebarPulse);
            else if (!pressed && item.HoldSecond(foreground==sidebar,tick,new(pt.X,pt.Y),now))
                DraftTrace.Mark(DraftEvent.AppendAwaitSecond);
            else if (!pressed && item.HoldUp(tick,now)) DraftTrace.Mark(DraftEvent.AppendPendingUp);
            else
            {
                DraftTrace.Mark(pressed ? DraftEvent.AppendHeldTick :
                    item.Held ? DraftEvent.AppendInput : DraftEvent.AppendAfterUpTick);
                CancelAppend(); return;
            }
        }
        if (foreground==sidebar && item.Result!=null &&
            WeChatQaSamples.CanReturnToBoundEditor(true,item.LastVisible,now)) return;
        if (foreground!=target?.Handle || !item.Focused(EditorOwner()))
        { DraftTrace.Mark(DraftEvent.AppendLost); CancelAppend(); return; }
        if (item.PendingUp) return;
        // Inspect the newly inserted result while the clipboard is settling.
        // After the first witness, monitor only its thin caret, not the full pane.
        if (now-item.Inserted<50 || now-item.LastCheck<(item.Result==null ? 100 : 160)) return;
        item.LastCheck=now;
        if (!StillEditor(item)) { CancelAppend(); return; }
        if (item.Result is {} result)
        {
            var strip=new Rectangle(item.Area.X+result.X,item.Area.Y+result.Y,1,result.Height);
            if (OwnPane(strip) && Capture(strip.X,strip.Y,1,strip.Height,b=>{
                for (int y=0;y<b.Height;y++)
                {
                    var c=b.GetPixel(0,y);
                    if (c.G-c.R<=38 || c.G-c.B<=23) return false;
                }
                return true;
            },false)) item.Witness(result,Environment.TickCount64);
            return;
        }
        var actual=ReadDraftBand(item.Area,out bool blinking);
        if (actual==null && !blinking || !item.Witness(actual,Environment.TickCount64))
        { DraftTrace.Mark(DraftEvent.AppendAmbiguous); CancelAppend(); }
        else if (item.Result!=null) DraftTrace.Mark(DraftEvent.AppendInk);
    }

    public bool QaSecondClickAllowed(string id,int timestamp)
    {
        if (append is {AwaitingSecond:true} item)
        {
            if (!GetCursorPos(out var p) ||
                !item.PairSecond(DesktopLink.GetForegroundWindow()==sidebar,id,timestamp,new(p.X,p.Y),Environment.TickCount64))
            {
                DraftTrace.Mark(DraftEvent.AppendUnpairedSecond);
                CancelAppend(); GestureBlock=RetryHint; return false;
            }
            DraftTrace.Mark(DraftEvent.AppendPairedSecond);
        }
        return QaDoubleClickAllowed();
    }

    public bool QaFirstClickAllowed()
    {
        // Only the first press of a new gesture may adopt a new conversation.
        // Weixin can reuse both HWNDs when changing chats. A prior append must
        // prove its original tail; stale focus/press evidence is not a veto.
        if (!previewTextOnly) return QaDoubleClickAllowed();
        if (DesktopLink.GetForegroundWindow()==sidebar)
        {
            DraftTrace.Mark(DraftEvent.ForegroundPairFirstAtOwnPanel);
            if (append!=null && QaDoubleClickAllowed()) return true;
            if (AdoptLatestPanelPresentation()) return true;
            TryParkOnOwnPanel();
            if (arrowWitness is {Idle:true} idle && AdoptParkedArrowWitness(idle,idle.Owner))
            {
                DraftTrace.Mark(DraftEvent.ForegroundPairIdleHandoff);
                GestureBlock=null;
                return true;
            }
            return QaDoubleClickAllowed();
        }
        if (append!=null && QaDoubleClickAllowed()) return true;
        return StartForegroundPair();
    }

    public bool QaDoubleClickAllowed()
    {
        if (tailPress!=null) { GestureBlock=RetryHint; return false; }
        if (append is not {} item)
        {
            if (!OriginalGesture()) return false;
            if (!previewTextOnly) return true;
            var observed=DesktopLink.GetForegroundWindow();
            WeChatDraftHeader? visible=null;
            if (observed==sidebar)
            {
                if (awaitingCaret is not {FromPanelPresentation:true} panel) return true;
                visible=GesturePanelHeader(panel);
                if (WeChatDraftHeader.GestureFailure(visible,proof,DesktopLink.GetForegroundWindow()==sidebar)==null)
                    return true;
                DraftTrace.Mark(DraftEvent.ForegroundPairPanelTitleChanged);
            }
            else if (Current())
            {
                visible=CaptureHeader(requireVisible:true);
                if (WeChatDraftHeader.GestureFailure(visible,proof,Current())==null) return true;
            }
            var failure=WeChatDraftHeader.GestureFailure(visible,proof,false);
            Disarm();
            GestureBlock=failure;
            return false;
        }
        var active=DesktopLink.GetForegroundWindow();
        if (item.Ready && item.PanelCurrent(active==sidebar) && InputUnchanged(true) && AppendCurrent(item) && ReferenceEquals(boundCandidate?.Invoke(active,false),target) &&
            (active==target!.Handle && StillEditor(item) ||
                WeChatQaSamples.CanReturnToBoundEditor(active==sidebar,item.LastVisible,Environment.TickCount64)))
        { GestureBlock=null; return true; }
        DraftTrace.Mark(DraftEvent.AppendRejected);
        CancelAppend();
        GestureBlock=RetryHint; return false;
    }

    public Task<bool> TryDoubleClick(string text)=>TryTextFromRow(text);

    // Both search and the main list enter here after returning to WeChat.
    // This is timing eligibility only. TryFillCore still has to verify the
    // original native owner, visible header and live caret for this action.
    internal static bool FreshTextEditor(bool continuing,bool verified,nint editor) =>
        !continuing && verified && editor!=0;

    async Task<bool> TryTextFromRow(string text,NativeArrowWork? arrow=null)
    {
        LastClipboardPermit=null;
        if (!previewTextOnly) return await TryFill(text,true);
        var prior=append;
        if (tailPress!=null || !WeChatQaSamples.CanUsePreviewText(text) ||
            prior!=null && (!AppendCurrent(prior) || !prior.Claim()))
        { CancelAppend(); ClipboardBlock=RetryHint; return false; }
        if (prior!=null) DraftTrace.Mark(DraftEvent.AppendClaim);
        // Use one ordinary space, not another clipboard action or a command
        // key. This keeps an existing link readable without consuming the
        // author's explicit whitespace or changing the text-only input path.
        var draftText=prior?.ContinuationText(text) ?? text;
        if (!WeChatQaSamples.CanUsePreviewText(draftText))
        {
            CancelAppend(); ClipboardBlock="话术加上分隔空格后超长";
            return false;
        }
        var owner=target;
        var permit=LastClipboardPermit=!enterprise && owner?.AppName=="微信" && WeChatQaClipboard.NeedsPreviewPacket(draftText,arrow!=null)
            ? PersonalClipboardReplacement() ?? DraftClipboardPermit.CaptureForWeChat(new WinDraftClipboard(sidebar),owner.ProcessId,
                arrow!=null && !useQaArrowClipboard ? DraftClipboardConsent.WeChatArrowCopyToken : DraftClipboardConsent.WeChatCopyToken,
                arrow!=null && !useQaArrowClipboard ? ()=>null : DraftClipboardConsent.Token) : null;
        var title=proof;
        var box=rect;
        var epoch=GestureEpoch;
        DraftAppend? next=null;
        bool sent=false,success=false;
        void Seed(DraftSurface before,Rectangle area,IntPtr focus)
        {
            if (owner!=null && title!=null)
                next=new(owner,box,title,epoch,focus,area,before,prior?.Started ?? Environment.TickCount64,
                    !char.IsWhiteSpace(draftText[^1]));
        }
        void Accepted()
        {
            sent=true;
            arrow?.Accepted();
            if (next==null || !InputUnchanged(true) || !next.Valid(target,rect,proof,GestureEpoch,Environment.TickCount64) ||
                prior!=null && !ReferenceEquals(append,prior)) return;
            next.Accepted(Environment.TickCount64);
            append=next;
            DraftTrace.Mark(DraftEvent.AppendSeed);
        }
        try
        {
            success=await TryFillCore((safe,visible)=>{
                if (next==null) DraftTrace.Mark(DraftEvent.AppendNoSeed);
                return WeChatQaClipboard.PastePreviewText(draftText,sidebar,
                    ()=>safe() && (sent || prior==null || AppendCurrent(prior)),visible,
                    ()=>UsedDirectInput=true,Accepted,()=>next?.Revoke(),permit,
                    arrow==null ? null : arrow.PacketBlock,reacquiredCaret:arrow?.ReacquiredComposer==true,arrow:arrow!=null,
                    freshTextEditor:FreshTextEditor(prior!=null,foregroundCaretOnly,foregroundEvidenceEditor));
            },true,prior,Seed,arrow);
            return success;
        }
        finally
        {
            if (next!=null && ReferenceEquals(append,next) && success && sent &&
                ClipboardBlock==null && StillEditor(next))
            { next.Complete(null); DraftTrace.Mark(DraftEvent.AppendConfirmed); }
            else if (ReferenceEquals(append,next) || ReferenceEquals(append,prior)) CancelAppend();
        }
    }
}
