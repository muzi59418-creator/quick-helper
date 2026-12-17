using System;
using System.Drawing;
using System.Security.Cryptography;

namespace ReplyMate;

internal sealed partial class WeChatDraftQa
{
    // WM_ACTIVATE identifies the window that gave this exact sidebar its
    // foreground, not the conversation, cursor or permission to write.
    // This episode-scoped receipt works even before the next timer tick.
    // It stores no title or input proof and authorizes no write. Each
    // distinct user gesture samples the visible title afresh.
    internal sealed record PanelArrival(TargetWindow Bound,DesktopLink.Rect Box,long When)
    {
        internal bool Allows(TargetWindow? current,nint sidebar,nint foreground,DesktopLink.Rect box,long now) =>
            sidebar!=0 && Bound.Handle!=0 && Bound.Handle!=sidebar && foreground==sidebar &&
            ReferenceEquals(current,Bound) && Box.Equals(box) && now>=When;

        // Windows may report no prior HWND during activation. Only a
        // directly preceding foreground sample can supply that missing
        // value. A known different origin is never ignored.
        internal static bool FromBound(nint bound,nint nativePrevious,nint lastForeground,long lastAt,long now) =>
            bound!=0 && (nativePrevious!=0 ? nativePrevious==bound :
                lastForeground==bound && lastAt>=0 && now-lastAt is >=0 and <=100);
    }

    PanelArrival? panelArrival;

    void RememberPanelArrival(bool active,nint source)
    {
        panelArrival=null;
        long now=Environment.TickCount64;
        if (!active || !previewTextOnly || source==sidebar ||
            boundCandidate?.Invoke(sidebar,false) is not {} bound || bound.AppName!="微信" ||
            !PanelArrival.FromBound(bound.Handle,source,lastWitnessForeground,lastWitnessForegroundAt,now) ||
            !DesktopLink.Alive(bound) || !DesktopLink.IsWindowVisible(bound.Handle) ||
            DesktopLink.GetDpiForWindow(bound.Handle)!=96 || !DesktopLink.GetWindowRect(bound.Handle,out var box))
            return;
        panelArrival=new(bound,box,now);
        DraftTrace.Mark(DraftEvent.ForegroundPairPanelArrival);
    }

    internal static WeChatComposerLayout.Profile? PanelGestureLayout(WeChatComposerLayout.Profile? fixedGestureLayout,
        Func<WeChatComposerLayout.Profile?> measure) => fixedGestureLayout ?? measure();

    // Both windows are physically visible side by side. While our sidebar is
    // foreground, inspect only the still-visible native header, never an
    // overlapped or hidden background area. Keep only a transient hash.
    WeChatDraftHeader? CurrentPanelHeader(TargetWindow owner,DesktopLink.Rect box,out WeChatComposerLayout.Profile layout,
        WeChatComposerLayout.Profile? fixedGestureLayout=null)
    {
        layout=default;
        bool CurrentWindow() => DesktopLink.GetForegroundWindow()==sidebar &&
            DesktopLink.IsWindowVisible(sidebar) && !DesktopLink.IsIconic(sidebar) &&
            DesktopLink.IsWindowVisible(owner.Handle) && !DesktopLink.IsIconic(owner.Handle) &&
            DesktopLink.Alive(owner) && DesktopLink.GetDpiForWindow(owner.Handle)==96 &&
            DesktopLink.GetWindowRect(owner.Handle,out var bounds) && bounds.Equals(box);
        // Before pairing, measure the still-visible geometry once. Rechecking
        // the same pending gesture samples only its already-measured header;
        // a paint of the background composer is not proof of a different chat.
        // TryFillCore measures the active original editor again before input.
        if ((PanelGestureLayout(fixedGestureLayout,()=>ResolvePersonalComposerLayout(owner.Handle,box,true,CurrentWindow))) is not {} measured)
            return null;
        layout=measured;
        int w=WeChatDraftHeader.Width(box.Width,measured.Shift);
        int x=box.Left+WeChatDraftHeader.X, y=box.Top+WeChatDraftHeader.Y;
        bool Owned()
        {
            if (!CurrentWindow()) return false;
            bool PointOwned(int px,int py)=>GetAncestor(WindowFromPoint(new Point{X=px,Y=py}),2)==owner.Handle;
            for (int dy=0;dy<WeChatDraftHeader.Height;dy+=8)
                for (int dx=0;dx<w;dx+=12)
                    if (!PointOwned(x+dx,y+dy)) return false;
            return PointOwned(x+w-1,y+WeChatDraftHeader.Height-1) && CurrentWindow();
        }
        if (box.Width is <WeChatComposerLayout.MinFrameWidth or >WeChatComposerLayout.MaxFrameWidth ||
            box.Height is <680 or >1300 || !Owned()) return null;
        var header=CaptureAbsolute(x,y,w,WeChatDraftHeader.Height,b=>WeChatDraftHeader.ReadVisibleTitle(b,measured.Shift),null);
        return Owned() ? header : null;
    }

    bool AdoptLatestPanelPresentation(TargetWindow? required=null)
    {
        if (panelArrival is not {} arrival || required!=null && !ReferenceEquals(required,arrival.Bound) ||
            !arrival.Allows(boundCandidate?.Invoke(sidebar,false),sidebar,DesktopLink.GetForegroundWindow(),
                arrival.Box,Environment.TickCount64) || mixedWatch!=null || returnGap.Active ||
            returningForCaret!=null || activating!=null || Interrupt() ||
            !WeChatAttachmentTrial.ClientVersionMatches(arrival.Bound.ProcessId,false)) return false;
        var header=CurrentPanelHeader(arrival.Bound,arrival.Box,out var layout);
        if (header==null || header.SearchActive || !ReferenceEquals(panelArrival,arrival) ||
            !arrival.Allows(boundCandidate?.Invoke(sidebar,false),sidebar,DesktopLink.GetForegroundWindow(),
                arrival.Box,Environment.TickCount64))
        { DraftTrace.Mark(DraftEvent.ForegroundPairPanelTitleDenied); return false; }
        // Disarm the previous gesture, not the ongoing foreground episode.
        // A row single-click or a previous timeout cannot poison the next
        // independent double-click while this same sidebar is still active.
        RevokeArrowWitness();
        Disarm();
        enterprise=false;
        rect=arrival.Box;
        composerShift=layout.Shift; composerOffset=layout.Offset;
        origin=new Point {X=rect.Left,Y=rect.Top};
        target=arrival.Bound; proof=header.Title; verifiedAt=Environment.TickCount64;
        awaitingCaret=new(arrival.Bound,rect,proof,verifiedAt,WideCaret:true,ReturnFromOwnPanel:true,
            ExplicitForegroundPair:true,FromPanelPresentation:true);
        GestureBlock=null;
        DraftTrace.Mark(DraftEvent.ForegroundPairPanelAdopted);
        return true;
    }

    WeChatDraftHeader? GesturePanelHeader(ComposerPress click) =>
        CurrentPanelHeader(click.Owner,click.Rect,out _,new(composerOffset,composerShift));
    bool SamePanelPresentation(ComposerPress click) =>
        WeChatDraftHeader.GestureFailure(GesturePanelHeader(click),click.Title,DesktopLink.GetForegroundWindow()==sidebar)==null;
}
