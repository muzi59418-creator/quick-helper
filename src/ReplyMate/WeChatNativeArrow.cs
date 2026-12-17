using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading.Tasks;

namespace ReplyMate;

internal sealed partial class WeChatDraftQa : IOrdinaryWeChatArrow
{
    NativeArrowWork? nativeArrowWork;
    internal string? ArrowNotice { get; private set; }

    string? IOrdinaryWeChatArrow.ArmFailure=>ArrowNotice;

    Func<WeChatArrowPayload,Func<bool>,Action,Task<WeChatArrowOutcome>>? IOrdinaryWeChatArrow.Arm(TargetWindow owner,WeChatSendShortcut shortcut)
    {
        ArrowNotice=null;
        WeChatArrowTrace.Mark(ArrowStage.Arm);
        bool Reject(ArrowStage stage,string reason)
        {
            WeChatArrowTrace.Mark(stage);
            ArrowNotice=reason+"；未填入、未发送。";
            return false;
        }
        ArrowComposerWitness? parked=null;
        bool Ready()
        {
            if (nativeArrowWork!=null) return Reject(ArrowStage.ArmBusy,"上一条仍在处理");
            if (!WeChatAttachmentTrial.ClientVersionMatches(owner.ProcessId,false))
                return Reject(ArrowStage.ArmClient,"当前微信版本不在本轮箭头验收范围");
            var foreground=DesktopLink.GetForegroundWindow();
            if (foreground!=owner.Handle && foreground!=sidebar)
                return Reject(ArrowStage.ArmOtherForeground,"点箭头时前台不是已吸附微信或本侧栏");
            WeChatArrowTrace.Mark(foreground==sidebar ? ArrowStage.ArmOnOwnPanel : ArrowStage.ArmOnBoundChat);
            bool shared;
            if (foreground==owner.Handle)
            {
                // Validate the current composer for *this* explicit click.
                // A shared lease from the previous chat can otherwise still
                // look usable under the same native top-level HWND. Do not
                // reuse it unless the live header and native editor agree.
                bool live=tailPress==null && QaDoubleClickAllowed() && awaitingCaret==null &&
                    ReferenceEquals(target,owner) && foregroundEvidenceEditor!=0 &&
                    Current() && EditorOwner()==foregroundEvidenceEditor && SameHeader() &&
                    Current() && EditorOwner()==foregroundEvidenceEditor;
                shared=live || tailPress==null && StartForegroundPair(wideArrowOwner:owner);
                if (!live && shared) WeChatArrowTrace.Mark(ArrowStage.ArrowForegroundReanchored);
            }
            else
            {
                if (AdoptLatestPanelPresentation(owner)) return true;
                TryParkOnOwnPanel();
                if (IsParkedArrowWitness(arrowWitness,owner))
                {
                    parked=arrowWitness;
                    WeChatArrowTrace.Mark(ArrowStage.ArrowWitnessParked);
                    return true;
                }
                // The sidebar cannot look into a background composer. An
                // existing ordinary handoff still has to reprove it on return.
                shared=QaFirstClickAllowed();
            }
            if (!shared)
            {
                if(foreground==sidebar) WeChatArrowTrace.Mark(ArrowStage.ArrowWitnessNoEligiblePark);
                return Reject(ArrowStage.ArmSharedProof,GestureBlock ?? "本次按下未核对到微信光标，请点消息输入框");
            }
            if (!ReferenceEquals(target,owner) || proof==null)
                return Reject(ArrowStage.ArmBinding,"点箭头时微信吸附和输入框绑定不一致");
            return true;
        }
        if (!Ready()) return null;
        WeChatArrowTrace.Mark(ArrowStage.Armed);
        var epoch=GestureEpoch;
        var title=proof;
        return async (payload,gestureCurrent,beginWork) =>
        {
            WeChatArrowTrace.Mark(ArrowStage.Release);
            if (parked!=null)
            {
                if (!gestureCurrent() || !AdoptParkedArrowWitness(parked,owner))
                {
                    Reject(ArrowStage.ArrowWitnessParkExpired,"原微信输入框凭据已过期，请点击当前消息输入框");
                    return WeChatArrowOutcome.NoPrefill;
                }
                epoch=GestureEpoch;
                title=proof;
            }
            // Only normal prefill may perform the short same-window return.
            // The later native submit never activates or selects a window.
            string? LostTicket()
            {
                if (!gestureCurrent()) return "ArrowGestureChanged";
                if (GestureEpoch!=epoch || !ReferenceEquals(target,owner) || !ReferenceEquals(proof,title))
                    return "ArrowBindingChanged";
                if (!TargetMatches()) return "ArrowNativeBindingLost";

                return null;
            }
            string? LostArrow()=>LostTicket() ?? (ArrowInterruption() ? "ArrowInputHeld" : null);
            var lost=LostTicket();
            if (nativeArrowWork!=null || lost!=null)
            {
                WeChatArrowTrace.Diagnostic(lost);
                Reject(ArrowStage.ReleaseInvalid,"箭头松开时输入框、手势或焦点已变化");
                return WeChatArrowOutcome.NoPrefill;
            }
            if (!QaDoubleClickAllowed() || LostTicket()!=null)
            {
                Reject(ArrowStage.ReleaseSharedProof,GestureBlock ?? "箭头松开时未核对到同一个消息输入框");
                return WeChatArrowOutcome.NoPrefill;
            }
            var work=nativeArrowWork=new(this,owner,shortcut,LostArrow,payload.Text!=null);
            try
            {
                beginWork();
                WeChatArrowTrace.Mark(ArrowStage.FillEntered);
                bool staged;
                if (payload.Text is string text) staged=await TryTextFromRow(text,work);
                else if (payload.Pdf is {} pdf && payload.PreparePdfProbe is {} preparePdf && useQaArrowClipboard)
                {
                    // This optical-only adapter has no trustworthy file-card
                    // identity. The explicit QA path exercises locked staging
                    // but never calls the shortcut, even after a whole paste.
                    try
                    {
                        staged=await TryFillPdf(()=>preparePdf(pdf),()=>LostTicket()==null,pdfReadinessProbe:true);
                    }
                    catch(Exception e) when(e is System.IO.InvalidDataException or System.IO.IOException or UnauthorizedAccessException or
                        ArgumentException or NotSupportedException or InvalidOperationException or System.Security.SecurityException)
                    { ClipboardBlock="PDF 格式或文件读取未通过"; staged=false; }
                    if (staged) ArrowNotice="PDF 已尝试放入草稿，未发送。请在微信核对文件卡片后手动发送。";
                }
                else if (payload.Media is {} media && payload.AssetPath is {} path)
                {
                    try
                    {
                        staged=await TryFillMixed(()=>WechatMixedDraft.Prepare(media,path),()=>LostTicket()==null,work);
                    }
                    catch(Exception e) when(e is System.IO.InvalidDataException or System.IO.IOException or UnauthorizedAccessException or ArgumentException or
                        NotSupportedException or InvalidOperationException or System.Security.SecurityException)
                    {
                        ClipboardBlock="图片格式或文件读取未通过";
                        staged=false;
                    }
                }
                else staged=false;
                if (!staged)
                {
                    var cause=ClipboardBlock ?? "无法确认这次预填";
                    ArrowNotice=cause+"，未请求发送。请检查草稿。"+work.Diagnostic;
                    WeChatArrowTrace.Mark(ArrowStage.EndNoPrefill);
                    return WeChatArrowOutcome.NoPrefill;
                }
                WeChatArrowTrace.Mark(work.Outcome switch {
                    WeChatArrowOutcome.Requested=>ArrowStage.EndRequested,
                    WeChatArrowOutcome.Uncertain=>ArrowStage.EndUncertain,
                    _=>ArrowStage.EndDraftOnly
                });
                return work.Outcome;
            }
            finally { nativeArrowWork=null; CancelAppend(); }
        };
    }

    static bool ArrowInterruption()=>Interrupt() || DesktopLink.KeyDown(1) ||
        DesktopLink.KeyDown(0x5b) || DesktopLink.KeyDown(0x5c);

    // GetLastInputInfo includes ordinary mouse motion and can lag our own
    // SendInput. Accept only the exact timestamp of this dispatch, once, or
    // the exact time and position of an actual move. No key hooks, retries
    // or "ignore everything for N milliseconds" grace period.
    [StructLayout(LayoutKind.Sequential)]
    struct MotionPoint { public int X,Y; public uint Time; public nuint Extra; }
    [DllImport("user32.dll")]
    static extern int GetMouseMovePointsEx(uint size,ref MotionPoint point,out MotionPoint result,int count,uint resolution);

    static bool IsPointerMotion(Point prior,Point current,uint tick)
    {
        if (prior.X==current.X && prior.Y==current.Y || tick==0) return false;
        var query=new MotionPoint { X=current.X & 0xffff,Y=current.Y & 0xffff,Time=tick };
        return GetMouseMovePointsEx((uint)Marshal.SizeOf<MotionPoint>(),ref query,out var move,1,1)==1 &&
            (move.X & 0xffff)==query.X && (move.Y & 0xffff)==query.Y && move.Time==tick;
    }

    internal sealed class ArrowInputClock(uint observed,long before,(long Id,uint Tick) batch)
    {
        uint latest=observed;
        uint own=batch.Id==before+1 && unchecked((int)(batch.Tick-observed))>0 ? batch.Tick : 0;
        internal bool Accept(uint tick,Func<bool> exactMotion)
        {
            if (tick==latest) return true;
            bool ours=own!=0 && own==tick;
            if (!ours && !exactMotion()) return false;
            WeChatArrowTrace.Mark(ours ? ArrowStage.ArrowOwnInputSettled : ArrowStage.ArrowPointerMoved);
            own=0;
            latest=tick;
            return true;
        }
    }

    sealed class NativeArrowWork(WeChatDraftQa client,TargetWindow owner,WeChatSendShortcut shortcut,Func<string?> lostArrow,bool isText)
    {
        IntPtr editor;
        long priorBatch;
        Point pointer;
        ArrowInputClock? inputClock;
        bool accepted,interrupted;
        internal bool ReacquiredComposer { get; private set; }
        internal void ConfirmOwnPanelReturn()=>ReacquiredComposer=true;
        byte[]? before;
        string? cueBlock,completionBlock;
        string? fillBlock,packetBlock;
        WeChatArrowTrial.Pending? operation;
        readonly MediaSendProgress mediaProgress=new();
        bool mediaActive;
        StagedImage? image;
        bool reuseImage;
        internal void TrackImage(StagedImage receipt)=>image=receipt;
        internal bool UseExisting(StagedImage receipt)
        {
            if (before==null || receipt.After==null || NativeGuard()!=null ||
                !receipt.After.Same(client.CurrentImage(receipt.Before?.Divider,receipt.RenderedSource))) return false;
            image=receipt;
            reuseImage=true;
            WeChatArrowTrace.Mark(ArrowStage.ArrowImageReused);
            Accepted();
            return !interrupted;
        }
        internal MediaPasteObserver MediaObserver=>new(BeforeMediaPaste,AcceptedMediaPaste);
        internal WeChatArrowOutcome Outcome { get; private set; } = WeChatArrowOutcome.DraftOnly;
        internal string Diagnostic => Badge(fillBlock)+Badge(packetBlock)+Badge(cueBlock)+Badge(completionBlock);
        static string Badge(string? stamp)=>stamp==null ? "" : $" [{stamp}]";
        internal void FillBlock(string fixedCode)
        {
            if (fillBlock!=null) return;
            fillBlock=fixedCode;
            WeChatArrowTrace.Diagnostic(fixedCode);
        }

        internal void PacketBlock(string fixedCode)
        {
            if (packetBlock!=null) return;
            packetBlock=fixedCode;
            WeChatArrowTrace.Diagnostic(fixedCode);
        }

        void CueBlock(string fixedCode)
        {
            cueBlock=fixedCode;
            WeChatArrowTrace.Diagnostic(fixedCode);
        }

        void CompletionBlock(string fixedCode)
        {
            if (completionBlock!=null) return;
            completionBlock=fixedCode;
            WeChatArrowTrace.Diagnostic(fixedCode);
        }

        // The shared prefill is unchanged even if this optional cue is absent.
        internal void BeforeFill()
        {
            WeChatArrowTrace.Mark(ArrowStage.BeforeFill);
            priorBatch=DesktopLink.LastPrefill.Id;
            editor=client.EditorOwner();
            if (editor==0 || !client.Current()) { CueBlock("ArrowNoNativeEditorBefore"); return; }
            before=client.ArrowCue(wholeText:isText);
            if (before==null || client.EditorOwner()!=editor)
            {
                before=null;
                CueBlock("ArrowNoOpticalCueBefore");
            }
            else WeChatArrowTrace.Mark(ArrowStage.BeforeCueReady);
        }
        bool BeforeMediaPaste(MediaPastePacket packet)
        {
            mediaActive=true;
            if (NativeGuard()!=null || !mediaProgress.Before(packet))
            {
                WeChatArrowTrace.Mark(ArrowStage.MediaDispatchDenied);
                return false;
            }
            priorBatch=DesktopLink.LastPrefill.Id;
            WeChatArrowTrace.Mark(ArrowStage.MediaDispatchReady);
            return true;
        }

        void AcceptedMediaPaste(MediaPastePacket packet)
        {
            bool final=mediaProgress.Accept(packet);
            WeChatArrowTrace.Mark(final ? ArrowStage.MediaLastDispatchAccepted : ArrowStage.MediaStepAccepted);
            // Never arm the native submit off an early or incomplete paste.
            // Complete still requires the shared path to return success and
            // final optical/focus/input proof after clipboard restoration.
            if (final) Accepted();
        }

        static bool ReadInput(out uint tick)
        {
            var input=new LastInput { Size=(uint)Marshal.SizeOf<LastInput>() };
            bool read=GetLastInputInfo(ref input);
            tick=input.Tick;
            return read;
        }

        // Called only when the existing whole text / paste dispatch was accepted,
        // not when the clipboard packet was merely prepared.
        internal void Accepted()
        {
            WeChatArrowTrace.Mark(ArrowStage.DispatchAccepted);
            accepted=true;
            if (NativeGuard()!=null || !ReadInput(out var tick) || !GetCursorPos(out pointer))
            {
                interrupted=true;
                CompletionBlock("ArrowNoInputClock");
                return;
            }
            inputClock=new(tick,priorBatch,DesktopLink.LastPrefill);
        }
        internal void Observe()
        {
            if (accepted && !interrupted && !Unchanged()) interrupted=true;
        }

        string? NativeGuard()
        {
            var issue=lostArrow() ?? (editor!=0 && client.EditorOwner()==editor ? null : "ArrowNativeFocusChanged");
            if (issue!=null) CompletionBlock(issue);
            return issue;
        }

        bool Unchanged()
        {
            if (interrupted || NativeGuard()!=null) return false;
            if (inputClock!=null && ReadInput(out uint tick) && GetCursorPos(out var now) &&
                inputClock.Accept(tick,()=>IsPointerMotion(pointer,now,tick)))
            {
                pointer=now;
                return true;
            }
            CompletionBlock("ArrowInputClockChanged");
            return false;
        }

        internal async Task Complete(Func<bool> ordinaryGuard)
        {
            WeChatArrowTrace.Mark(ArrowStage.Complete);
            if (!accepted || before==null || mediaActive && !mediaProgress.DispatchComplete)
            {
                WeChatArrowTrace.Mark(ArrowStage.MissingFillFeedback);
                client.ArrowNotice="已走双击的填入流程，但未取得直发核对证据，未请求发送。请检查草稿。"+Diagnostic;
                return;
            }
            bool SameCompose()=>Unchanged() && ordinaryGuard() &&
                (!reuseImage || image!.After!.Same(client.CurrentImage(image.Before?.Divider,image.RenderedSource))) && Unchanged();
            operation ??= new WeChatArrowTrial.Pending(SameCompose,
                ()=>DesktopLink.RequestWeChatSend(owner,shortcut,SameCompose));
            operation.PrefillAccepted();
            // Verify within a single blink cycle. Clipboard restoration can
            // finish just as the caret enters its dark phase. The existing
            // focus and input guards must still hold at every sample.
            var deadline=Environment.TickCount64+(isText ? 1650 : 800);
            var textCue=isText ? new ArrowTextCue(before) : null;
            bool read=false,changed=false;
            while (SameCompose())
            {
                var after=client.ArrowCue(wholeText:isText);
                if (after!=null && !read) { read=true; WeChatArrowTrace.Mark(ArrowStage.PostCueRead); }
                bool steady=textCue?.Stable(after,Environment.TickCount64) ?? true;
                if (after!=null && (reuseImage || !CryptographicOperations.FixedTimeEquals(before,after)))
                {
                    if (!changed) { changed=true; WeChatArrowTrace.Mark(ArrowStage.PostInkChanged); }
                    if (steady && (isText ? client.ArrowTextTailCaret(editor) :
                        client.MixedContinuationCaret(editor,ordinaryArrow:true,nearPress:client.ConfirmedPhysicalPointer())) &&
                        SameCompose())
                    {
                        WeChatArrowTrace.Mark(ArrowStage.PostCaretOwned);
                        // No asynchronous gap, reactivation or retry between
                        // final proof and the single native keyboard request.
                        Outcome=operation.Finish(prefillSucceeded:true,SameCompose);
                        if (image!=null && Outcome is WeChatArrowOutcome.Requested or WeChatArrowOutcome.Uncertain)
                            image.Requested=true;
                        if (Outcome==WeChatArrowOutcome.DraftOnly)
                            client.ArrowNotice="发送前输入框状态变化，未请求发送。草稿请在微信检查。"+Diagnostic;
                        return;
                    }
                }
                if (Environment.TickCount64>=deadline) break;
                await Task.Delay(25);
            }
            bool same=SameCompose();
            WeChatArrowTrace.Mark(same ? ArrowStage.PostCueTimeout : ArrowStage.PostGuardLost);
            client.ArrowNotice=(same
                ? changed ? "已观察到填入，但未确认新文字和末尾光标，未请求发送。请检查草稿。"
                    : "未观察到当前输入框对这次填入的变化，未请求发送。请检查草稿。"
                : "预填后输入、会话或焦点变化，未请求发送。请检查草稿。")+Diagnostic;
        }
    }
    // Lightweight, foreground-owned cue only. No OCR, user draft text,
    // attachment enumeration/emptiness check, or saved pixels. Blink color
    // alone cannot be counted as a post-prefill visual change.
    byte[]? ArrowCue(bool wholeText=false)
    {
        int y=590+composerOffset;
        var area=wholeText ? ArrowTextCue.Area(rect.Width,rect.Height,y,composerShift) :
            new Rectangle(305+composerShift,y,rect.Width-329-composerShift,Math.Min(176,rect.Height-y-65));
        if (area.Width<250 || area.Width>WeChatMixedCaret.MaxBand+10 || area.Height<64 || !OwnPane(area)) return null;
        return Capture(area.X,area.Y,area.Width,area.Height,ArrowFingerprint,null);
    }

    static byte[]? ArrowFingerprint(Bitmap image)
    {
        var pixels=new int[image.Width*image.Height];
        try
        {
            var map=image.LockBits(new Rectangle(0,0,image.Width,image.Height),ImageLockMode.ReadOnly,PixelFormat.Format32bppArgb);
            try
            {
                if (map.Stride!=image.Width*4) return null;
                Marshal.Copy(map.Scan0,pixels,0,pixels.Length);
            }
            finally { image.UnlockBits(map); }
            var cue=new byte[pixels.Length];
            try
            {
                for (int i=0;i<pixels.Length;i++)
                {
                    int p=pixels[i],r=(byte)(p>>16),g=(byte)(p>>8),b=(byte)p;
                    cue[i]=(byte)(g-r>38 && g-b>23 ? 0 : Math.Min(r,Math.Min(g,b))<214 ? 1 : 0);
                }
                return SHA256.HashData(cue);
            }
            finally { Array.Clear(cue); }
        }
        finally { Array.Clear(pixels); }
    }
}
