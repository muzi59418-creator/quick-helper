using System;
using System.Drawing;
using System.Security.Cryptography;

namespace ReplyMate;

internal sealed partial class WeChatDraftQa
{
    // WM_ACTIVATE identifies the window that gave this exact sidebar its
    // foreground, not the conversation, cursor or permission to write.
    // This short in-memory receipt works even before the next timer tick.
    internal sealed record PanelArrival(TargetWindow Bound,DesktopLink.Rect Box,long When)
    {
        internal bool Allows(TargetWindow? current,nint sidebar,nint foreground,DesktopLink.Rect box,long now) =>
            sidebar!=0 && Bound.Handle!=0 && Bound.Handle!=sidebar && foreground==sidebar &&
            ReferenceEquals(current,Bound) && Box.Equals(box) &&
            now-When is >=0 and <=ArrowComposerWitness.ReturnLifetime;
    }

    PanelArrival? panelArrival;

    void RememberPanelArrival(bool active,nint source)
    {
        panelArrival=null;
        if (!active || !previewTextOnly || source==0 || source==sidebar ||
            boundCandidate?.Invoke(sidebar,false) is not {} bound || bound.AppName!="微信" ||
            bound.Handle!=source || !DesktopLink.Alive(bound) || !DesktopLink.IsWindowVisible(source) ||
            DesktopLink.GetDpiForWindow(source)!=96 || !DesktopLink.GetWindowRect(source,out var box))
            return;
        panelArrival=new(bound,box,Environment.TickCount64);
        DraftTrace.Mark(DraftEvent.ForegroundPairPanelArrival);
    }

    // Both windows are physically visible side by side. While our sidebar is
    // foreground, inspect only the still-visible native header, never an
    // overlapped or hidden background area. Keep only a transient hash.
    WeChatDraftHeader? CurrentPanelHeader(TargetWindow owner,DesktopLink.Rect box)
    {
        int w=WeChatDraftHeader.Width(box.Width);
        int x=box.Left+WeChatDraftHeader.X, y=box.Top+WeChatDraftHeader.Y;
        bool CurrentWindow() => DesktopLink.GetForegroundWindow()==sidebar &&
            DesktopLink.IsWindowVisible(sidebar) && !DesktopLink.IsIconic(sidebar) &&
            DesktopLink.IsWindowVisible(owner.Handle) && !DesktopLink.IsIconic(owner.Handle) &&
            DesktopLink.Alive(owner) && DesktopLink.GetDpiForWindow(owner.Handle)==96 &&
            DesktopLink.GetWindowRect(owner.Handle,out var bounds) && bounds.Equals(box);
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
        var header=CaptureAbsolute(x,y,w,WeChatDraftHeader.Height,WeChatDraftHeader.ReadVisibleTitle,null);
        return Owned() ? header : null;
    }

    bool AdoptLatestPanelPresentation(TargetWindow? required=null)
    {
        if (panelArrival is not {} arrival || required!=null && !ReferenceEquals(required,arrival.Bound) ||
            awaitingCaret is {FromPanelPresentation:true} ||
            !arrival.Allows(boundCandidate?.Invoke(sidebar,false),sidebar,DesktopLink.GetForegroundWindow(),
                arrival.Box,Environment.TickCount64) || mixedWatch!=null || returnGap.Active ||
            returningForCaret!=null || activating!=null || Interrupt() ||
            !WeChatAttachmentTrial.ClientVersionMatches(arrival.Bound.ProcessId,false)) return false;
        var header=CurrentPanelHeader(arrival.Bound,arrival.Box);
        if (header==null || header.SearchActive || !ReferenceEquals(panelArrival,arrival) ||
            !arrival.Allows(boundCandidate?.Invoke(sidebar,false),sidebar,DesktopLink.GetForegroundWindow(),
                arrival.Box,Environment.TickCount64))
        { DraftTrace.Mark(DraftEvent.ForegroundPairPanelTitleDenied); return false; }
        panelArrival=null; // one attempt per activation, regardless of outcome
        RevokeArrowWitness();
        Disarm();
        enterprise=false;
        rect=arrival.Box;
        origin=new Point {X=rect.Left,Y=rect.Top};
        target=arrival.Bound; proof=header.Title; verifiedAt=Environment.TickCount64;
        awaitingCaret=new(arrival.Bound,rect,proof,verifiedAt,WideCaret:true,ReturnFromOwnPanel:true,
            ExplicitForegroundPair:true,FromPanelPresentation:true);
        GestureBlock=null;
        DraftTrace.Mark(DraftEvent.ForegroundPairPanelAdopted);
        return true;
    }

    bool SamePanelPresentation(ComposerPress click) =>
        CurrentPanelHeader(click.Owner,click.Rect) is {SearchActive:false} visible &&
        CryptographicOperations.FixedTimeEquals(click.Title,visible.Title);
}
