using System;
using System.Linq;
using System.Threading.Tasks;

namespace ReplyMate;

internal enum WeChatSendShortcut { Enter, CtrlEnter }
internal enum WeChatArrowOutcome { NoPrefill, DraftOnly, Requested, Uncertain }

internal static class WeChatArrowTrial
{
    internal static WeChatSendShortcut? Configured(string? value) => value switch
    {
        "enter"=>WeChatSendShortcut.Enter, "ctrl-enter"=>WeChatSendShortcut.CtrlEnter, _=>null
    };

    internal static WeChatSendShortcut? Read(bool qaBuild,bool isolatedPortable,string[] args,Func<bool> hasMarker)
    {
        const string opt="--wechat-arrow-qa", mapping="--wechat-send-shortcut";
        if (!qaBuild || !isolatedPortable || args.Count(a=>a==opt)!=1 || args.Count(a=>a==mapping)!=1) return null;
        int index=Array.IndexOf(args,mapping);
        if (index+1>=args.Length || !hasMarker()) return null;
        return Configured(args[index+1]);
    }

    // A single, explicit arrow click is required; none of the normal row
    // double-click, keyboard shortcuts, hover, or menu routes use this ticket.
    internal sealed class Pending(Func<bool> current,Func<WeChatArrowOutcome> submit)
    {
        bool consumed, accepted;
        internal bool Current => !consumed && current();
        internal void PrefillAccepted()=>accepted=true;
        internal WeChatArrowOutcome Finish(bool prefillSucceeded,Func<bool> safeAfterFill)
        {
            if (consumed) return WeChatArrowOutcome.NoPrefill;
            consumed=true;
            if (!prefillSucceeded || !accepted) return WeChatArrowOutcome.NoPrefill;
            if (!current() || !safeAfterFill() || !current()) return WeChatArrowOutcome.DraftOnly;
            try { return submit(); }
            catch { return WeChatArrowOutcome.Uncertain; }
        }
    }
}

internal interface IOrdinaryWeChatArrow
{
    // Arm the binding, then reuse the exact user gesture's normal editor
    // admission on release. beginWork runs after admission, before any fill.
    string? ArmFailure => null;
    Func<WeChatArrowPayload,Func<bool>,Action,Task<WeChatArrowOutcome>>? Arm(TargetWindow target,WeChatSendShortcut shortcut);
}

// Snapshot only the explicitly clicked row. Media reads are deferred to the
// existing image preparation path, never from a hover or a selected draft.
internal sealed record WeChatArrowPayload(string? Text,Entry? Media,Func<ContentPart,string>? AssetPath,
    ContentPart? Pdf=null,Func<ContentPart,PdfDraft>? PreparePdfProbe=null)
{
    internal static bool Eligible(Entry? row,Func<ContentPart,string>? path,bool pdfProbe=false) => row!=null &&
        row.DeletedAt==null && (row.Parts.All(p=>p.Kind=="text") && WeChatQaSamples.CanUsePreviewText(row.PlainText) ||
            path!=null && WechatMixedDraft.IsImageDraftCandidate(row) || pdfProbe && PdfDraft.IsCandidate(row));

    internal static WeChatArrowPayload? Capture(Entry? row,Func<ContentPart,string>? path,Func<ContentPart,PdfDraft>? pdfProbe=null)
    {
        if (row==null || !Eligible(row,path,pdfProbe!=null)) return null;
        if (row.Parts.All(p=>p.Kind=="text")) return new(row.PlainText,null,null);
        if (pdfProbe!=null && PdfDraft.IsCandidate(row))
        {
            var part=row.Parts[0];
            return new(null,null,null,new ContentPart {Kind="file",Name=part.Name,Asset=part.Asset},pdfProbe);
        }
        var frozen=new Entry { Id=row.Id, Title=row.Title, CategoryId=row.CategoryId,
            Parts=row.Parts.Select(p=>new ContentPart { Kind=p.Kind, Text=p.Text, Asset=p.Asset,
                Name=p.Name, ParagraphBreaksBefore=p.ParagraphBreaksBefore }).ToList() };
        return new(null,frozen,path);
    }

    internal bool Matches(Entry row)
    {
        if (row.DeletedAt!=null) return false;
        if (Text!=null) return row.Parts.All(p=>p.Kind=="text") && row.PlainText==Text;
        if (Pdf!=null) return PdfDraft.IsCandidate(row) && row.Parts[0].Name==Pdf.Name && row.Parts[0].Asset==Pdf.Asset;
        if (Media==null || Media.Parts.Count!=row.Parts.Count || !WechatMixedDraft.IsImageDraftCandidate(row)) return false;
        return Media.Parts.Zip(row.Parts).All(pair=>pair.First.Kind==pair.Second.Kind && pair.First.Text==pair.Second.Text &&
            pair.First.Asset==pair.Second.Asset && pair.First.Name==pair.Second.Name &&
            pair.First.ParagraphBreaksBefore==pair.Second.ParagraphBreaksBefore);
    }
}

internal sealed class OrdinaryWeChatArrowGesture(Func<WeChatSendShortcut?> configured,Func<TargetWindow?> binding,
    Func<Library> library,Func<long> clock,Func<IOrdinaryWeChatArrow?> endpoint,
    Func<ContentPart,string>? assetPath=null,Func<ContentPart,PdfDraft>? pdfProbe=null)
{
    sealed record Press(object Arrow,Entry Row,WeChatArrowPayload Payload,string Id,TargetWindow Target,long Time,long Revision,
        WeChatSendShortcut Shortcut,Func<WeChatArrowPayload,Func<bool>,Action,Task<WeChatArrowOutcome>> Run);
    Press? pending;
    long revision;
    internal bool IsArmed=>pending!=null;

    internal bool Applicable(TargetWindow? target) =>
        target?.AppName=="微信" && target.ProcessName.Equals("Weixin",StringComparison.OrdinalIgnoreCase) && endpoint()!=null;

    const string UnsupportedPhrase="此话术格式不支持直接发送；若可双击填入，请核对草稿后手动发送。";

    const string ConfigureShortcut="左箭头未启用。请在常用设置中选与你微信一致的发送快捷键。";

    internal (string? Action,string Hint) Hint(Entry? row)
    {
        if (configured() is not WeChatSendShortcut shortcut) return (null,ConfigureShortcut);
        if (!DockOptions.Enabled(library().Settings,binding())) return (null,"微信吸附未开启，不能直发。");
        if (!WeChatArrowPayload.Eligible(row,assetPath,pdfProbe!=null)) return (null,UnsupportedPhrase);
        if (pdfProbe!=null && row!=null && PdfDraft.IsCandidate(row))
            return ("PDF 验收：仅放入草稿", "仅核对并填入 PDF 文件卡片，不会发送。");
        return ("填写并发送到当前微信输入框",shortcut==WeChatSendShortcut.Enter
            ? "单击填入并按微信的 Enter 发送当前输入框。"
            : "单击填入并按微信的 Ctrl+Enter 发送当前输入框。");
    }

    // A hover transition can be caused by returning focus to the IM. It
    // cancels an incomplete press, not a release already handed to the IM.
    internal void CancelIfPressed() { if (pending!=null) Cancel(); }
    internal void Cancel() { pending=null; revision++; }

    internal string? Down(object arrow,Entry? row,int clicks)
    {
        Cancel();
        if (clicks!=1) return null;
        if (configured() is not WeChatSendShortcut shortcut) return ConfigureShortcut;
        var target=binding();
        if (row==null || !library().Entries.Contains(row) || WeChatArrowPayload.Capture(row,assetPath,pdfProbe) is not {} payload)
            return UnsupportedPhrase;
        if (target==null || !Applicable(target) || !DockOptions.Enabled(library().Settings,target) ||
            endpoint() is not {} port)
            return "微信吸附已断开或关闭；未填入、未发送。";
        if (port.Arm(target,shortcut) is not {} run)
            return port.ArmFailure ?? "未核对当前微信输入框；未填入、未发送。请点击当前消息输入框。";
        pending=new(arrow,row,payload,row.Id,target,clock(),revision,shortcut,run);
        return null;
    }

    internal async Task<WeChatArrowOutcome?> Up(object arrow,Entry? row,Action beginWork)
    {
        var press=pending;
        pending=null;
        if (press==null || !ReferenceEquals(arrow,press.Arrow) || !ReferenceEquals(row,press.Row)) return null;
        bool started=false;
        bool Current()=>press.Revision==revision && configured()==press.Shortcut &&
            clock()-press.Time>=0 && clock()-press.Time<=(started && press.Payload.Media!=null ? 8500 : 4000) &&
            ReferenceEquals(binding(),press.Target) && DockOptions.Enabled(library().Settings,press.Target) &&
            library().Entries.Contains(press.Row) && press.Id==press.Row.Id && press.Payload.Matches(press.Row);
        if (!Current()) return WeChatArrowOutcome.NoPrefill;
        return await press.Run(press.Payload,Current,()=>{
            // All media steps share one absolute ticket, with enough time
            // for existing staged/restore budgets. An expired release can't
            // start another queued paste or renew it.
            started=true;
            beginWork();
        });
    }
}
