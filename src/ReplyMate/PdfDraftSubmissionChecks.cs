using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;

namespace ReplyMate;

internal static class PdfDraftSubmissionChecks
{
    static readonly MediaPastePacket OnlyPdf=new(MediaPasteKind.Pdf,1,1);

    static void Need(bool ok)
    {
        if (!ok) throw new InvalidOperationException("PDF submit eligibility expectation failed.");
    }

    static PdfDraft Prepare(string root)
    {
        var store=new LibraryStore(root);
        using var stream=new MemoryStream(Encoding.ASCII.GetBytes("%PDF-1.4\nSYNTHETIC CACHE LEASE\n%%EOF"));
        return PdfDraft.Prepare(store,store.WriteAssetCopy(stream,"file","QA-PDF-One-Shot.pdf"));
    }

    internal static void Lease(string root)
    {
        using var pdf=Prepare(root);
        string path=pdf.Location;
        Need(pdf.LeaseOpen && pdf.LockedPathMatches());
        using (var first=File.OpenHandle(path,FileMode.Open,FileAccess.Read,FileShare.Read))
        {
            using var again=File.OpenHandle(path,FileMode.Open,FileAccess.Read,FileShare.Read);
            var unrelatedPath=Path.Combine(root,"unrelated-synthetic.txt");
            File.WriteAllText(unrelatedPath,"This is not the staged file.");
            using var unrelated=File.OpenHandle(unrelatedPath,FileMode.Open,FileAccess.Read,FileShare.Read);
            Need(PdfDraft.SameFile(first,again) && !PdfDraft.SameFile(first,unrelated));
        }
        bool writeDenied=false,moveDenied=false;
        try { using var write=File.OpenHandle(path,FileMode.Open,FileAccess.Write,FileShare.ReadWrite); }
        catch (IOException) { writeDenied=true; }
        try { File.Move(path,path+".renamed"); }
        catch (IOException) { moveDenied=true; }
        Need(writeDenied && moveDenied && pdf.LockedPathMatches());
        pdf.Dispose();
        Need(!pdf.LeaseOpen && !pdf.LockedPathMatches());
        using var available=File.OpenHandle(path,FileMode.Open,FileAccess.Write,FileShare.Read);
        Need(!available.IsInvalid);
    }

    internal static void Guard(string root)
    {
        foreach (var scenario in new[]{"ok","blank","gate-blocked","unsettled","clipboard-error","no-native-accept",
            "before-focus","after-focus","late-focus","expired-editor","disposed-copy","duplicate","wrong-kind","wrong-total","early-claim"})
        {
            using var pdf=Prepare(Path.Combine(root,scenario));
            bool live=true;
            int gated=0,accepted=0;
            using var scoped=new PdfDraftSubmission(pdf,()=>live);
            var observed=scoped.Follow(new(_=>{gated++;return scenario!="gate-blocked";},_=>accepted++));
            if (scenario=="before-focus") live=false;
            if (scenario=="early-claim") Need(!scoped.TryClaimFile());
            var bus=new PreviewClipboardChecks.Fake();
            var copy=bus.Snapshot();
            if (scenario=="after-focus")
            {
                bus.OnWait=()=>live=false;
            }
            MediaPasteObserver bind=new(_=>observed.BeforeDispatch(scenario switch
                {
                    "wrong-kind"=>new(MediaPasteKind.Image,1,1),
                    "wrong-total"=>new(MediaPasteKind.Pdf,1,2),
                    _=>OnlyPdf
                }),packet=>
                {
                    if (scenario!="no-native-accept")
                    {
                        observed.Accepted(packet);
                        if (scenario=="duplicate") observed.Accepted(packet);
                    }
                });
            var issue=PreviewClipboard.PastePdf(pdf,bus,()=>true,()=>scenario!="blank",()=>false,
                ()=>{
                    Need(bus.Values.ContainsKey(15) && !bus.Locked);
                    bus.Pasted++;
                    if(scenario=="clipboard-error") throw new InvalidOperationException("Synthetic paste not accepted.");
                },ms=>{
                    bus.Time+=ms;
                    bus.OnWait?.Invoke();
                    return Task.CompletedTask;
                },()=>bus.Time,bind).GetAwaiter().GetResult();
            Need(bus.Same(copy) && !PreviewClipboard.Active(bus.Window));
            if (scenario=="unsettled") Need(!scoped.TryClaimFile());
            if (scenario=="disposed-copy") pdf.Dispose();
            bool complete=scoped.CompleteClipboard(issue);
            if (scenario=="late-focus") live=false;
            if (scenario=="expired-editor")
            {
                live=false;
                Need(!scoped.KeepWhileCurrent());
                live=true;
            }
            var claimed=scoped.TryClaimFile();
            Need(!scoped.TryClaimFile());
            if (scenario=="ok") Need(complete && claimed && gated==1 && accepted==1 && bus.Pasted==1);
            else
            {
                Need(!claimed && (complete==(scenario is "late-focus" or "expired-editor")));
                if (scenario is "before-focus" or "blank" or "wrong-kind" or "wrong-total" or "early-claim")
                    Need(gated==0 && accepted==0 && bus.Pasted==0);
                if(scenario=="duplicate") Need(accepted==1 && bus.Pasted==1);
            }
        }
    }
}
