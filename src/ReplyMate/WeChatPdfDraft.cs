using System;
using System.IO;
using System.Threading.Tasks;

namespace ReplyMate;

public partial class MainWindow
{
    async Task QaFillPdf(Entry row,WeChatDraftQa guard)
    {
        DraftTrace.Mark(DraftEvent.PdfGestureEntered);
        busy=true;
        try
        {
            var chosen=target;
            var list=ActiveEntryList;
            var original=row.Parts[0];
            var part=new ContentPart {Kind="file",Name=original.Name,Asset=original.Asset};
            bool SameRow()=>ReferenceEquals(chosen,target) && ReferenceEquals(guard,weChatQa) &&
                !modal && !dragInProgress && IsVisible && ReferenceEquals(list,ActiveEntryList) &&
                list.Items.Contains(row) && store.Data.Entries.Contains(row) &&
                store.Data.Settings.DoubleClickAction=="fill" && PdfDraft.IsCandidate(row) &&
                ReferenceEquals(row.Parts[0],original) && part.Name==original.Name && part.Asset==original.Asset;
            ClearActionNotice();
            bool attempted=await guard.TryFillPdf(()=>PdfDraft.Prepare(store,part),SameRow);
            Status(PdfDraft.Notice(attempted,guard.ClipboardBlock));
        }
        catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException or
            NotSupportedException or ArgumentException or InvalidOperationException or System.Security.SecurityException)
        {
            Status((e is InvalidDataException ? e.Message : "请检查 PDF 是否存在且可读取。")+" 未发送，请核对草稿。");
        }
        finally { busy=false; }
    }
}

internal sealed partial class WeChatDraftQa
{
    internal Task<bool> TryFillPdf(Func<PdfDraft> prepare,Func<bool> sameRow) =>
        TryFillPdf(prepare,sameRow,pdfReadinessProbe:false);

    async Task<bool> TryFillPdf(Func<PdfDraft> prepare,Func<bool> sameRow,bool pdfReadinessProbe)
    {
        ClipboardBlock=null;
        LastClipboardPermit=null;
        if (!previewTextOnly || enterprise || mixedWatch!=null || target?.AppName!="微信" ||
            pdfReadinessProbe && !useQaArrowClipboard ||
            !WeChatAttachmentTrial.ClientVersionMatches(target.ProcessId,false) || !sameRow())
        { DraftTrace.Mark(DraftEvent.PdfScopeDenied); return false; }
        var epoch=GestureEpoch;

        var bus=new WinDraftClipboard(sidebar);
        uint sequence=bus.Sequence;
        PdfDraftSubmission? proof=null;
        try
        {
            return await TryFillCore(ClipboardPaste,true);
        }
        finally { proof?.Dispose(); }

        async Task<string?> ClipboardPaste(Func<bool> safe,Func<bool> caret)
        {
            var editor=EditorOwner();
            if (editor==0 || target==null || mixedWatch!=null || sequence==0)
            { DraftTrace.Mark(DraftEvent.PdfEditorUnconfirmed); return "无法核对微信输入框或剪贴板"; }
            var watch=mixedWatch=new MixedWatch(target.Handle,editor,DesktopLink.KeyDown(1));
            // The existing media staging budget includes file preparation.
            // A late copy can warm the cache but never renew the gesture.
            var start=Environment.TickCount64;
            bool Expired()=>Environment.TickCount64-start is <0 or >1600;
            bool CurrentEditor()=>epoch==GestureEpoch &&
                sameRow() && !watch.Cancelled && safe() &&
                WatchCurrent(watch,DesktopLink.GetForegroundWindow(),DesktopLink.KeyDown(1));
            bool EmptyInput()
            {
                if (!caret()) return false;
                bool blank=false;
                PrepareAppend(null,(surface,_,focus)=>blank=surface.Blank && editor==focus);
                if(!blank) DraftTrace.Mark(DraftEvent.PdfBlankProofDenied);
                return blank;
            }
            bool Interrupted()=>Expired() || DesktopLink.KeyDown(1) || Interrupt() ||
                DesktopLink.KeyDown(0x5b) || DesktopLink.KeyDown(0x5c);
            try
            {
                if (!CurrentEditor() || Interrupt()) return "会话或按键已变化";
                // The second WPF press can still be held. Nothing is staged
                // until release, and subsequent clicks invalidate this action.
                var pressedAt=Environment.TickCount64;
                while (DesktopLink.KeyDown(1))
                {
                    if (Environment.TickCount64-pressedAt>180 || !CurrentEditor() || Interrupt())
                        return "鼠标未松开或会话已变化";
                    await Task.Delay(15);
                }
                DraftTrace.Mark(DraftEvent.PdfPreparationStarted);
                var draft=await Task.Run(prepare);
                using var ordinaryLease=pdfReadinessProbe ? null : draft;
                if (pdfReadinessProbe) proof=new(draft,CurrentEditor);
                if (Expired()) { DraftTrace.Mark(DraftEvent.PdfPreparationExpired); return "准备 PDF 超时，请重新点击输入框后双击"; }
                if (!CurrentEditor() || Interrupted() || bus.Sequence!=sequence)
                { DraftTrace.Mark(DraftEvent.PdfEditorOrClipboardChanged); return "会话、话术或剪贴板已变化"; }
                DraftTrace.Mark(DraftEvent.PdfPasteAttempt);
                MediaPasteObserver? observer=proof?.Follow(new(_=>{
                    WeChatArrowTrace.Mark(ArrowStage.PdfProbePacketReady);
                    return true;
                },_=>WeChatArrowTrace.Mark(ArrowStage.PdfProbePacketAccepted)));
                var issue=await PreviewClipboard.PastePdf(draft,bus,CurrentEditor,EmptyInput,Interrupted,
                    DesktopLink.PasteQaText,Task.Delay,()=>Environment.TickCount64,observer);
                if (proof==null) return issue;
                if (!proof.CompleteClipboard(issue) || !proof.KeepWhileCurrent())
                {
                    WeChatArrowTrace.Mark(ArrowStage.PdfProbeUnconfirmed);
                    return issue ?? "未能核对 PDF 草稿，请在微信检查";
                }
                WeChatArrowTrace.Mark(ArrowStage.PdfProbeStagedOnly);
                return null;
            }
            finally { mixedWatch=null; }
        }
    }
}
