using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace ReplyMate;

internal static partial class MediaPasteChecks
{
    static void Need(bool ok)
    {
        if (!ok) throw new InvalidOperationException("Media paste observer expectation failed.");
    }

    static Task Delay(PreviewClipboardChecks.Fake f,int ms)
    {
        Need(!f.Locked);
        f.Time+=ms;
        f.OnWait?.Invoke();
        return Task.CompletedTask;
    }

    static string? Fill(WechatMixedDraft.Part[] plan,PreviewClipboardChecks.Fake f,
        MediaPasteObserver observer,Func<bool>? guard=null) =>
        WechatMixedDraft.FillClipboard(plan,f,guard ?? (()=>f.InFocus),()=>true,()=>true,()=>false,()=>{
            f.Pasted++;
            f.OnPaste?.Invoke();
        },ms=>Delay(f,ms),()=>f.Time,null,observer).GetAwaiter().GetResult();

    static WechatMixedDraft.Part Image()=>new(null,[1,2,3]);
    static WechatMixedDraft.Part Text()=>new("synthetic media",null);

    internal static void Order()
    {
        foreach (var plan in new[]{new[]{Image()},new[]{Text(),Image(),Text()},
            new[]{Image(),new WechatMixedDraft.Part("\n",null),Image()}})
        {
            var f=new PreviewClipboardChecks.Fake();
            var original=f.Snapshot();
            List<MediaPastePacket> before=new(),after=new();
            f.OnPaste=()=>{
                var packet=before[^1];
                Need(!f.Locked && f.Pasted==before.Count && after.Count+1==f.Pasted);
                Need(f.Values.ContainsKey(packet.Kind==MediaPasteKind.Image ? f.Register("PNG") : 13));
            };
            var issue=Fill(plan,f,new(packet=>{
                Need(!f.Locked && f.Pasted==after.Count);
                before.Add(packet);
                return true;
            },packet=>{
                Need(!f.Locked && f.Pasted==after.Count+1);
                after.Add(packet);
            }));
            Need(issue==null && f.Same(original) && f.Pasted==plan.Length && !PreviewClipboard.Active(f.Window));
            var expected=plan.Select((part,i)=>new MediaPastePacket(part.Png==null ?
                MediaPasteKind.Text : MediaPasteKind.Image,i+1,plan.Length)).ToArray();
            Need(before.SequenceEqual(expected) && after.SequenceEqual(expected) &&
                after.Count(packet=>packet.Final)==1 && after[^1].Final);
        }
    }

    internal static void Refusals()
    {
        foreach(var scenario in new[]{"reject-step","unknown-native","changed-packet","changed-focus","changed-after-final",
            "unknown-original","deny-at-composer"})
        {
            var f=new PreviewClipboardChecks.Fake();
            if (scenario=="unknown-original") f.Values[0xc123]=[9,8];
            var original=f.Snapshot();
            var plan=new[]{Text(),Image(),Text()};
            List<MediaPastePacket> before=new(),after=new();
            f.OnPaste=()=>{
                if (scenario=="unknown-native" && f.Pasted==2)
                    throw new InvalidOperationException("Injected test outcome is unknown.");
            };
            f.OnWait=()=>{
                if (scenario=="changed-after-final" && f.Pasted==3) f.InFocus=false;
            };
            var issue=Fill(plan,f,new(packet=>{
                before.Add(packet);
                if (scenario=="changed-packet" && packet.Number==2) f.ExternalCopy(false);
                if (scenario=="changed-focus" && packet.Number==2) f.InFocus=false;
                return scenario!="reject-step" || packet.Number!=2;
            },packet=>after.Add(packet)),
                ()=>f.InFocus && scenario!="deny-at-composer");
            Need(issue!=null && !PreviewClipboard.Active(f.Window) && !f.Locked);
            if (scenario=="changed-after-final")
                Need(f.Pasted==3 && before.Count==3 && after.Count==3 && after[^1].Final);
            else if (scenario is "unknown-original" or "deny-at-composer")
                Need(f.Pasted==0 && before.Count==0 && after.Count==0);
            else
                Need(f.Pasted==(scenario=="unknown-native" ? 2 : 1) && before.Count==2 &&
                    after.Count==1 && after[0].Number==1 && !after[0].Final);
            if (scenario is "unknown-original" or "deny-at-composer") Need(f.Clears==0 && f.Reads==0);
            if (scenario=="changed-packet") Need(f.Owner!=f.Window && f.Values[13].SequenceEqual(Encoding.Unicode.GetBytes("new\0")));
            else Need(f.Same(original));
        }
    }

    internal static void Pdf(string root)
    {
        var store=new LibraryStore(root);
        var part=store.WriteAssetCopy(new MemoryStream(Encoding.ASCII.GetBytes("%PDF-1.4\nMedia Test\n%%EOF")),"file","QA-Pdf-Callback.pdf");
        using var pdf=PdfDraft.Prepare(store,part);
        foreach(var scenario in new[]{"ok","deny","not-blank","native-unknown","native-focus-after","external-file"})
        {
            var f=new PreviewClipboardChecks.Fake();
            if(scenario=="external-file") f.Values[15]=[7];
            var original=f.Snapshot();
            List<MediaPastePacket> gated=new(),accepted=new();
            var result=PreviewClipboard.PastePdf(pdf,f,()=>f.InFocus,()=>scenario!="not-blank",()=>false,()=>{
                Need(!f.Locked && f.Values.ContainsKey(15) && !f.Values.ContainsKey(13));
                Need(gated.Count==1 && accepted.Count==0);
                f.Pasted++;
                if(scenario=="native-unknown") throw new InvalidOperationException();
                if(scenario=="native-focus-after") f.InFocus=false;
            },ms=>Delay(f,ms),()=>f.Time,new(packet=>{gated.Add(packet); return scenario!="deny";},
                packet=>{Need(f.Pasted==1); accepted.Add(packet);})).GetAwaiter().GetResult();
            var one=new MediaPastePacket(MediaPasteKind.Pdf,1,1);
            Need((result==null)==(scenario=="ok") && f.Same(original) && !f.Locked && !PreviewClipboard.Active(f.Window));
            if (scenario is "ok" or "native-focus-after")
                Need(f.Pasted==1 && gated.SequenceEqual(new[]{one}) && accepted.SequenceEqual(new[]{one}) && one.Final);
            else
            {
                Need(f.Pasted==(scenario=="native-unknown" ? 1 : 0) && accepted.Count==0);
                Need(gated.Count==(scenario is "deny" or "native-unknown" ? 1 : 0));
            }
        }
    }
}
