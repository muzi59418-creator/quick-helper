using System;
using System.Drawing;
using System.Security.Cryptography;

namespace ReplyMate;

// A visible caret in the verified active composer identifies its current
// input even when WeChat focused it itself after chat selection. A physical
// pointer is optional and can only narrow an otherwise ambiguous caret scan.
// This is route evidence, not a send ticket. No draft content is retained.
internal sealed record ArrowComposerWitness(TargetWindow Owner,DesktopLink.Rect Rect,byte[] Header,nint Editor,
    WeChatDraftQa.Point? Pointer,int ComposerOffset,bool Parked=false,long IdleObservedAt=-1,int ComposerShift=0)
{
    internal const int ReturnLifetime=1250;
    internal bool Idle=>IdleObservedAt>=0;
    internal bool IdleFresh(long now)=>!Idle || now-IdleObservedAt is >=0 and <=ReturnLifetime;

    internal static ArrowComposerWitness? FromOwnedCaret(TargetWindow owner,DesktopLink.Rect rect,byte[] header,
        nint editor,WeChatDraftQa.Point? pointer,int offset,bool fullPaneCaret,bool nearPhysicalCaret,int shift=0)
    {
        if (editor==0 || !fullPaneCaret && (!nearPhysicalCaret || pointer==null)) return null;
        return new(owner,rect,header,editor,pointer,offset,ComposerShift:shift);
    }

    // An observed direct transition to our panel can preserve route identity
    // until that foreground episode ends, not permission to write later.
    internal ArrowComposerWitness? Park(TargetWindow? bound,nint previous,nint sidebar,nint foreground,
        DesktopLink.Rect bounds) =>
        ReferenceEquals(bound,Owner) && previous==Owner.Handle && sidebar!=0 && sidebar!=previous &&
        foreground==sidebar && Editor!=0 && Rect.Equals(bounds) ? (Parked ? this : this with {Parked=true}) : null;

    internal bool CanReturn(TargetWindow? bound,nint foreground,nint sidebar,DesktopLink.Rect bounds) =>
        ReferenceEquals(Owner,bound) && sidebar!=0 && Editor!=0 && Owner.Handle!=sidebar &&
        foreground==sidebar && Parked && Rect.Equals(bounds);

    internal bool Reproof(TargetWindow? bound,DesktopLink.Rect bounds,byte[]? header,nint editor) =>
        ReferenceEquals(Owner,bound) && Rect.Equals(bounds) && Editor==editor && header!=null &&
        CryptographicOperations.FixedTimeEquals(Header,header);
}

internal sealed partial class WeChatDraftQa
{
    ArrowComposerWitness? arrowWitness;
    long lastArrowWitnessProbe=-1;
    ArrowStage? lastWitnessTrace;
    bool witnessPointerInside;
    nint lastWitnessForeground;
    long lastWitnessForegroundAt=-1;

    void TraceWitness(ArrowStage stage)
    {
        if (lastWitnessTrace==stage) return;
        lastWitnessTrace=stage;
        WeChatArrowTrace.Mark(stage);
    }

    void RevokeArrowWitness()
    {
        if (arrowWitness!=null) TraceWitness(ArrowStage.ArrowWitnessRevoked);
        arrowWitness=null;
        witnessPointerInside=false;
    }

    // Documented WM_ACTIVATE on this sidebar. No focus hooks or writes to
    // another process. The prior HWND is independently matched, and a later
    // routed arrow must still prove the live returned composer.
    internal void ObserveArrowPanelActivation(bool active,nint other)
    {
        RememberPanelArrival(active,other);
        if(!active)
        {
            RevokeArrowWitness();
            return;
        }
        if (arrowWitness is not {} witness) return;
        if (other!=0 && other!=witness.Owner.Handle)
        {
            RevokeArrowWitness();
            return;
        }
        if (other==witness.Owner.Handle) TryParkOnOwnPanel(other);
    }

    void ObserveArrowWitness(nint foreground,bool pressed,long now)
    {
        if (panelArrival is {} arrival && foreground!=sidebar && now-arrival.When>100)
            panelArrival=null; // also catch missed native deactivate messages
        if (!previewTextOnly || nativeArrowWork!=null || mixedWatch!=null || returnGap.Active)
        {
            RevokeArrowWitness();
            lastWitnessTrace=null;
            lastWitnessForeground=0;
            lastWitnessForegroundAt=-1;
            return;
        }
        var previousForeground=lastWitnessForeground;
        lastWitnessForeground=foreground;
        lastWitnessForegroundAt=now;
        if (foreground==sidebar)
        {
            // Never read or refresh a background chat from the side panel.
            TryParkOnOwnPanel(previousForeground);
            return;
        }
        if (ForegroundDraftCandidate(foreground) is not {} owner || Interrupt() ||
            arrowWitness is {} stale && !ReferenceEquals(stale.Owner,owner))
        {
            RevokeArrowWitness();
            return;
        }
        if (arrowWitness?.Parked==true) RevokeArrowWitness();
        if (!GetCursorPos(out var cursor) || !DesktopLink.GetWindowRect(owner.Handle,out var box)) return;
        nint pointerRoot=GetAncestor(WindowFromPoint(cursor),2);
        var prior=arrowWitness;
        bool mightBeInComposer=pointerRoot==owner.Handle &&
            cursor.Y-box.Top>=box.Height-352 && cursor.Y-box.Top<box.Height-60 &&
            cursor.X-box.Left>=310 && cursor.X-box.Left<Math.Min(778,box.Width-16);
        // A chat-list or keyboard selection can already give WeChat a
        // focused composer. We must observe its native focus and live caret,
        // not require a second manual click inside that same editor.
        if (now-lastArrowWitnessProbe<(mightBeInComposer ? 65 : 120) &&
            (pressed==down || pointerRoot==sidebar) && (witnessPointerInside || !mightBeInComposer)) return;
        lastArrowWitnessProbe=now;
        if (ResolvePersonalComposerLayout(owner.Handle,box,true) is not {} layout)
        { RevokeArrowWitness(); return; }
        int offset=layout.Offset,shift=layout.Shift;
        bool pointerInside=mightBeInComposer &&
            PointerInPersonalComposer(cursor.X-box.Left,cursor.Y-box.Top,box.Width,box.Height,offset,shift);
        if (!pointerInside && pressed && pointerRoot!=sidebar)
        {
            if(arrowWitness!=null) TraceWitness(ArrowStage.ArrowWitnessOtherPress);
            RevokeArrowWitness();
            return;
        }
        if(pointerInside && !witnessPointerInside) TraceWitness(ArrowStage.ArrowWitnessPointer);
        witnessPointerInside=pointerInside;

        bool CrossedToOwnPanel()
        {
            if (DesktopLink.GetForegroundWindow()!=sidebar) return false;
            // The initial sample in this function saw the exact WeChat HWND.
            TryParkOnOwnPanel(foreground);
            return true;
        }
        var state=ProbeEditorOwner(owner,foreground);
        if (state.Editor==0)
        {
            if (!CrossedToOwnPanel())
            { arrowWitness=null; TraceWitness(ArrowStage.ArrowWitnessNativeOwnerDenied); }
            return;
        }
        int y=590+offset;
        var area=new Rectangle(305+shift,y,box.Width-339-shift,Math.Min(176,box.Height-y-65));
        Point? hint=pointerInside ? new Point {X=cursor.X-box.Left,Y=cursor.Y-box.Top} : null;
        Rectangle headerArea=new(WeChatDraftHeader.X,WeChatDraftHeader.Y,
            WeChatDraftHeader.Width(box.Width,shift),WeChatDraftHeader.Height);
        bool Owns(int x,int py)
        {
            var at=WindowFromPoint(new Point {X=box.Left+x,Y=box.Top+py});
            return at!=0 && GetAncestor(at,2)==owner.Handle;
        }
        bool StillNative() => DesktopLink.GetForegroundWindow()==owner.Handle &&
            DesktopLink.GetWindowRect(owner.Handle,out var actual) && actual.Equals(box) &&
            ProbeEditorOwner(owner,owner.Handle).Editor==state.Editor;
        bool Owned(Rectangle rect) => rect.Width>0 && rect.Height>0 && StillNative() &&
            Owns(rect.Left,rect.Top) && Owns(rect.Right-1,rect.Top) &&
            Owns(rect.Left,rect.Bottom-1) && Owns(rect.Right-1,rect.Bottom-1) &&
            Owns(rect.Left+rect.Width/2,rect.Top+rect.Height/2) && StillNative();
        T Sample<T>(Rectangle region,Func<Bitmap,T> visitor,T fallback) =>
            CaptureAbsolute(box.Left+region.Left,box.Top+region.Top,region.Width,region.Height,visitor,fallback);

        if (area.Width is <300 or >WeChatMixedCaret.MaxBand || area.Height<64 ||
            !Owned(headerArea) || Sample(headerArea,b=>WeChatDraftHeader.ReadVisibleTitle(b,shift),null) is not {SearchActive:false} frame)
        {
            if (!CrossedToOwnPanel())
            { arrowWitness=null; TraceWitness(ArrowStage.ArrowWitnessHeaderDenied); }
            return;
        }
        if (prior!=null)
        {
            if (prior.ComposerShift==shift && prior.ComposerOffset==offset && prior.Reproof(owner,box,frame.Title,state.Editor)) hint ??= prior.Pointer;
            else
            {
                // A live selection in the same Weixin HWND is a new composer
                // observation. Do not borrow the old room's pointer witness.
                arrowWitness=null;
            }
        }
        bool arrowHandoff=enableArrowHandoff?.Invoke()==true;
        bool fullCaret=arrowHandoff && Owned(area) && Sample(area,WeChatMixedCaret.HasVisibleCaret,false);
        bool nearCaret=arrowHandoff && !fullCaret && hint is {} p &&
            WeChatMixedCaret.NearPressArea(area,p.X,p.Y) is {} nearby && Owned(nearby) &&
            Sample(nearby,WeChatMixedCaret.HasVisibleCaret,false);
        var witnessed=ArrowComposerWitness.FromOwnedCaret(owner,box,frame.Title,state.Editor,hint,offset,fullCaret,nearCaret,shift);
        if (witnessed==null && !pressed && !down)
        {
            // A transition to our sidebar (including accessibility
            // activation) can precede WM_MOUSEACTIVATE. Retain only a fresh,
            // confirmed idle composer, never the previous chat's coordinates.
            // Re-read the editor in the foreground before any focus request.
            var idle=WeChatIdleComposer.Probe(box.Width,box.Height,y,shift);
            if (!idle.IsEmpty && Owned(idle) && Sample(idle,WeChatIdleComposer.Locate,null)!=null)
                witnessed=new(owner,box,frame.Title,state.Editor,null,offset,IdleObservedAt:now,ComposerShift:shift);
            else if(arrowWitness?.Idle==true)
                RevokeArrowWitness();
        }
        if (witnessed==null)
        {
            if (!CrossedToOwnPanel()) TraceWitness(ArrowStage.ArrowWitnessCaretNotVisible);
            return;
        }
        if (!StillNative() || pointerInside && GetAncestor(WindowFromPoint(cursor),2)!=owner.Handle ||
            !Owned(headerArea) || Sample(headerArea,b=>WeChatDraftHeader.ReadVisibleTitle(b,shift),null) is not {SearchActive:false} same ||
            !CryptographicOperations.FixedTimeEquals(frame.Title,same.Title) || !StillNative())
        {
            if (!CrossedToOwnPanel()) RevokeArrowWitness();
            return;
        }
        arrowWitness=witnessed;
        TraceWitness(witnessed.Pointer==null ? ArrowStage.ArrowWitnessPassiveReady : ArrowStage.ArrowWitnessReady);
    }

    void TryParkOnOwnPanel(nint previous=0)
    {
        if (arrowWitness is not {Parked:false} witness ||
            !witness.IdleFresh(Environment.TickCount64) ||
            !DesktopLink.GetWindowRect(witness.Owner.Handle,out var r)) return;
        var parked=witness.Park(boundCandidate?.Invoke(sidebar,false),
            previous==0 ? lastWitnessForeground : previous,sidebar,DesktopLink.GetForegroundWindow(),r);
        if (parked==null) return;
        arrowWitness=parked;
        WeChatArrowTrace.Mark(ArrowStage.ArrowWitnessPanelArrival);
    }

    bool IsParkedArrowWitness(ArrowComposerWitness? witness,TargetWindow owner)
    {
        ArrowStage? block=null;
        if (witness==null || !witness.Parked) block=ArrowStage.ArrowWitnessNoSample;
        else if (DesktopLink.GetForegroundWindow()!=sidebar) block=ArrowStage.ArrowWitnessWrongForeground;
        else if (!witness.IdleFresh(Environment.TickCount64)) block=ArrowStage.ArrowWitnessAgedOut;
        else if (!ReferenceEquals(witness,arrowWitness) || !ReferenceEquals(witness.Owner,owner) ||
            !ReferenceEquals(boundCandidate?.Invoke(sidebar,false),owner)) block=ArrowStage.ArrowWitnessBindingMismatch;
        else if (!DesktopLink.IsWindowVisible(sidebar) || DesktopLink.IsIconic(sidebar) ||
            !DesktopLink.Alive(owner) || !DesktopLink.IsWindowVisible(owner.Handle) || DesktopLink.IsIconic(owner.Handle))
            block=ArrowStage.ArrowWitnessWindowUnavailable;
        else if (DesktopLink.GetDpiForWindow(owner.Handle)!=96 || !DesktopLink.GetWindowRect(owner.Handle,out var box) ||
            !witness.CanReturn(owner,DesktopLink.GetForegroundWindow(),sidebar,box))
            block=ArrowStage.ArrowWitnessGeometryChanged;
        if (block!=null) WeChatArrowTrace.Mark(block.Value);
        return block==null;
    }

    bool AdoptParkedArrowWitness(ArrowComposerWitness witness,TargetWindow owner)
    {
        if (!IsParkedArrowWitness(witness,owner) || Interrupt() ||
            witness.Pointer is {} p && !PointerInPersonalComposer(p.X,p.Y,witness.Rect.Width,witness.Rect.Height,witness.ComposerOffset,witness.ComposerShift))
            return false;
        arrowWitness=null;
        Disarm();
        enterprise=false;
        rect=witness.Rect;
        origin=new Point { X=rect.Left,Y=rect.Top };
        composerOffset=witness.ComposerOffset; composerShift=witness.ComposerShift;
        target=witness.Owner;
        proof=witness.Header;
        verifiedAt=Environment.TickCount64;
        // Still unconfirmed; this cannot satisfy the draft preflight until
        // existing ReturnFromSidebar rereads the same real foreground editor.
        awaitingCaret=new(owner,rect,proof,Environment.TickCount64,witness.Editor,WideCaret:true,
            EditorPointer:witness.Pointer,ReturnFromOwnPanel:true,PassiveArrowCaret:witness.Pointer==null && !witness.Idle,
            ExplicitForegroundPair:witness.Idle);
        WeChatArrowTrace.Mark(ArrowStage.ArrowWitnessConsumed);
        return true;
    }
}
