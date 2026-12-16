using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;

namespace ReplyMate;

// Personal WeChat's standard Clipboard HTML/RTF handling discards inline images
// in the verified client version. It does accept Unicode and PNG separately at
// the caret, without sending. Replay only the already-validated ordered parts.
// A failed or interrupted step stops; never auto-undo a user's current draft.
internal static class WechatMixedDraft
{
    internal record Part(string? Text,byte[]? Png);
    const int MaxParts=7;
    const int MaxSteps=MaxParts*2-1; // Blank separators can occur between two pictures.
    const int MaxEncoded=9*1024*1024;
    const int MaxSource=20*1024*1024;
    internal static bool IsImageDraftCandidate(Entry e) =>
        e.DeletedAt==null && e.Parts.Count is >=1 and <=MaxParts &&
        e.Parts.All(x=>x.Kind is "text" or "image") &&
        e.Parts.Any(x=>x.Kind=="image");

    internal static IReadOnlyList<Part> Prepare(Entry e,Func<ContentPart,string> path)
    {
        if(!IsImageDraftCandidate(e)) throw new InvalidDataException("只支持最多七段文字与图片，不包含本地文件。");
        var ordered=new List<Part>();
        long encoded=0;
        foreach(var part in e.Parts)
        {
            if(part.Kind=="text")
            {
                if(!WeChatQaSamples.CanUsePreviewText(part.Text)) throw new InvalidDataException("其中一段文字超长或无法保留原格式。");
                ordered.Add(new(part.Text,null));
                continue;
            }
            using var data=new FileStream(path(part),FileMode.Open,FileAccess.Read,FileShare.Read);
            if(data.Length>MaxSource) throw new InvalidDataException("图片过大，未写入草稿。");
            var decoder=BitmapDecoder.Create(data,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnDemand);
            if(decoder.Frames.Count!=1) throw new InvalidDataException("动画或多帧图片暂不支持自动填入。");
            var frame=decoder.Frames[0];
            if((long)frame.PixelWidth*frame.PixelHeight>12_000_000)
                throw new InvalidDataException("图片尺寸过大，未写入草稿。");
            var encoder=new PngBitmapEncoder();
            encoder.Frames.Add(frame);
            using var buffer=new MemoryStream();
            encoder.Save(buffer);
            encoded+=buffer.Length;
            if(encoded>MaxEncoded) throw new InvalidDataException("图片合计大小超过 9 MB。");
            ordered.Add(new(null,buffer.ToArray()));
        }
        return WithParagraphs(e.Parts,ordered);
    }

    internal static IReadOnlyList<Part> WithParagraphs(IReadOnlyList<ContentPart> source,IReadOnlyList<Part> ordered)
    {
        var output=new List<Part> {ordered[0]};
        for (int i=1;i<ordered.Count;i++)
        {
            var left=output[^1];
            var right=ordered[i];
            int breaks=source[i].ParagraphsBefore;
            // Old imports sometimes already carry the break as literal
            // leading/trailing text. Do not create an extra blank line.
            if (source[i].ParagraphBreaksBefore==null &&
                (left.Text?.EndsWith('\n')==true || left.Text?.EndsWith('\r')==true ||
                right.Text?.StartsWith('\n')==true || right.Text?.StartsWith('\r')==true)) breaks=0;
            if (breaks!=0)
            {
                var separator=new string('\n',breaks);
                if (left.Text!=null) output[^1]=left with {Text=left.Text+separator};
                else if (right.Text!=null) right=right with {Text=separator+right.Text};
                else output.Add(new(separator,null));
            }
            output.Add(right);
        }
        if(output.Any(x=>x.Text!=null && !CanUseImageBoundary(x.Text) && !WeChatQaSamples.CanUsePreviewText(x.Text)))
            throw new InvalidDataException("其中一段文字超长或无法保留原格式。");
        return output;
    }

    internal static bool CanUseImageBoundary(string text) => text.Length is >0 and <=100 &&
        text.All(c=>c=='\n');
    internal static async Task<string?> Fill(IReadOnlyList<Part> ordered,nint sidebar,Func<bool> safe,Func<bool> caret,
        Func<bool> continuationCaret,DraftClipboardPermit? permit=null,MediaPasteObserver? observer=null)
    {
        var start=Environment.TickCount64;
        bool Interrupted()=>DesktopLink.KeyDown(1) || DesktopLink.KeyDown(2) || DesktopLink.KeyDown(0x10) || DesktopLink.KeyDown(0x11) ||
            DesktopLink.KeyDown(0x12) || DesktopLink.KeyDown(0x5b) || DesktopLink.KeyDown(0x5c) ||
            DesktopLink.KeyDown(0x1b) || DesktopLink.KeyDown(0x0d);
        bool InBudget()
        {
            if (Environment.TickCount64-start is >=0 and <=6000) return true;
            DraftTrace.Mark(DraftEvent.RecheckGroupDeadline);
            return false;
        }
        bool Current()=>InBudget() && !Interrupted() && safe() && InBudget() && !Interrupted();
        // WPF dispatches the double-click on the second down, which may still
        // be held for a short moment. Do not interpret that intended release
        // as another click and do not stage clipboard data while it is held.
        while (DesktopLink.KeyDown(1))
        {
            if (Environment.TickCount64-start>180 || !safe()) return "鼠标未松开或会话已变化，未填入";
            await Task.Delay(15);
        }
        return await FillClipboard(ordered,new WinDraftClipboard(sidebar),Current,caret,continuationCaret,
            Interrupted,DesktopLink.PasteQaText,Task.Delay,()=>Environment.TickCount64,permit,observer);
    }

    internal static async Task<string?> FillClipboard(IReadOnlyList<Part> ordered,IDraftClipboard bus,
        Func<bool> current,Func<bool> caret,Func<bool> continuationCaret,Func<bool> interrupted,
        Action paste,Func<int,Task> delay,Func<long> clock,DraftClipboardPermit? permit,
        MediaPasteObserver? observer=null)
    {
        var expectedClipboard=bus.Sequence;
        int dispatchedParts=0;
        return await FillOrdered(ordered,current,async part=>
        {
            if(bus.Sequence!=expectedClipboard || dispatchedParts>0 && bus.Owner!=bus.Window)
                return "剪贴板已变化，已停止";
            var packet=new MediaPastePacket(part.Png==null ? MediaPasteKind.Text : MediaPasteKind.Image,
                dispatchedParts+1,ordered.Count);
            var r=await PreviewClipboard.PasteMixedPart(part.Text,part.Png,bus,
                current,dispatchedParts==0 ? caret : continuationCaret,interrupted,paste,delay,clock,
                dispatchedParts==0 ? permit : null,expectedClipboard,
                dispatchedParts+1<ordered.Count ? sequence=>expectedClipboard=sequence : null,
                observer==null ? null : ()=>observer.BeforeDispatch(packet),
                observer==null ? null : ()=>observer.Accepted(packet));
            if(r==null) dispatchedParts++;
            return r;
        });
    }

    internal static string Notice(Entry row,bool attempted,string? issue)
    {
        var kind=row.Parts.All(p=>p.Kind=="image") ? "图片" : "图文";
        if (attempted) return $"请核对{kind}草稿，未发送。";
        // Only the exact preflight refusal proves zero dispatch. Other errors,
        // including a failure on a later segment, can leave a partial draft.
        if (issue==PreviewClipboard.Unsupported)
            return $"{issue}。{kind}未填入、未发送。";
        return (issue ?? $"当前微信版本不支持{kind}填入") + "，未发送。";
    }

    internal static async Task<string?> FillOrdered(IReadOnlyList<Part> ordered,Func<bool> safe,Func<Part,Task<string?>> paste)
    {
        if(ordered.Count is <1 or >MaxSteps || !ordered.Any(p=>p.Png!=null) || ordered.Any(p=>(p.Text==null)==(p.Png==null)))
            return "图文格式未核对";
        for(int i=0;i<ordered.Count;i++)
        {
            if(!safe()) return i==0 ? "会话或光标已变化，未填入" : "图文只尝试填入前 "+i+" 段，请核对草稿";
            var issue=await paste(ordered[i]);
            if(i>0 && issue==PreviewClipboard.Unsupported)
                return $"第 {i+1} 段因剪贴板保护停止，前 {i} 段可能已填入，请先核对草稿";
            if(issue!=null)
                return i==0 ? issue : "图文已停止（第 "+(i+1)+" 段），请核对草稿后再试：" + issue;
        }
        return null;
    }
}
