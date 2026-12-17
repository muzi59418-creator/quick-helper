using System;
using System.Buffers;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace ReplyMate;

internal sealed partial class WeChatDraftQa
{
    internal enum IdleFocusResult { Denied, NotReady, Requested }

    internal sealed class IdleFocusAttempt(bool allowed)
    {
        bool stopped=!allowed;
        int inspected;
        internal bool TryInspect()=>!stopped && inspected++<3;
        internal void Complete(IdleFocusResult result) { if(result!=IdleFocusResult.NotReady) stopped=true; }
    }

    // The native focus can still be on the main Qt window or its chat-list
    // child after returning from the tray. The target of one scoped focus
    // request is not the old focused child. Never accept arbitrary new focus
    // after the click; only the verified pane hit may replace the old owner.
    internal sealed record IdleFocusReceipt(ComposerPress Press,nint Destination)
    {
        internal nint For(ComposerPress press)=>ReferenceEquals(Press,press) ? Destination : 0;
        internal static IdleFocusReceipt? Complete(ComposerPress press,nint dest,EditorOwnerProbe original,EditorOwnerProbe live,
            bool downDelivered,bool upDelivered,bool sameFrame) =>
            press.ExplicitForegroundPair && downDelivered && upDelivered && sameFrame && dest!=0 && original.CanInspectIdle && live.CanInspectIdle &&
                (live==original || live.Editor==dest) ? new(press,dest) : null;
    }

    IdleFocusReceipt? idleFocus;
    nint RequestedIdleEditor(ComposerPress press)=>idleFocus?.For(press) ?? 0;

    internal static bool OwnedIdleDestination(nint dest,nint root,nint expected,uint thread,uint rootThread,uint pid,uint expectedPid) =>
        dest!=0 && root!=0 && root==expected && thread!=0 && thread==rootThread && pid!=0 && pid==expectedPid;

    // A focus request is not input permission. Only the original complete
    // gesture, with the same main frame, title and optically proven empty
    // composer, can issue it. A fresh visible caret is still mandatory.
    IdleFocusResult TryFocusIdleComposer(ComposerPress press,Func<bool> samePending)
    {
        if (!press.ExplicitForegroundPair || !previewTextOnly || enterprise || press.Owner.AppName!="微信")
            return IdleFocusResult.Denied;
        var originFocus=ProbeEditorOwner();
        if (!originFocus.CanInspectIdle || !press.FromPanelPresentation && originFocus.Editor!=press.ForegroundEditor)
            return IdleFocusResult.Denied;
        var area=WeChatIdleComposer.Probe(rect.Width,rect.Height,590+composerOffset,composerShift);
        var title=new Rectangle(WeChatDraftHeader.TitleX+composerShift,WeChatDraftHeader.TitleY,
            WeChatDraftHeader.TitleWidth(rect.Width,composerShift),WeChatDraftHeader.TitleHeight);
        bool SameVisibleFrame()=>samePending() && Current() && !DesktopLink.KeyDown(1) && !Interrupt() &&
            !DesktopLink.KeyDown(0x5b) && !DesktopLink.KeyDown(0x5c) &&
            OwnPane(title) && SameHeader() && Current() && samePending();
        bool SameBoundOwner()=>SameVisibleFrame() && ProbeEditorOwner()==originFocus;
        bool CurrentOwner()=>SameBoundOwner() && OwnPane(area);
        System.Drawing.Point? Locate()=>Capture(area.Left,area.Top,area.Width,area.Height,WeChatIdleComposer.Locate,null);
        if (!SameBoundOwner())
        { DraftTrace.Mark(DraftEvent.ForegroundPairIdleOwnerLost); return IdleFocusResult.Denied; }
        if (area.IsEmpty || !OwnPane(area))
        { DraftTrace.Mark(DraftEvent.ForegroundPairIdleUnknown); return IdleFocusResult.NotReady; }
        if (Locate() is not {} first)
        { DraftTrace.Mark(DraftEvent.ForegroundPairIdleUnknown); return IdleFocusResult.NotReady; }
        if (!CurrentOwner())
        { DraftTrace.Mark(DraftEvent.ForegroundPairIdleOwnerLost); return IdleFocusResult.Denied; }
        if (Locate()!=first)
        { DraftTrace.Mark(DraftEvent.ForegroundPairIdleUnknown); return IdleFocusResult.NotReady; }

        var point=new Point{X=origin.X+area.Left+first.X,Y=origin.Y+area.Top+first.Y};
        var dest=WindowFromPoint(point);
        var local=point;
        var rootThread=GetWindowThreadProcessId(press.Owner.Handle,out var rootPid);
        var thread=GetWindowThreadProcessId(dest,out var pid);
        if (rootPid!=press.Owner.ProcessId ||
            !OwnedIdleDestination(dest,GetAncestor(dest,2),press.Owner.Handle,thread,rootThread,pid,rootPid) ||
            !ScreenToClient(dest,ref local) || !GetClientRect(dest,out var client) ||
            local.X<0 || local.Y<0 || local.X>=client.Width || local.Y>=client.Height ||
            !CurrentOwner() || WindowFromPoint(point)!=dest)
        { DraftTrace.Mark(DraftEvent.ForegroundPairIdleOwnerLost); return IdleFocusResult.Denied; }

        // Target only the measured empty text field, never the desktop cursor,
        // a chat row, the send control, a saved point, or a background window.
        // Keep the release paired even if the target stalls handling the down.
        nint xy=(local.Y<<16)|local.X;
        const uint blockAbortIfHung=0x0003;
        DraftTrace.Mark(DraftEvent.ForegroundPairIdleFocusRequested);
        idleFocus=null;
        var downResult=SendMessageTimeoutW(dest,0x0201,1,xy,blockAbortIfHung,80,out _);
        var after=GetWindowThreadProcessId(dest,out var afterPid);
        if (!OwnedIdleDestination(dest,GetAncestor(dest,2),press.Owner.Handle,after,rootThread,afterPid,rootPid))
            return IdleFocusResult.Requested;
        var upResult=SendMessageTimeoutW(dest,0x0202,0,xy,blockAbortIfHung,80,out _);
        var live=ProbeEditorOwner();
        idleFocus=IdleFocusReceipt.Complete(press,dest,originFocus,live,downResult!=0,upResult!=0,SameVisibleFrame());
        DraftTrace.Mark(idleFocus!=null ? DraftEvent.ForegroundPairIdleFocusResult : DraftEvent.ForegroundPairIdleOwnerLost);
        return IdleFocusResult.Requested;
    }

    [DllImport("user32.dll")] static extern bool ScreenToClient(nint hwnd,ref Point point);
    [DllImport("user32.dll",ExactSpelling=true)] static extern nint SendMessageTimeoutW(
        nint hwnd,uint message,nuint wParam,nint lParam,uint flags,uint timeout,out nuint result);
}

// Positive identification of the empty, unfocused light-theme Qt text field.
// Both frame and disabled button positions are measured relative to the current
// editor, not the screen. Unknown versions/layouts, text, pictures, a live
// caret, and ambiguous or obstructed shapes must not initiate any mouse event.
internal static class WeChatIdleComposer
{
    internal static Rectangle Probe(int width,int height,int band,int shift=0)
    {
        int top=band-24;
        if (width is <WeChatComposerLayout.MinFrameWidth or >WeChatComposerLayout.MaxFrameWidth ||
            height is <680 or >1300 || top<0 || height-top is <135 or >385) return Rectangle.Empty;
        return new Rectangle(305+shift,top,width-315-shift,height-top-11);
    }

    internal static Point? Locate(Bitmap image)
    {
        int w=image.Width,h=image.Height;
        if (w is <335 or >WeChatComposerLayout.MaxIdleWidth || h is <124 or >374) return null;
        var pixels=ArrayPool<int>.Shared.Rent(w*h);
        try
        {
            var map=image.LockBits(new(0,0,w,h),ImageLockMode.ReadOnly,PixelFormat.Format32bppArgb);
            try
            {
                if (map.Stride!=w*4) return null;
                Marshal.Copy(map.Scan0,pixels,0,w*h);
            }
            finally { image.UnlockBits(map); }
            return Measure(w,h,(x,y)=>pixels[y*w+x]);
        }
        finally { ArrayPool<int>.Shared.Return(pixels,clearArray:true); }
    }

    static int Tone(int argb)
    {
        int r=(byte)(argb>>16),g=(byte)(argb>>8),b=(byte)argb;
        int m=Math.Min(r,Math.Min(g,b));
        return Math.Max(r,Math.Max(g,b))-m<=15 ? m : -1;
    }

    static Point? Measure(int w,int h,Func<int,int,int> pixel)
    {
        // Use only the neighbourhood of the measured editor top. A horizontal
        // edge in history or the input toolbar is not a valid editor border.
        if (WeChatComposerLayout.UniqueEditorBorder(92,48,(x,y)=>pixel(44+x,y)) is not int top) return null;
        int Edge(int start,int step,int count,Func<int,int,int> sample,int span)
        {
            for (int i=0;i<count;i++)
            {
                int at=start+i*step;
                bool match=true;
                for (int j=1;j<=4;j++)
                {
                    int k=span*j/5;
                    int e=Tone(sample(at,k));
                    if (e is <202 or >237 || Tone(sample(at+step*4,k))-e<7)
                    { match=false; break; }
                }
                if (match) return at;
            }
            return -1;
        }
        int bottom=Edge(h-2,-1,25,(y,x)=>pixel(x,y),w);
        if (bottom-top<95) return null;
        int span=bottom-top-38;
        int left=Edge(6,1,20,(x,y)=>pixel(x,top+y),span);
        int right=Edge(w-3,-1,24,(x,y)=>pixel(x,top+y),span);
        if (left<0 || right<0 || right-left<280) return null;

        // Disabled button: pale fill at both ends, darker neutral label,
        // surrounding space lighter still. A green send button is not idle.
        bool DisabledButton(int footer)
        {
            foreach(int dx in new[]{17,57})
            {
                int fill=Tone(pixel(right-dx,footer));
                if (fill is <225 or >243 || Tone(pixel(right-dx,footer-20))-fill<6) return false;
            }
            int label=0;
            for(int y=footer-8;y<=footer+8;y++)
            for(int x=right-51;x<right-22;x++)
            {
                int t=Tone(pixel(x,y));
                if (t<140 || t>244) return false;
                if (t<220) label++;
            }
            return label is >=28 and <=260;
        }
        bool button=false;
        // Native clients place the same disabled control a few pixels higher
        // in the taller composer. Keep the same grayscale/ink proof, measured
        // from the visible bottom edge, not from absolute screen coordinates.
        for(int rise=22;rise<=28 && !button;rise++) button=DisabledButton(bottom-rise);
        if (!button) return null;

        // It may draw a muted placeholder or nothing at all. Require a
        // completely blank canvas outside precisely the placeholder band
        // and the independently observed disabled send control. Do not read
        // any characters or retain pixel samples.
        int ink=0,x0=w,y0=h,x1=0,y1=0;
        for (int y=top+6;y<bottom-45;y++)
        for (int x=left+7;x<right-7;x++)
        {
            int t=Tone(pixel(x,y));
            if (t>=241) continue;
            if (t<187 || x<left+10 || x>left+165 || y<top+8 || y>top+40) return null;
            if (t>=235) continue;
            ink++;
            x0=Math.Min(x0,x); y0=Math.Min(y0,y); x1=Math.Max(x1,x); y1=Math.Max(y1,y);
        }
        if (ink!=0 && (ink is <180 or >1900 || x1-x0 is <110 or >150 || y1-y0 is <11 or >21)) return null;
        return new Point((left+right)/2,(top+bottom-45)/2);
    }
}
