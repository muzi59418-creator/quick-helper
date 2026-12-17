using System.Collections.Generic;
using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace ReplyMate;

// This seam routes list gestures only. It contains no send command and cannot authorize sends.
internal interface IListDraftGuard
{
    long GestureEpoch => 0;
    bool ProtectMouseActivation();
    bool PreserveForegroundForDraftPair()=>false;
    bool QaListGestureAllowed();
    bool QaDoubleClickAllowed()=>QaListGestureAllowed();
    bool QaFirstClickAllowed()=>QaDoubleClickAllowed();
    bool QaSecondClickAllowed(string id,int timestamp)=>QaDoubleClickAllowed();
    Task<bool> TryDoubleClick(string text)=>TryFill(text,true);
    void CancelAppend() {}
    void RowPress(string id,int timestamp) {}
    void RowRelease(string id,int timestamp) {}
    string? GestureBlock { get; }
    Task<bool> TryFill(string text,bool fromListGesture);
    string? ClipboardBlock { get; }
    string AppLabel { get; }
    bool UsedDirectInput { get; }
}

internal sealed partial class WeChatDraftQa : IDisposable,IListDraftGuard
{
    internal const int ArmKeyId = 73;
    internal const int CheckKeyId = 74;
    // Prioritize the transition sample over background layout/probe callbacks.
    // The extra tick checks only the button state; do not double screen sampling.
    readonly DispatcherTimer timer = new(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(8) };
    long observedAt = -1;
    readonly IntPtr sidebar;
    TargetWindow? target;
    DesktopLink.Rect rect;
    Point origin;
    bool enterprise;
    int composerOffset, composerShift;
    byte[]? proof;
    long verifiedAt = -1;
    bool down;
    bool allowed;
    bool foregroundCaretOnly;
    nint foregroundEvidenceEditor;
    long lastForegroundCaretProbe=-1;
    long lastEditorAt = -1;
    long pendingEditorClickAt = -1;
    ComposerPress? confirmedPhysicalCaret;
    readonly bool hasHotkeys;
    readonly bool previewTextOnly;
    readonly bool useQaArrowClipboard;
    readonly Func<bool>? enableArrowHandoff;
    readonly Func<IntPtr,bool,TargetWindow?>? boundCandidate;
    internal sealed record ComposerPress(TargetWindow Owner,DesktopLink.Rect Rect,byte[] Title,long At,nint ForegroundEditor=0,
        bool WideCaret=false,Point? EditorPointer=null,bool ReturnFromOwnPanel=false,bool PassiveArrowCaret=false,
        bool ExplicitForegroundPair=false,bool FromPanelPresentation=false)
    {
        internal bool MayReturnFromOwnPanel => ForegroundEditor==0 ||
            ReturnFromOwnPanel && WideCaret && (EditorPointer!=null || PassiveArrowCaret || ExplicitForegroundPair);
        internal bool Fresh(long now)=>ReturnFromOwnPanel
            ? At>=0 && now-At is >=0 and <=ArrowComposerWitness.ReturnLifetime : AutoClickIsFresh(At,now);
        internal bool Matches(TargetWindow? owner,DesktopLink.Rect rect,byte[]? title,long now) =>
            ReferenceEquals(Owner,owner) && Rect.Equals(rect) && Fresh(now) &&
            title != null && CryptographicOperations.FixedTimeEquals(Title,title);

        // A new arrow click may use a previous physical pointer only as an
        // optical hint, and only in the currently observed native composer.
        // A changed conversation/focus merely drops that old hint.
        internal Point? ArrowPointerFor(TargetWindow owner,DesktopLink.Rect frame,byte[] title,nint editor,long now) =>
            editor!=0 && (ForegroundEditor==0 || editor==ForegroundEditor) &&
            Matches(owner,frame,title,now) ? EditorPointer : null;

        // null = abort, false = only the blink may be retried, true = freshly witnessed.
        internal bool? Confirm(TargetWindow? owner,DesktopLink.Rect rect,byte[]? title,long now,
            bool sameForeground,bool searchActive,bool caretVisible,bool ownSidebarHandoff=false,nint editor=0,
            nint requestedEditor=0) =>
            searchActive || !Matches(owner,rect,title,now) ? null :
            ForegroundEditor!=0 && (!sameForeground || editor!=ForegroundEditor && (editor==0 || editor!=requestedEditor)) ? null :
            ForegroundEditor==0 && requestedEditor!=0 && editor!=requestedEditor && (editor!=0 || caretVisible) ? null :
            sameForeground ? caretVisible : ownSidebarHandoff ? false : null;

        // A matched list gesture may request one return, never a paste. This
        // cannot manufacture evidence from a sidebar caret or restart the clock.
        internal async Task<bool> RecheckFromSidebar(IntPtr sidebar,Func<bool> sameEpoch,
            Func<IntPtr> foreground,Func<IntPtr,bool> request,Func<long> clock,
            Func<bool?> inspect,Func<int,Task> delay,ReturnGap? gap=null)
        {
            bool Fresh() => sameEpoch() && this.Fresh(clock());
            if (!MayReturnFromOwnPanel || !await ReturnFromSidebar(sidebar,Owner.Handle,Fresh,foreground,request,delay,gap)) return false;
            for (int i=0;i<35 && Fresh() && foreground()==Owner.Handle;i++)
            {
                var seen=inspect();
                if (seen==null) return false;
                if (seen==true) return Fresh() && foreground()==Owner.Handle;
                await delay(25);
            }
            return false;
        }
    }
    ComposerPress? autoPending, awaitingCaret, returningForCaret;
    // A destination validated at the beginning and end of a slow image
    // conversion can still have lost focus in between. Latch observed changes;
    // returning to the same chat cannot resume a partially entered phrase.
    internal sealed class MixedWatch(nint owner,nint editor,bool held)
    {
        bool permitRelease=held;
        internal bool Cancelled { get; private set; }
        internal void Cancel() => Cancelled=true;
        internal bool Observe(nint foreground,nint focus,bool pressed,bool interrupt)
        {
            if (Cancelled || foreground==0 || foreground!=owner || focus==0 || focus!=editor ||
                interrupt || pressed && !permitRelease) Cancelled=true;
            if (!pressed) permitRelease=false;
            return !Cancelled;
        }
    }
    MixedWatch? mixedWatch;
    // Only an actual held button over the attached editor, with our own panel
    // foreground, may wait for mouse activation. This is NOT a ComposerPress.
    // It never reads the background window, requests focus or supplies a title.
    internal sealed record ActivationPress(TargetWindow Owner,DesktopLink.Rect Rect,Point AtPoint,long At)
    {
        // false: still on the panel, true: observe a new foreground witness NOW,
        // null: irrevocably discard. The original down starts both deadlines.
        internal bool? Observe(TargetWindow? bound,DesktopLink.Rect box,Point p,IntPtr hitRoot,
            IntPtr sidebar,IntPtr foreground,bool held,long now)
        {
            if (!held || At<0 || now<At || now-At>100 || sidebar==IntPtr.Zero || Owner.Handle==sidebar ||
                Owner.Handle==IntPtr.Zero || !ReferenceEquals(bound,Owner) || !Supported(bound) ||
                Owner.AppName!="微信" || hitRoot!=Owner.Handle || !Rect.Equals(box) ||
                Math.Abs((long)p.X-AtPoint.X)>3 || Math.Abs((long)p.Y-AtPoint.Y)>3 ||
                PersonalComposerOffset(box.Width,box.Height,true) is not int offset ||
                !PointerInPersonalComposer(p.X-box.Left,p.Y-box.Top,box.Width,box.Height,offset)) return null;
            return foreground==sidebar ? false : foreground==Owner.Handle ? true : null;
        }
    }
    ActivationPress? activating;
    internal const string RetryHint="未确认微信输入框";
    internal event Action<TargetWindow>? FreshComposer;

    internal static bool PointerInPersonalComposer(int x,int y,int width,int height,int offset,int shift=0) =>
        x >= 310+shift && x < (shift==0 ? Math.Min(778,width-16) : width-16) &&
        y >= 590+offset && y < Math.Min(755+offset,height-60);
    internal static bool AutoClickIsFresh(long stamp,long now) => stamp >= 0 && now >= stamp && now-stamp <= 850;
    public long GestureEpoch { get; private set; }
    internal bool IsArmed => awaitingCaret == null && TargetMatches();
    internal string ConfirmationFailure { get; private set; } = "输入框尚未核对";
    bool FailConfirmation(string reason) { ConfirmationFailure = reason; return false; }
    internal WeChatDraftQa(IntPtr sidebar, bool enableHotkeys = true, bool previewTextOnly = false,
        Func<IntPtr,bool,TargetWindow?>? boundCandidate = null,bool useQaArrowClipboard=false,Func<bool>? enableArrowHandoff=null)
    {
        this.sidebar = sidebar;
        hasHotkeys = enableHotkeys;
        this.previewTextOnly = previewTextOnly;
        this.boundCandidate = boundCandidate;
        this.useQaArrowClipboard=useQaArrowClipboard;
        this.enableArrowHandoff=enableArrowHandoff;
        DraftTrace.Start(previewTextOnly && !enableHotkeys);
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

    internal bool Arm(TargetWindow? supplied, bool requireVisibleCaret = false) =>
        Arm(supplied,requireVisibleCaret,null);

    bool Arm(TargetWindow? supplied, bool requireVisibleCaret, ComposerPress? click)
    {
        if (allowed) DraftTrace.Mark(DraftEvent.BindingRearm,lastEditorAt);
        Disarm();
        if (supplied == null || !Supported(supplied) || DesktopLink.GetForegroundWindow() != supplied.Handle ||
            !DesktopLink.Alive(supplied) || !DesktopLink.GetWindowRect(supplied.Handle, out rect))
            return FailConfirmation("微信未在前台或窗口已变化");
        if (DesktopLink.GetDpiForWindow(supplied.Handle) != 96)
            return FailConfirmation("此测试入口尚未支持当前显示缩放");
        enterprise = string.Equals(supplied.ProcessName, "WXWork", StringComparison.OrdinalIgnoreCase);
        if (previewTextOnly && (enterprise || !requireVisibleCaret ||
            !WeChatAttachmentTrial.ClientVersionMatches(supplied.ProcessId, false))) return FailConfirmation("当前微信版本不在文字草稿试用范围内");
        if (enterprise)
        {
            origin = default;
            if (!GetClientRect(supplied.Handle, out var client) || !ClientToScreen(supplied.Handle, ref origin) ||
                !WeChatQaSamples.WeComLayoutSupported(client.Width, client.Height) ||
                !IsWeComEditor(supplied.Handle, supplied.ProcessId)) return false;
        }
        else
        {
            if (ResolvePersonalComposerLayout(supplied.Handle,rect,previewTextOnly) is not {} layout)
                return FailConfirmation($"当前微信窗口布局尚未验收（{rect.Width}×{rect.Height}）");
            composerOffset=layout.Offset; composerShift=layout.Shift;
            origin = new Point { X = rect.Left, Y = rect.Top };
            if (SearchActive()) return FailConfirmation("搜索框仍处于活动状态");
            if (requireVisibleCaret && !Caret())
            {
                if (click == null) return FailConfirmation("未看到消息输入框光标");
                // Keep focus in the chat during a blink. This is NOT permission
                // to fill: only a visible caret in this same session can grant it.
                awaitingCaret=click.EditorPointer!=null ? click with {WideCaret=true} : click;
            }
        }
        proof = CaptureTitle();
        if (proof == null || click!=null && (!click.Matches(supplied,rect,proof,Environment.TickCount64) ||
            DesktopLink.GetForegroundWindow()!=supplied.Handle))
        {
            Disarm();
            return FailConfirmation("无法核对当前会话标题");
        }
        ConfirmationFailure = "";
        verifiedAt = Environment.TickCount64;
        target = supplied;
        // The preview button confirms a currently visible caret in this exact
        // conversation. Losing foreground or changing its title still cancels.
        if (previewTextOnly && awaitingCaret==null) { allowed = true; lastEditorAt = verifiedAt; }
        return true;
    }

    internal static int? PersonalComposerOffset(int width, int height, bool preview) =>
        Math.Abs(width - 806) < 18 && Math.Abs(height - 836) < 18 ? 0 :
        // GetWindowRect includes the invisible resize frame, unlike the
        // visible 778×912 compositor image; allow only that narrow range.
        preview && width is >= 767 and <= 805 && height is >= 897 and <= 938
            ? 84 + Math.Clamp(height - 912, -5, 3) :
        // The live Weixin 4.2.1.49 frame measures 792x944 including the
        // invisible resize border (visible capture 778x937), at 96 DPI.
        // Admit only the measured one-pixel tolerance for this profile.
        preview && width is >= 791 and <= 793 && height is >= 943 and <= 945
            ? 109 + (height - 944) : null;

    internal static bool Supported(TargetWindow? w) => w != null && DesktopLink.EditionAllows(w) &&
        (w.AppName == "微信" && string.Equals(w.ProcessName,"Weixin",StringComparison.OrdinalIgnoreCase) ||
         w.AppName == "企业微信" && string.Equals(w.ProcessName,"WXWork",StringComparison.OrdinalIgnoreCase));
    public string AppLabel => enterprise ? "企微" : "微信";

    internal void EndBoundWindow()
    {
        // Latch failure; an old asynchronous operation must not resume even
        // if the same HWND/pane returns before its next compositor sample.
        mixedWatch?.Cancel();
        stagedImage=null;
        panelArrival=null;
        RevokeArrowWitness();
        lastArrowWitnessProbe=-1;
        lastWitnessForeground=0;
        lastWitnessForegroundAt=-1;
        returnGap.End();
        Disarm();
    }

    internal void Disarm()
    {
        CancelAppend();
        idleFocus=null;
        GestureEpoch++;
        target = null; proof = null; verifiedAt = -1; confirmedPhysicalCaret=null;
        autoPending = awaitingCaret = null;
        activating = null;
        allowed = false; foregroundCaretOnly=false; foregroundEvidenceEditor=0;
        lastEditorAt = -1; pendingEditorClickAt = -1;
    }

    bool TargetMatches() => target != null && proof != null && WeChatQaSamples.VerifiedSessionIsCurrent(verifiedAt, Environment.TickCount64) &&
        DesktopLink.Alive(target) &&
        !DesktopLink.IsIconic(target.Handle) && DesktopLink.IsWindowVisible(target.Handle) &&
        DesktopLink.GetDpiForWindow(target.Handle) == 96 && DesktopLink.GetWindowRect(target.Handle,out var r) &&
        r.Left == rect.Left && r.Top == rect.Top && r.Right == rect.Right && r.Bottom == rect.Bottom;

    bool Current() => TargetMatches() && DesktopLink.GetForegroundWindow() == target!.Handle;
    bool ParkFreshProofOnOwnSidebar(nint observedForeground,nint failedForeground,bool sameWindowAtFailure)
    {
        var bound=target;
        var consent=proof;
        var previousEpoch=GestureEpoch;
        var previousCaret=lastEditorAt;
        if (bound==null || consent==null || !allowed || !sameWindowAtFailure || failedForeground!=sidebar ||
            DesktopLink.GetForegroundWindow()!=sidebar ||
            !WeChatQaSamples.CanReturnToBoundEditor(true,previousCaret,Environment.TickCount64)) return false;
        bool sameLiveBinding=TargetMatches() &&
            ReferenceEquals(boundCandidate?.Invoke(sidebar,false),bound) &&
            ReferenceEquals(target,bound) && ReferenceEquals(proof,consent) &&
            GestureEpoch==previousEpoch && lastEditorAt==previousCaret && allowed;
        bool ownVisibleSidebar=DesktopLink.IsWindowVisible(sidebar) && !DesktopLink.IsIconic(sidebar);
        return WeChatQaSamples.CanParkFreshProofOnOwnSidebar(observedForeground,failedForeground,DesktopLink.GetForegroundWindow(),
            bound.Handle,sidebar,sameWindowAtFailure,sameLiveBinding,ownVisibleSidebar,previousCaret,Environment.TickCount64);
    }
    public bool ProtectMouseActivation()
    {
        bool current=Current();
        DraftTrace.Mark(current ? DraftEvent.ProtectEligible : DraftEvent.ProtectIneligible,lastEditorAt);
        return current;
    }
    // Used only by the native draft-row hit test. Keeping focus on Weixin
    // after Send has consumed a binding cannot authorize any input.
    public bool PreserveForegroundForDraftPair() =>
        ForegroundDraftCandidate(DesktopLink.GetForegroundWindow())!=null;
    // Only the original unconfirmed mouse-down survives our own pre-activation.
    // Never inspect another window's pixels, set allowed or seed lastEditorAt here.
    bool PendingAtSidebar(ComposerPress click) =>
        click.MayReturnFromOwnPanel && previewTextOnly && !enterprise && !allowed && lastEditorAt<0 &&
        ReferenceEquals(click,awaitingCaret) && TargetMatches() &&
        sidebar!=IntPtr.Zero && DesktopLink.IsWindowVisible(sidebar) && !DesktopLink.IsIconic(sidebar) &&
        DesktopLink.GetForegroundWindow()==sidebar && click.Matches(target,rect,proof,Environment.TickCount64);

    public bool QaListGestureAllowed()
    {
        CancelAppend(); // arrow and every other non-double-click request
        if (foregroundCaretOnly) { GestureBlock=RetryHint; return false; }
        return OriginalGesture();
    }
    bool OriginalGesture()
    {
        GestureBlock = null;
        if (!TargetMatches())
        {
            DraftTrace.Mark(DraftEvent.NoBinding,lastEditorAt);
            if (awaitingCaret!=null || previewTextOnly && allowed) Disarm();
            GestureBlock = previewTextOnly ? RetryHint : "测试会话或窗口位置已变化";
            return false;
        }
        var foreground = DesktopLink.GetForegroundWindow();
        if (foreground == target!.Handle)
        {
            if (previewTextOnly && !allowed && awaitingCaret==null)
            { DraftTrace.Mark(DraftEvent.FillNoConsent,lastEditorAt); GestureBlock=RetryHint; return false; }
            DraftTrace.Mark(DraftEvent.Foreground,lastEditorAt); return true;
        }
        if (foreground==sidebar && awaitingCaret is {} pending &&
            ReferenceEquals(boundCandidate?.Invoke(foreground,false),target) && PendingAtSidebar(pending))
        {
            // This permits pairing the two clicks on the same row and epoch ONLY.
            DraftTrace.Mark(DraftEvent.BlinkSidebar);
            return true;
        }
        if (awaitingCaret!=null) Disarm();
        if ((!previewTextOnly || allowed) &&
            WeChatQaSamples.CanReturnToBoundEditor(foreground == sidebar, lastEditorAt, Environment.TickCount64))
        { DraftTrace.Mark(DraftEvent.RecentSidebar,lastEditorAt); return true; }
        DraftTrace.Mark(foreground!=sidebar ? DraftEvent.OtherForeground :
            lastEditorAt<0 ? DraftEvent.NoSidebarProof : DraftEvent.OldSidebarProof,lastEditorAt);
        if (previewTextOnly) allowed=false; // A rejected pair cannot revive an old click.
        GestureBlock = foreground != sidebar ? "已切到其他窗口" :
            previewTextOnly ? RetryHint : "侧栏没有收到本次输入框的有效光标";
        return false;
    }
    public string? GestureBlock { get; private set; }
    // Regular portable use: a real click in the attached foreground composer
    // can replace the extra confirmation button. Never arm from a list click,
    // from another window, or from a stale coordinate after a resize.
    void ObservePortableClick(bool pressed, IntPtr foreground,long sampleAt)
    {
        if (!previewTextOnly || boundCandidate == null) return;
        var candidate = boundCandidate(foreground,pressed && !down);
        if (activating!=null || pressed && !down && foreground==sidebar && candidate?.AppName=="微信")
        {
            // If mouse-down beat foreground activation, never infer a click from
            // pointer drift, the unreliable low bit, or a later visible caret.
            var prior=activating;
            activating=null;
            if (!pressed || candidate==null || foreground!=sidebar && foreground!=candidate.Handle) return;
            if (!GetCursorPos(out var pt) || !DesktopLink.GetWindowRect(sidebar,out var panel))
            { DraftTrace.Mark(DraftEvent.BindingActivationCheckFailed,lastEditorAt); Disarm(); return; }
            if (pt.X>=panel.Left && pt.X<panel.Right && pt.Y>=panel.Top && pt.Y<panel.Bottom) return;
            if (prior==null)
            { DraftTrace.Mark(DraftEvent.BindingActivationOutside,lastEditorAt); Disarm(); }
            if (!DesktopLink.IsWindowVisible(candidate.Handle) || DesktopLink.IsIconic(candidate.Handle) ||
                !DesktopLink.GetWindowRect(candidate.Handle,out var area) ||
                PersonalComposerOffset(area.Width,area.Height,true) is not int shift ||
                !PointerInPersonalComposer(pt.X-area.Left,pt.Y-area.Top,area.Width,area.Height,shift) ||
                !DesktopLink.Alive(candidate) || DesktopLink.GetDpiForWindow(candidate.Handle)!=96) return;
            var wait=prior ?? new ActivationPress(candidate,area,pt,sampleAt);
            var hit=WindowFromPoint(pt);
            var state=wait.Observe(candidate,area,pt,hit==IntPtr.Zero ? hit : GetAncestor(hit,2),
                sidebar,foreground,DesktopLink.KeyDown(1),Environment.TickCount64);
            if (state==false)
            {
                var latest=DesktopLink.GetForegroundWindow();
                if (latest!=sidebar && latest!=candidate.Handle) return;
                if (prior==null) DraftTrace.Mark(DraftEvent.ActivationPending);
                activating=wait;
            }
            else if (state==true && prior!=null && DesktopLink.GetForegroundWindow()==candidate.Handle)
            {
                DraftTrace.Mark(DraftEvent.ActivationHeld);
                WitnessPress(candidate,area,wait.At,wait.AtPoint);
            }
            return;
        }
        if (candidate == null || candidate.AppName != "微信" || candidate.Handle != foreground ||
            !DesktopLink.IsWindowVisible(candidate.Handle) || DesktopLink.IsIconic(candidate.Handle))
        {
            if (autoPending!=null) DraftTrace.Mark(DraftEvent.LostPress,lastEditorAt);
            autoPending = null; return;
        }
        if (pressed && !down)
        {
            autoPending = null;
            if (!GetCursorPos(out var p) || !DesktopLink.GetWindowRect(sidebar,out var side))
            { DraftTrace.Mark(DraftEvent.BindingComposePointerUnavailable,lastEditorAt); Disarm(); return; }
            if (p.X>=side.Left && p.X<side.Right && p.Y>=side.Top && p.Y<side.Bottom) return;
            // Never borrow an older title or editor proof for a new click.
            var hadEditor=allowed;
            if (hadEditor) DraftTrace.Mark(DraftEvent.BindingComposePressReplaces,lastEditorAt);
            Disarm();
            if (DesktopLink.GetWindowRect(candidate.Handle,out var box)
                && ResolvePersonalComposerLayout(candidate.Handle,box,true) is {} layout
                && PointerInPersonalComposer(p.X-box.Left,p.Y-box.Top,box.Width,box.Height,layout.Offset,layout.Shift)
                && Supported(candidate) && DesktopLink.Alive(candidate)
                && DesktopLink.GetDpiForWindow(candidate.Handle)==96 && DesktopLink.GetForegroundWindow()==foreground)
            {
                WitnessPress(candidate,box,sampleAt,p);
            }
            else if (hadEditor) DraftTrace.Mark(DraftEvent.OutsidePress);
        }
        if (autoPending is not { } pending) return;
        if (!ReferenceEquals(pending.Owner,candidate) || !AutoClickIsFresh(pending.At,Environment.TickCount64) ||
            !DesktopLink.GetWindowRect(candidate.Handle,out var current) || !pending.Rect.Equals(current))
        { DraftTrace.Mark(DraftEvent.MovedOrExpired); autoPending = null; return; }
        if (!pressed)
        {
            bool armed=Arm(candidate,true,pending);
            WeChatArrowTrace.Mark(!armed ? ArrowStage.PhysicalPressRefused :
                awaitingCaret!=null ? ArrowStage.PhysicalPressCaretPending : ArrowStage.PhysicalPressReady);
            DraftTrace.Mark(!armed ? DraftEvent.ReleaseDenied :
                awaitingCaret!=null ? DraftEvent.BlinkPending : DraftEvent.Ready,lastEditorAt);
            if (armed && allowed) FreshComposer?.Invoke(candidate);
        }
    }

    void WitnessPress(TargetWindow candidate,DesktopLink.Rect box,long at,Point cursor)
    {
        origin=new Point { X=box.Left,Y=box.Top };
        DraftTrace.Mark(DraftEvent.ComposerDown);
        // Save only the physical press relative to the verified owned window.
        // This hint never supplies focus, enables input or enters diagnostics.
        if (GetAncestor(WindowFromPoint(cursor),2)==candidate.Handle && CaptureTitle(box.Width) is byte[] title &&
            DesktopLink.GetForegroundWindow()==candidate.Handle && AutoClickIsFresh(at,Environment.TickCount64))
        {
            autoPending=new(candidate,box,title,at,EditorPointer:new Point {X=cursor.X-box.Left,Y=cursor.Y-box.Top});
            WeChatArrowTrace.Mark(ArrowStage.PhysicalPressOwned);
        }
        else DraftTrace.Mark(DraftEvent.ReleaseDenied);
    }

    // A list press during the blink must not cancel a real composer click. Never
    // extend the original 850 ms or let a sidebar press manufacture permission.
    // A WPF mouse-down can move the foreground between the timer's initial
    // sample and either capture. Only suspend the same unconfirmed press on
    // our bound panel. Do not grant evidence here, extend its deadline, read
    // the background, or accept a second handoff during a return.
    bool HoldSidebarBlink(ComposerPress click)
    {
        if (returningForCaret!=null || !PendingAtSidebar(click) ||
            !ReferenceEquals(boundCandidate?.Invoke(sidebar,false),click.Owner)) return false;
        DraftTrace.Mark(DraftEvent.BlinkHandoff);
        return true;
    }
    bool? InspectAwaitingCaret(ComposerPress click,out nint observedEditor)
    {
        observedEditor=0;
        if (!TargetMatches()) return null;
        var active=DesktopLink.GetForegroundWindow();
        if (active!=click.Owner.Handle)
        {
            if (active==sidebar && HoldSidebarBlink(click)) return false;
            DraftTrace.Mark(DraftEvent.LostFocus);
            return null;
        }
        var frame=CaptureHeader();
        bool search=frame?.SearchActive!=false;
        active=DesktopLink.GetForegroundWindow();
        bool caret=false;
        nint editor=0;
        if (!search && active==click.Owner.Handle)
        {
            if (click.ForegroundEditor==0 && !click.WideCaret) caret=Caret();
            else
            {
                var native=ProbeEditorOwner();
                if (!native.CanInspectIdle) return null;
                editor=native.Editor;
                nint requested=RequestedIdleEditor(click);
                caret=editor!=0 && (click.ForegroundEditor==0 || editor==click.ForegroundEditor || editor==requested) &&
                    OwnPane(StartingCaretPane()) && (click.WideCaret ?
                        MixedContinuationCaret(editor,ordinaryArrow:true,
                            nearPress:editor==click.ForegroundEditor ? click.EditorPointer : null) : Caret());
                if (caret && editor!=EditorOwner()) caret=false;
                if (caret && click.WideCaret) WeChatArrowTrace.Mark(ArrowStage.WideCaretWitnessed);
            }
            active=DesktopLink.GetForegroundWindow();
        }
        if (!TargetMatches()) return null;
        var now=Environment.TickCount64;
        var result=click.Confirm(target,rect,frame?.Title,now,active==click.Owner.Handle,search,caret,
            active==sidebar && !search && HoldSidebarBlink(click),editor,RequestedIdleEditor(click));
        if (result==null && click.WideCaret)
            WeChatArrowTrace.Mark(click.Fresh(now) ? ArrowStage.WideCaretLost : ArrowStage.WideCaretExpired);
        if (result==null)
            DraftTrace.Mark(search ? DraftEvent.SearchBlocked : !AutoClickIsFresh(click.At,now)
                ? DraftEvent.BlinkExpired : click.ForegroundEditor!=0 && editor!=click.ForegroundEditor
                    ? DraftEvent.ForegroundPairLost : DraftEvent.TitleChanged);
        if(result==true) observedEditor=editor;
        return result;
    }
    void ConfirmCaret(ComposerPress click,nint observedEditor)
    {
        if (!ReferenceEquals(awaitingCaret,click)) return;
        var active=DesktopLink.GetForegroundWindow();
        if (active!=click.Owner.Handle || !TargetMatches() || !click.Matches(target,rect,proof,Environment.TickCount64))
        {
            if (active==sidebar && HoldSidebarBlink(click)) return;
            DraftTrace.Mark(DraftEvent.BlinkDenied); Disarm(); return;
        }
        // Use the exact hwnd that passed the optical caret sample, not a
        // fresh but unproven focused child that may have appeared since it.
        var editor=click.WideCaret ? observedEditor : click.ForegroundEditor;
        nint requested=RequestedIdleEditor(click);
        if (click.WideCaret && (editor==0 || EditorOwner()!=editor ||
            click.ForegroundEditor!=0 && editor!=click.ForegroundEditor && editor!=requested ||
            click.ForegroundEditor==0 && requested!=0 && editor!=requested ||
            !SameHeader() || EditorOwner()!=editor))
        { DraftTrace.Mark(DraftEvent.ForegroundPairLost); Disarm(); return; }
        if (click.WideCaret && click.EditorPointer!=null && editor==click.ForegroundEditor) confirmedPhysicalCaret=click;
        idleFocus=null;
        awaitingCaret=null; allowed=true; foregroundCaretOnly=editor!=0;
        foregroundEvidenceEditor=editor; lastEditorAt=Environment.TickCount64;
        DraftTrace.Mark(DraftEvent.Ready,lastEditorAt);
        if (previewTextOnly) FreshComposer?.Invoke(click.Owner);
    }
    void ObserveAwaitingCaret(ComposerPress click)
    {
        if ((click.ForegroundEditor!=0 || click.ExplicitForegroundPair) && Interrupt())
        { DraftTrace.Mark(DraftEvent.ForegroundPairLost); Disarm(); return; }
        var active=DesktopLink.GetForegroundWindow();
        if (active==IntPtr.Zero && ReferenceEquals(returningForCaret,click) && returnGap.HoldZero()) return;
        if (active!=click.Owner.Handle || !TargetMatches())
        {
            if (active==sidebar && PendingAtSidebar(click)) return;
            DraftTrace.Mark(!AutoClickIsFresh(click.At,Environment.TickCount64)
                ? DraftEvent.BlinkExpired : DraftEvent.LostFocus);
            Disarm(); return;
        }
        // While returning, only the original double-click task can grant a
        // fresh witness. The timer still revokes on any unrelated focus.
        if (ReferenceEquals(returningForCaret,click)) return;
        var seen=InspectAwaitingCaret(click,out var editor);
        if (seen==null) Disarm();
        else if (seen==true) ConfirmCaret(click,editor);
    }

#if DRAFT_QA_TRACE
    // A potentially missed edge is a diagnostic HINT, never evidence. The
    // unreliable low bit is not consulted by any input or focus decision.
    void TraceShortTapHint()
    {
        if (!DraftTrace.Enabled || !previewTextOnly || boundCandidate==null) return;
        var fg=DesktopLink.GetForegroundWindow();
        var candidate=boundCandidate(fg,false);
        if (candidate?.Handle!=fg || candidate.AppName!="微信" || !DesktopLink.GetWindowRect(fg,out var bounds) ||
            PersonalComposerOffset(bounds.Width,bounds.Height,true) is not int offset ||
            !GetCursorPos(out var p) || !DesktopLink.GetWindowRect(sidebar,out var panel) ||
            p.X>=panel.Left && p.X<panel.Right && p.Y>=panel.Top && p.Y<panel.Bottom) return;
        if (PointerInPersonalComposer(p.X-bounds.Left,p.Y-bounds.Top,bounds.Width,bounds.Height,offset))
            DraftTrace.Mark(DraftEvent.UnconfirmedTapHint,lastEditorAt);
    }
#endif

    void Observe()
    {
        nativeArrowWork?.Observe();
        var mouseState=GetAsyncKeyState(1);
        bool pressed = (mouseState & 0x8000) != 0;
#if DRAFT_QA_TRACE
        if ((mouseState & 1)!=0 && !pressed && !down) TraceShortTapHint();
#endif
        var sampleAt=Environment.TickCount64;
        if (pressed==down && sampleAt-observedAt<16) return;
        observedAt=sampleAt;
        // The timer must not poll on behalf of an expired foreground request.
        if (returnGap.Active && returnGap.RemainingMs==0)
        {
            DraftTrace.Mark(DraftEvent.ReturnDeadline);
            returnGap.End(); Disarm(); down=pressed; return;
        }
        var foreground = DesktopLink.GetForegroundWindow();
        if (mixedWatch is {} watch)
        {
            if (!watch.Cancelled && !WatchCurrent(watch,foreground,pressed)) Disarm();
            down=pressed;
            return;
        }
        // The timer observes the same transfer, not another retry. Never sample
        // the screen or grant permission on a zero or unrelated foreground.
        if (returnGap.Active && foreground!=sidebar && foreground!=target?.Handle)
        {
            if (foreground!=IntPtr.Zero || (pressed && !down) || !returnGap.HoldZero())
            {
                DraftTrace.Mark(foreground!=IntPtr.Zero ? DraftEvent.ReturnOther :
                    pressed && !down ? DraftEvent.ReturnNewPress :
                    returnGap.RemainingMs==0 ? DraftEvent.ReturnDeadline : DraftEvent.ReturnExpired);
                returnGap.End(); Disarm();
            }
            down=pressed;
            return;
        }
        if (ObserveTailPress(pressed,foreground,sampleAt)) { down=pressed; return; }
        ObservePortableClick(pressed,foreground,sampleAt);
        ObserveArrowWitness(foreground,pressed,sampleAt);
        if (awaitingCaret is {} click)
        {
            if (pressed && !down && (!GetCursorPos(out var location) ||
                !DesktopLink.GetWindowRect(sidebar,out var bounds) || location.X<bounds.Left || location.X>=bounds.Right ||
                location.Y<bounds.Top || location.Y>=bounds.Bottom))
            { DraftTrace.Mark(DraftEvent.OutsidePress); Disarm(); }
            else ObserveAwaitingCaret(click);
            down=pressed;
            return;
        }
        if (append!=null)
        {
            ObserveAppend(pressed,foreground,sampleAt);
            down=pressed; return;
        }
        // No authority remains after a paste or a failed click. An old title
        // cannot grant another fill; do not stall the UI input sampler reading
        // the search region of a stale window on every tick.
        if (previewTextOnly && !allowed)
        {
            if (!pressed && !down) ObserveForegroundCaret(foreground,sampleAt);
            down=pressed; return;
        }
        if (!TargetMatches() || (foreground != target!.Handle && foreground != sidebar))
        {
            if (allowed) DraftTrace.Mark(DraftEvent.LostFocus,lastEditorAt);
            allowed = false; foregroundCaretOnly=false; foregroundEvidenceEditor=0;
            lastEditorAt = -1; pendingEditorClickAt = -1;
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
                        allowed = !previewTextOnly && PointerInPersonalComposer(p.X-rect.Left,p.Y-rect.Top,rect.Width,rect.Height,composerOffset) && SameTitle();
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
                if (previewTextOnly && allowed)
                {
                    // A keyboard switch or click between timer ticks does not
                    // replace the top-level Weixin HWND. A new chat's caret
                    // must never renew the previous chat's gesture evidence.
                    // Disarm now; the ordinary foreground path can witness the
                    // new session on a later tick, never reuse a queued row.
                    bool sameWindowAtCheck=TargetMatches();
                    var currentAtCheck=sameWindowAtCheck ? DesktopLink.GetForegroundWindow() : IntPtr.Zero;
                    if (!sameWindowAtCheck || currentAtCheck!=target?.Handle)
                    {
                        // Do not read the background editor or renew its
                        // lease. A genuine double-click must still return
                        // to the same contact and verify its new foreground
                        // title, input owner and optical caret before writing.
                        if (ParkFreshProofOnOwnSidebar(foreground,currentAtCheck,sameWindowAtCheck))
                        {
                            pendingEditorClickAt=-1;
                            DraftTrace.Mark(DraftEvent.BindingParkedOwnSidebar,lastEditorAt);
                        }
                        else
                        {
#if DRAFT_QA_TRACE
                            DraftTrace.Mark(currentAtCheck==sidebar ?
                                DraftEvent.BindingDuringEditorCheckOwnSidebar : DraftEvent.BindingDuringEditorCheckOther,lastEditorAt);
#endif
                            Disarm();
                        }
                    }
                    else if (!SameHeader())
                    {
                        DraftTrace.Mark(DraftEvent.BindingDuringEditorCheckIdentity,lastEditorAt);
                        Disarm();
                    }
                    else
                    {
                        var sample=foregroundEvidenceEditor!=0 ? ProbeEditorOwner() : default;
                        if (sample.Editor==foregroundEvidenceEditor)
                        {
                            if (Caret() && Current()) lastEditorAt=now;
                        }
                        // The title check completed successfully, but the
                        // sidebar took foreground before we queried native
                        // input ownership. Keep only the old lease as above.
                        else if (sample.UnreadOnOwnSidebar(sidebar) &&
                            ParkFreshProofOnOwnSidebar(foreground,sample.ObservedForeground,true))
                        {
                            pendingEditorClickAt=-1;
                            DraftTrace.Mark(DraftEvent.BindingParkedDuringEditorOwner,lastEditorAt);
                        }
                        else
                        {
#if DRAFT_QA_TRACE
                            DraftTrace.Mark(sample.Kind switch
                            {
                                EditorOwnerProbeKind.BindingInvalid=>DraftEvent.BindingEditorOwnerBindingInvalid,
                                EditorOwnerProbeKind.NotForeground=>sample.UnreadOnOwnSidebar(sidebar) ?
                                    DraftEvent.BindingEditorOwnerSidebarUnparked : DraftEvent.BindingEditorOwnerOtherForeground,
                                EditorOwnerProbeKind.ThreadChanged=>DraftEvent.BindingEditorOwnerThreadChanged,
                                EditorOwnerProbeKind.NoGuiInfo=>DraftEvent.BindingEditorOwnerNoGuiInfo,
                                EditorOwnerProbeKind.DifferentNativeControl=>DraftEvent.BindingEditorOwnerNativeMismatch,
                                _=>DraftEvent.BindingEditorOwnerReadMismatch,
                            },lastEditorAt);
#endif
                            Disarm();
                        }
                    }
                }
                else if (SearchActive())
                {
                    if (allowed) DraftTrace.Mark(DraftEvent.SearchBlocked,lastEditorAt);
                    allowed = false; lastEditorAt = -1;
                }
                else if (allowed && Caret()) lastEditorAt = now;
            }
        }
        else
        {
            pendingEditorClickAt = -1;
            if (!WeChatQaSamples.CanReturnToBoundEditor(true,lastEditorAt,Environment.TickCount64))
            {
                if (allowed) DraftTrace.Mark(DraftEvent.SidebarExpired,lastEditorAt);
                allowed = false;
            }
        }
        down = pressed;
    }

    // A click delivered entirely between timer ticks may still focus the real
    // composer. Observe that foreground caret directly, but reserve this proof
    // for a pair of clicks on a draft row (never the send arrow). Never read
    // or activate a background window to manufacture a witness.
    TargetWindow? ForegroundDraftCandidate(nint foreground)
    {
        if (!previewTextOnly || foreground==0 || foreground==sidebar ||
            boundCandidate?.Invoke(foreground,false) is not { } candidate ||
            !Supported(candidate) || candidate.AppName!="微信" || candidate.Handle!=foreground ||
            !DesktopLink.Alive(candidate) || !DesktopLink.IsWindowVisible(foreground) ||
            DesktopLink.IsIconic(foreground)) return null;
        return candidate;
    }
    Rectangle StartingCaretPane()=>new(305+composerShift,590+composerOffset,44,44);

    // A native Send invalidates the old append ticket and may reset the Qt
    // caret mid-blink. The first actual row press can open a one-shot probe
    // while Weixin still owns the foreground. No return request, background
    // capture, queued prior action, or permission without a visible caret.
    bool StartForegroundPair(TargetWindow? wideArrowOwner=null)
    {
        var now=Environment.TickCount64;
        var foreground=DesktopLink.GetForegroundWindow();
        var physical=autoPending ?? awaitingCaret ?? confirmedPhysicalCaret;
        if (activating!=null || returnGap.Active || mixedWatch!=null || returningForCaret!=null)
        {
            if(wideArrowOwner!=null) WeChatArrowTrace.Mark(ArrowStage.ArmWidePendingConflict);
            DraftTrace.Mark(DraftEvent.ForegroundPairPendingWork);
            return false;
        }
        if (Interrupt())
        {
            if(wideArrowOwner!=null) WeChatArrowTrace.Mark(ArrowStage.ArmWideOtherInput);
            DraftTrace.Mark(DraftEvent.ForegroundPairInterruption);
            return false;
        }
        if (ForegroundDraftCandidate(foreground) is not { } candidate ||
            wideArrowOwner!=null && !ReferenceEquals(wideArrowOwner,candidate))
        {
            if(wideArrowOwner!=null) WeChatArrowTrace.Mark(ArrowStage.ArmWideWrongBinding);
            DraftTrace.Mark(foreground==sidebar ? DraftEvent.ForegroundPairOwnSidebar : DraftEvent.ForegroundPairOtherWindow);
            return false;
        }
        var failure=!WeChatAttachmentTrial.ClientVersionMatches(candidate.ProcessId,false) ? DraftEvent.ForegroundPairClientVersion :
            DesktopLink.GetDpiForWindow(foreground)!=96 ? DraftEvent.ForegroundPairWindowScale : (DraftEvent?)null;
        if (failure!=null)
        {
            if(wideArrowOwner!=null) WeChatArrowTrace.Mark(ArrowStage.ArmWideGeometry);
            DraftTrace.Mark(failure.Value); return false;
        }
        if (!DesktopLink.GetWindowRect(foreground,out var box) ||
            ResolvePersonalComposerLayout(foreground,box,true) is not {} layout)
        { DraftTrace.Mark(DraftEvent.ForegroundPairWindowGeometry); return false; }
        if (DesktopLink.GetForegroundWindow()!=foreground)
        { DraftTrace.Mark(DraftEvent.ForegroundPairWindowShift); return false; }
        // Consecutive chats reuse the same top-level Weixin HWND and even
        // the same native editor. Anchor this explicit click to the visible
        // header now; no earlier pending ticket may veto or retarget it.
        Disarm();
        enterprise=false; rect=box; origin=new Point {X=box.Left,Y=box.Top}; composerOffset=layout.Offset; composerShift=layout.Shift;
        var header=CaptureHeader(requireVisible:true);
        if (header==null || header.SearchActive)
        {
            if(wideArrowOwner!=null) WeChatArrowTrace.Mark(ArrowStage.ArmWideHeader);
            DraftTrace.Mark(DraftEvent.ForegroundPairNoFreshTitle); return false;
        }
        target=candidate; proof=header.Title; verifiedAt=now;
        var native=ProbeEditorOwner();
        var editor=native.Editor;
        failure=!native.CanInspectIdle || ProbeEditorOwner()!=native ? DraftEvent.ForegroundPairNativeOwner :
            !OwnPane(StartingCaretPane()) ? DraftEvent.ForegroundPairComposerOverlap :
            !AutoClickIsFresh(now,Environment.TickCount64) || !SameHeader() || !Current() ? DraftEvent.ForegroundPairHeaderUnstable : null;
        if (failure!=null)
        {
            if(wideArrowOwner!=null) WeChatArrowTrace.Mark(ArrowStage.ArmWideNativeOwner);
            DraftTrace.Mark(failure.Value); Disarm(); return false;
        }
        var pointer=physical?.ArrowPointerFor(candidate,box,header.Title,editor,now);
        awaitingCaret=new(candidate,box,header.Title,now,editor,
            WideCaret:true,EditorPointer:pointer,ExplicitForegroundPair:true);
        DraftTrace.Mark(DraftEvent.ForegroundPairAwaitingPresentation);
        if(pointer!=null) WeChatArrowTrace.Mark(ArrowStage.ArmWideCurrentPhysicalPress);
        if (wideArrowOwner!=null) WeChatArrowTrace.Mark(ArrowStage.ArmWideCaretPending);
        GestureBlock=null;
        DraftTrace.Mark(DraftEvent.ForegroundPairPending);
        // The timer / the paired draft action must acquire a fresh visible
        // caret from this exact foreground editor. First press cannot paste.
        return true;
    }

    void ObserveForegroundCaret(nint foreground,long now)
    {
        if (autoPending!=null || activating!=null ||
            awaitingCaret!=null || returnGap.Active || now-lastForegroundCaretProbe<90 ||
            ForegroundDraftCandidate(foreground) is not { } candidate)
            return;
        lastForegroundCaretProbe=now;
        if (!Arm(candidate,true))
        {
            DraftTrace.Mark(DraftEvent.ForegroundCaretNotArmed);
            return;
        }
        var editor=EditorOwner();
        if (editor==0 || !OwnPane(StartingCaretPane()) ||
            !Caret() || !SameHeader() || !Current() || EditorOwner()!=editor)
        { DraftTrace.Mark(DraftEvent.ForegroundCaretPaneDenied); Disarm(); return; }
        foregroundCaretOnly=true;
        foregroundEvidenceEditor=editor;
        DraftTrace.Mark(DraftEvent.ForegroundCaretReady,lastEditorAt);
    }

    public string? ClipboardBlock { get; private set; }
    internal DraftClipboardPermit? LastClipboardPermit { get; private set; }
    public bool UsedDirectInput { get; private set; }

    DraftClipboardPermit? PersonalClipboardReplacement() => DraftClipboardPermit.CapturePersonalReplacement(
        new WinDraftClipboard(sidebar),previewTextOnly && !enterprise &&
        target?.AppName=="微信" && target.ProcessName.Equals("Weixin",StringComparison.OrdinalIgnoreCase),
        useQaArrowClipboard,DraftClipboardConsent.PersonalReplacementToken);

    public System.Threading.Tasks.Task<bool> TryFill(string text, bool fromListGesture = false) =>
        previewTextOnly
            ? !foregroundCaretOnly && fromListGesture && WeChatQaSamples.CanUsePreviewText(text)
                ? TryFillCore((safe,caret) => WeChatQaClipboard.PastePreviewText(text,sidebar,safe,caret,() => UsedDirectInput = true), true)
                : System.Threading.Tasks.Task.FromResult(false)
            : WeChatQaSamples.CanType(text)
            ? TryFillCore((safe,caret) => WeChatQaClipboard.Paste(text,safe,caret),fromListGesture)
            : System.Threading.Tasks.Task.FromResult(false);

    internal System.Threading.Tasks.Task<bool> TryFillAttachment(System.Windows.DataObject data, bool fromListGesture)
    {
        if (previewTextOnly || target == null || !WeChatAttachmentTrial.ClientVersionMatches(target.ProcessId, enterprise))
            return System.Threading.Tasks.Task.FromResult(false);
        return TryFillCore((safe,caret) => WeChatQaClipboard.PasteAttachment(data,safe,caret),fromListGesture);
    }

    internal Task<bool> TryFillMixed(Func<IReadOnlyList<WechatMixedDraft.Part>> prepare,Func<bool> stillThisGesture) =>
        TryFillMixed(prepare,stillThisGesture,null);

    Task<bool> TryFillMixed(Func<IReadOnlyList<WechatMixedDraft.Part>> prepare,Func<bool> stillThisGesture,NativeArrowWork? arrow)
    {
        LastClipboardPermit=null;
        if(mixedWatch!=null || !previewTextOnly || target?.AppName!="微信" || enterprise ||
            !WeChatAttachmentTrial.ClientVersionMatches(target.ProcessId,false))
            return Task.FromResult(false);
        var permit=LastClipboardPermit=PersonalClipboardReplacement() ?? (arrow==null
            ? DraftClipboardPermit.Capture(new WinDraftClipboard(sidebar),DraftClipboardConsent.Token) : null);
        return TryFillCore(async (safe,caret)=>
        {
            var editor=EditorOwner();
            if(editor==0 || target==null || mixedWatch!=null) return "无法核对微信输入框，未填入";
            var watch=mixedWatch=new MixedWatch(target.Handle,editor,DesktopLink.KeyDown(1));
            bool ThisEditor()
            {
                if (!stillThisGesture()) { DraftTrace.Mark(DraftEvent.RecheckCurrentRow); return false; }
                return !watch.Cancelled && safe() &&
                    WatchCurrent(watch,DesktopLink.GetForegroundWindow(),DesktopLink.KeyDown(1));
            }
            try
            {
                var plan=await Task.Run(prepare);
                if (plan.Count!=1 || plan[0].Png is not {} png)
                    return await WechatMixedDraft.Fill(plan,sidebar,ThisEditor,caret,()=>MixedContinuationCaret(editor),permit,
                        arrow?.MediaObserver);
                if (!ThisEditor() || proof==null) return "会话或焦点变化，未填入";
                var source=SHA256.HashData(png);
                // Apply the stored pane mask only to the same native
                // editor, geometry and header, never another tab or app.
                var matching=stagedImage is {} prior && prior.Window==target.Handle && prior.Process==target.ProcessId &&
                    prior.Editor==editor && prior.Bounds.Equals(rect) && CryptographicOperations.FixedTimeEquals(prior.Title,proof)
                    ? prior : null;
                var before=CurrentImage(matching?.Before?.Divider,
                    matching?.Source.AsSpan().SequenceEqual(source)==true ? matching.RenderedSource : null);
                if (arrow!=null && stagedImage is {} receipt)
                {
                    var action=receipt.Decide(target.Handle,target.ProcessId,editor,rect,proof,source,before,
                        Environment.TickCount64,stage=>arrow.PacketBlock(stage.ToString()));
                    if (action==ImageAction.Stop)
                    {
                        WeChatArrowTrace.Mark(ArrowStage.ArrowImageMismatch);
                        return "这张图片曾放入草稿，当前未能核对一致，请先检查微信输入框";
                    }
                    if (action==ImageAction.UseExisting)
                        return ThisEditor() && arrow.UseExisting(receipt) ? null : "未能再确认这张图片，未重复粘贴";
                }
                var result=await WechatMixedDraft.Fill(plan,sidebar,ThisEditor,caret,()=>MixedContinuationCaret(editor),permit,
                    arrow?.MediaObserver);
                if (result==null && ThisEditor())
                {
                    var rendering=before?.Empty==true ? PictureSource.FromPng(png) : null;
                    stagedImage=new(target.Handle,target.ProcessId,editor,rect,proof,source,before,
                        CurrentImage(before?.Divider,rendering),Environment.TickCount64) { RenderedSource=rendering };
                    arrow?.TrackImage(stagedImage);
                }
                return result;
            }
            finally { mixedWatch=null; }
        },true,arrow:arrow);
    }

    bool WatchCurrent(MixedWatch watch,nint foreground,bool pressed)
    {
        // No background pixels. Query the editor's owner only for the
        // foreground chat. Never interpret the helper's own Ctrl+V as input.
        bool chat=foreground==target?.Handle;
        var owner=chat ? EditorOwner() : 0;
        bool interrupt=DesktopLink.KeyDown(2) || DesktopLink.KeyDown(4) ||
            DesktopLink.KeyDown(0x09) || DesktopLink.KeyDown(0x0d) || DesktopLink.KeyDown(0x1b);
        if (watch.Observe(foreground,owner,pressed,interrupt)) return true;
        DraftTrace.Mark(!chat ? DraftEvent.RecheckForeground :
            pressed || interrupt ? DraftEvent.ClipboardInterrupted : DraftEvent.RecheckInputOwner);
        return false;
    }

    // Active only across one accepted foreground request. No retry of the
    // request, no extension of the original 850/1000ms evidence or loop budget.
    readonly ReturnGap returnGap=new();
    internal sealed class ReturnGap(Func<long>? clock=null)
    {
        readonly Stopwatch elapsed=new();
        long origin, lastLogged;
        Func<bool>? valid;
        internal bool Active => valid!=null;
        internal void StartClock()
        {
            origin=clock?.Invoke() ?? 0;
            lastLogged=-20;
            elapsed.Restart();
        }
        internal void Begin(Func<bool> fresh) => valid=fresh;
        internal void End() { valid=null; elapsed.Stop(); }
        long Age => clock==null ? elapsed.ElapsedMilliseconds : clock()-origin;
        internal int RemainingMs => Age is >=0 and <200 and var age ? 200-(int)age : 0;
        internal bool HoldZero()
        {
            if (valid==null || !valid()) return false;
            var age=Age;
            if (age is <0 or >=200) return false;
            // Timer and await continuation can see the same transition. Rate
            // limit diagnostics only. Both share the original absolute deadline.
            if (age-lastLogged>=20) { lastLogged=age; DraftTrace.Mark(DraftEvent.ReturnTransientZero); }
            return true;
        }
    }

    // SetForegroundWindow can finish its foreground handoff asynchronously.
    // Request it once and trust only a fresh observation of the bound window.
    // Never take focus back from a third app or reuse expired editor evidence.
    internal static async Task<bool> ReturnFromSidebar(IntPtr sidebar, IntPtr destination,
        Func<bool> valid, Func<IntPtr> foreground, Func<IntPtr,bool> request, Func<int,Task> delay,
        ReturnGap? gap=null)
    {
        if (destination == IntPtr.Zero || sidebar == IntPtr.Zero || destination == sidebar ||
            !valid()) { DraftTrace.Mark(DraftEvent.ReturnInvalid); return false; }
        if (foreground() != sidebar) { DraftTrace.Mark(DraftEvent.ReturnNotSidebar); return false; }
        DraftTrace.Mark(DraftEvent.ReturnRequested);
        gap?.StartClock(); // the single OS call counts against the same 200ms
        if (!request(destination)) gap=null;
        gap?.Begin(valid);
        try
        {
            for (int i = 0; i <= 10; i++)
            {
                if (!valid()) { DraftTrace.Mark(DraftEvent.ReturnExpired); return false; }
                if (gap?.RemainingMs==0) { DraftTrace.Mark(DraftEvent.ReturnDeadline); return false; }
                var active = foreground();
                if (active!=IntPtr.Zero && active!=destination && active!=sidebar)
                { DraftTrace.Mark(DraftEvent.ReturnOther); return false; }
                if (gap?.RemainingMs==0) { DraftTrace.Mark(DraftEvent.ReturnDeadline); return false; }
                if (active==destination) { DraftTrace.Mark(DraftEvent.ReturnArrived); return true; }
                if (i==10 || active==IntPtr.Zero && gap?.HoldZero()!=true)
                {
                    DraftTrace.Mark(gap?.RemainingMs==0 ? DraftEvent.ReturnDeadline :
                        active==IntPtr.Zero ? DraftEvent.ReturnNoForeground : DraftEvent.ReturnTimeout);
                    return false;
                }
                int wait=Math.Min(20,gap?.RemainingMs ?? 20);
                if (wait==0) { DraftTrace.Mark(DraftEvent.ReturnDeadline); return false; }
                await delay(wait);
            }
            return false;
        }
        finally { gap?.End(); }
    }

    static bool RequestReturn(IntPtr hwnd,long editorAt)
    {
        var accepted=DesktopLink.SetForegroundWindow(hwnd);
        DraftTrace.Mark(accepted ? DraftEvent.ReturnApiYes : DraftEvent.ReturnApiNo,editorAt);
        return accepted;
    }

    async System.Threading.Tasks.Task<bool> TryFillCore(
        Func<Func<bool>,Func<bool>,System.Threading.Tasks.Task<string?>> paste, bool fromListGesture,
        DraftAppend? previous=null, Action<DraftSurface,Rectangle,IntPtr>? seed=null, NativeArrowWork? arrow=null)
    {
        ClipboardBlock = null;
        UsedDirectInput = false;
        bool Block(string cause) { ClipboardBlock = cause; return false; }
        var bound = target;
        var consent = proof;
        var expectedEditor=awaitingCaret?.ForegroundEditor ?? foregroundEvidenceEditor;
        bool SameBinding() => bound != null && consent != null && ReferenceEquals(bound, target)
            && ReferenceEquals(consent, proof) && TargetMatches();
        bool Granted()=>previous==null ? allowed : AppendCurrent(previous);
        bool SameEditor()=>expectedEditor==0 || EditorOwner()==expectedEditor && OwnPane(StartingCaretPane());
        // A live action must inspect the whole pane, but the passive 16 ms
        // timer need not allocate and scan a full editor on every idle tick.
        bool Visible()=>previous==null ? SameEditor() && Caret(wholePane:foregroundCaretOnly) : AppendVisible(previous);
        bool rechecking=fromListGesture && awaitingCaret!=null;
        if (rechecking && awaitingCaret is { } click)
        {
            long epoch=GestureEpoch; // matched by both WPF presses
            bool SamePending() => GestureEpoch==epoch && ReferenceEquals(click,awaitingCaret) &&
                !allowed && SameBinding() && click.Matches(target,rect,proof,Environment.TickCount64);
            // Only a full user gesture, not a first press, passive timer,
            // or ordinary parked caret, can request focus in the empty field.
            var idleAttempt=new IdleFocusAttempt(click.ExplicitForegroundPair && previous==null);
            void FocusIfReleased()
            {
                if (DesktopLink.KeyDown(1) || !idleAttempt.TryInspect()) return;
                DraftTrace.Mark(DraftEvent.ForegroundPairPointerRelease);
                idleAttempt.Complete(TryFocusIdleComposer(click,SamePending));
            }
            if (PendingAtSidebar(click))
            {
                if (click.FromPanelPresentation)
                {
                    // Record no keyboard/mouse activity and do not move the
                    // window while the second click itself is still held.
                    while (DesktopLink.KeyDown(1) && SamePending() &&
                        DesktopLink.GetForegroundWindow()==sidebar)
                        await Task.Delay(15);
                    if (!SamePending() || !SamePanelPresentation(click) || Interrupt() ||
                        DesktopLink.GetForegroundWindow()!=sidebar)
                    {
                        if (epoch==GestureEpoch) Disarm();
                        return Block("操作期间当前聊天或窗口已变化，请重新选择话术");
                    }
                }
                if(arrow!=null) WeChatArrowTrace.Mark(ArrowStage.FillOwnPanelReturnStarted);
                DraftTrace.Mark(DraftEvent.BlinkReturn);
                returningForCaret=click;
                bool seen, measured=!click.FromPanelPresentation;
                nint presentedEditor=0, observedReleaseEditor=0;
                try
                {
                    seen=await click.RecheckFromSidebar(sidebar,SamePending,DesktopLink.GetForegroundWindow,
                        hwnd=>RequestReturn(hwnd,-1),()=>Environment.TickCount64,()=>{
                            if (!measured)
                            {
                                if (!Current() || !SameHeader() ||
                                    ResolvePersonalComposerLayout(click.Owner.Handle,click.Rect,true)!=new WeChatComposerLayout.Profile(composerOffset,composerShift))
                                { DraftTrace.Mark(DraftEvent.ForegroundPairPanelComposerUnknown); return null; }
                                var native=ProbeEditorOwner();
                                if (!native.CanInspectIdle || !SameHeader() || ProbeEditorOwner()!=native)
                                { DraftTrace.Mark(DraftEvent.ForegroundPairPanelComposerUnknown); return null; }
                                presentedEditor=native.Editor;
                                measured=true;
                            }
                            bool StillPresented()
                            {
                                if (!click.FromPanelPresentation) return true;
                                var live=ProbeEditorOwner();
                                return live.CanInspectIdle && (live.Editor==presentedEditor ||
                                    live.Editor!=0 && live.Editor==RequestedIdleEditor(click));
                            }
                            if (!StillPresented()) return null;
                            var presented=InspectAwaitingCaret(click,out observedReleaseEditor);
                            if (!StillPresented()) return null;
                            if(presented==false) FocusIfReleased();
                            return presented;
                        },Task.Delay,returnGap);
                }
                finally { returningForCaret=null; }
                if (!seen || !SamePending() || !Current())
                {
                    if(arrow!=null) WeChatArrowTrace.Mark(ArrowStage.FillOwnPanelReturnRefused);
                    DraftTrace.Mark(DraftEvent.BlinkDenied);
                    if (epoch==GestureEpoch) Disarm();
                    return Block("未能在原会话确认光标，请重新点击消息输入框");
                }
                ConfirmCaret(click,observedReleaseEditor);
                expectedEditor=foregroundEvidenceEditor;
                if(arrow!=null && allowed && awaitingCaret==null)
                {
                    arrow.ConfirmOwnPanelReturn();
                    WeChatArrowTrace.Mark(ArrowStage.FillOwnPanelCaretConfirmed);
                }
            }
            else
            {
                if(arrow!=null) WeChatArrowTrace.Mark(ArrowStage.FillAwaitingForegroundCaret);
                while (SamePending() && Current())
                {
                    ObserveAwaitingCaret(click);
                    if (awaitingCaret==null) break;
                    FocusIfReleased();
                    await Task.Delay(25);
                }
            }
            if (epoch!=GestureEpoch || !allowed || awaitingCaret!=null || !SameBinding() || !Current())
            {
                if(arrow!=null) WeChatArrowTrace.Mark(ArrowStage.FillAwaitingEditorRefused);
                if (epoch==GestureEpoch) Disarm();
                return Block("未能确认原输入框光标，请重新点击消息输入框");
            }
            expectedEditor=foregroundEvidenceEditor;
        }
        if (!Granted() || !SameBinding())
        {
            if(arrow!=null) WeChatArrowTrace.Mark(ArrowStage.FillCurrentConsentRefused);
            DraftTrace.Mark(!allowed ? DraftEvent.FillNoConsent : DraftEvent.FillBindingChanged,lastEditorAt);
            return Block("请重新点击消息输入框并确认");
        }
        if (!Current())
        {
            if(arrow!=null) WeChatArrowTrace.Mark(ArrowStage.FillWaitingOwnPanel);
            if (rechecking || !fromListGesture || (previous==null ? !OriginalGesture() : !Granted()))
                return Block(GestureBlock ?? "已离开已确认的聊天窗口");
            var editorAt = previous?.LastVisible ?? lastEditorAt;
            long epoch=GestureEpoch;
            if (!await ReturnFromSidebar(sidebar, bound!.Handle,
                () => epoch==GestureEpoch && Granted() && SameBinding() &&
                    WeChatQaSamples.CanReturnToBoundEditor(true,editorAt,Environment.TickCount64),
                DesktopLink.GetForegroundWindow, hwnd => RequestReturn(hwnd,editorAt), Task.Delay,
                previewTextOnly && !enterprise ? returnGap : null))
            {
                if(arrow!=null) WeChatArrowTrace.Mark(ArrowStage.FillCurrentForegroundRefused);
                if (epoch==GestureEpoch) Disarm();
                return Block("未能返回聊天窗口，请先点击消息输入框");
            }
            arrow?.ConfirmOwnPanelReturn();
        }
        // Preserve the short-circuit order and never re-sample a failed check
        // for logging. A focus loss or changed identity always aborts.
        bool SafeNow()
        {
            if (!SameBinding()) { DraftTrace.Mark(DraftEvent.RecheckBinding); arrow?.FillBlock("FillBindingChanged"); return false; }
            if (!Current()) { DraftTrace.Mark(DraftEvent.RecheckForeground); arrow?.FillBlock("FillForegroundChanged"); return false; }
            if (!SameEditor()) { DraftTrace.Mark(DraftEvent.RecheckInputOwner); arrow?.FillBlock("FillNativeEditorChanged"); return false; }
            if (previewTextOnly && !enterprise)
            {
                if (!SameHeader()) { arrow?.FillBlock("FillHeaderChanged"); return false; }
            }
            else
            {
                if (SearchActive()) { DraftTrace.Mark(DraftEvent.RecheckSearch); return false; }
                if (!SameTitle()) { DraftTrace.Mark(DraftEvent.RecheckTitle); return false; }
            }
            if (!Current()) { DraftTrace.Mark(DraftEvent.RecheckForeground); arrow?.FillBlock("FillForegroundChanged"); return false; }
            return true;
        }
        pendingEditorClickAt = -1; lastEditorAt = -1; // consume this attempt; every write still needs fresh on-screen evidence below
        for (int i = 0; i < 16; i++)
        {
            if (!Granted()) { DraftTrace.Mark(DraftEvent.FillNoConsent); return Block("请重新点一下聊天消息输入框"); }
            if (!SameBinding()) { DraftTrace.Mark(DraftEvent.FillBindingChanged); return Block("聊天窗口位置或前台焦点已变化"); }
            if (!Current()) { DraftTrace.Mark(DraftEvent.FillForegroundLost); return Block("聊天窗口位置或前台焦点已变化"); }
            if (enterprise && target != null && NativeWeComFocus(target.Handle,target.ProcessId) < 0)
            { await System.Threading.Tasks.Task.Delay(55); continue; }
            if (SearchActive()) { DraftTrace.Mark(DraftEvent.FillSearch); return Block("请退出搜索并点击消息输入框"); }
            if (Visible())
            {
                if (!SameTitle())
                {
                    DraftTrace.Mark(DraftEvent.FillTitleChanged);
                    if (previewTextOnly && ReferenceEquals(consent,proof)) Disarm();
                    return Block("会话标题已变化，请重新确认");
                }
                if (!Current()) { DraftTrace.Mark(DraftEvent.FillForegroundLost); return Block("会话或焦点已变化，请重新确认"); }
                if (SearchActive()) { DraftTrace.Mark(DraftEvent.FillSearch); return Block("会话或焦点已变化，请重新确认"); }
                // The caret can blink off between two observations. Only this
                // transient condition may retry, always with fresh guards.
                if (!Visible()) { await System.Threading.Tasks.Task.Delay(55); continue; }
                if (seed!=null) PrepareAppend(previous,seed);
                if (!Granted() || !Current()) return Block("输入框或草稿已变化，请重新确认");
                arrow?.BeforeFill();
                allowed = false; // one click, one attempt
                DraftTrace.Mark(DraftEvent.FillPreflightOk);
                ClipboardBlock = await paste(SafeNow, Visible);
                if (arrow!=null)
                {
                    WeChatArrowTrace.Mark(ClipboardBlock==null ? ArrowStage.PasteReturned : ArrowStage.PasteReturnedBlock);
                    if (ClipboardBlock==null) await arrow.Complete(SafeNow);
                }
                return ClipboardBlock == null;
            }
            await System.Threading.Tasks.Task.Delay(55);
        }
        allowed = false;
        if(arrow!=null) WeChatArrowTrace.Mark(ArrowStage.FillInputCaretTimeout);
        DraftTrace.Mark(DraftEvent.FillCaretTimeout);
        return Block("未看到消息输入框光标，请点击输入框再试");
    }

    bool SameTitle()
    {
        var read = CaptureTitle();
        return read != null && proof != null && CryptographicOperations.FixedTimeEquals(read,proof);
    }

    WeChatDraftHeader? CaptureHeader(bool requireVisible=false) => Capture(WeChatDraftHeader.X,WeChatDraftHeader.Y,
        WeChatDraftHeader.Width(rect.Width,composerShift),WeChatDraftHeader.Height,
        b=>requireVisible ? WeChatDraftHeader.ReadVisibleTitle(b,composerShift) : WeChatDraftHeader.Read(b,composerShift),null);
    bool SameHeader()
    {
        var frame=CaptureHeader();
        DraftEvent? failure=frame==null ? DraftEvent.RecheckTitle : frame.Failure(proof);
        if (failure==null) return true;
        DraftTrace.Mark(failure.Value);
        return false;
    }

    byte[]? CaptureTitle(int? frameWidth=null) => !enterprise ? Capture(WeChatDraftHeader.TitleX+composerShift,WeChatDraftHeader.TitleY,
        WeChatDraftHeader.TitleWidth(frameWidth ?? rect.Width,composerShift),WeChatDraftHeader.TitleHeight,WeChatDraftHeader.TitleOnly,null)
        : Capture(422,26,128,28, b => {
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

    bool SearchActive() => enterprise ? (target != null && !IsWeComEditor(target.Handle,target.ProcessId))
        : Capture(WeChatDraftHeader.X,WeChatDraftHeader.Y,WeChatDraftHeader.SearchWidth,
            WeChatDraftHeader.Height,WeChatDraftHeader.SearchOnly,true);
    bool Caret(bool wholePane=false)
    {
        if (enterprise) return target!=null && IsWeComEditor(target.Handle,target.ProcessId);
        var hint=ConfirmedPhysicalPointer();
        if (nativeArrowWork!=null || hint!=null || wholePane)
        {
            if (MixedContinuationCaret(EditorOwner(),ordinaryArrow:true,nearPress:hint)) return true;
            if (nativeArrowWork!=null || wholePane) return false;
        }
        return Capture(305+composerShift,590+composerOffset,44,44,b=>{
            for(int x=0;x<b.Width;x++) { int run=0; for(int y=0;y<b.Height;y++)
                { var c=b.GetPixel(x,y); if(c.G-c.R>38 && c.G-c.B>23) { if(++run>=12)return true; } else run=0; }}
            return false;
        },false);
    }

    Point? ConfirmedPhysicalPointer() => confirmedPhysicalCaret is {} click &&
        ReferenceEquals(click.Owner,target) && click.Rect.Equals(rect) && proof!=null &&
        CryptographicOperations.FixedTimeEquals(click.Title,proof) &&
        Environment.TickCount64-click.At is >=0 and <=1500 ? click.EditorPointer : null;
    T Capture<T>(int x,int y,int w,int h,Func<Bitmap,T> visit,T fallback) =>
        CaptureAbsolute(origin.X+x,origin.Y+y,w,h,visit,fallback);

    static T CaptureAbsolute<T>(int x,int y,int w,int h,Func<Bitmap,T> visit,T fallback)
    {
        try { using var bitmap = new Bitmap(w,h); using var screen = Graphics.FromImage(bitmap);
            screen.CopyFromScreen(x,y,0,0,bitmap.Size); return visit(bitmap); }
        catch { return fallback; }
    }
    [StructLayout(LayoutKind.Sequential)] internal struct Point { public int X,Y; }
    [DllImport("user32.dll")] internal static extern bool GetCursorPos(out Point point);
    [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(Point point);
    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr hwnd,uint flags);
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
