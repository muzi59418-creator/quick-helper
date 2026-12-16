using System;
using System.IO;

namespace ReplyMate;

internal static partial class MediaPasteChecks
{
    internal static void ArrowSubmit()
    {
        var entry=new Entry { Id="synthetic-media", Title="验收图文", Parts=new() {
            new(){Kind="text",Text="first"},new(){Kind="image",Asset="synthetic.png",ParagraphBreaksBefore=1},
            new(){Kind="text",Text="last"} } };
        var captured=WeChatArrowPayload.Capture(entry,_=>throw new InvalidOperationException("Gesture must not read assets"));
        Need(captured?.Media!=null && captured.Matches(entry) && captured.Text==null);
        entry.Parts[1].ParagraphBreaksBefore=2;
        Need(!captured!.Matches(entry) && captured.Media!.Parts[1].ParagraphBreaksBefore==1);
        var file=new Entry { Parts=new() { new(){Kind="file",Asset="document.pdf"} } };
        file.Parts[0].Name="document.pdf";
        Need(WeChatArrowPayload.Capture(file,_=>"document.pdf")==null);
        var pdf=WeChatArrowPayload.Capture(file,null,_=>throw new InvalidOperationException("Only a physical QA action can prepare a PDF"));
        Need(pdf?.Pdf?.Asset=="document.pdf" && pdf.Text==null && pdf.Media==null && pdf.Matches(file));
        file.Parts[0].Name="renamed.pdf";
        Need(!pdf!.Matches(file));

        foreach (var variant in new[]{"image","mixed","blocked","lost-after-final","duplicate","other-focus"})
        {
            var progress=new MediaSendProgress();
            var f=new PreviewClipboardChecks.Fake();
            var plan=variant=="image" ? new[]{Image()} : new[]{Text(),Image(),Text()};
            int submitCalls=0;
            bool focus=true;
            var submit=new WeChatArrowTrial.Pending(()=>focus,()=>{
                submitCalls++;
                return WeChatArrowOutcome.Requested;
            });
            var issue=Fill(plan,f,new(packet=>variant!="blocked" || packet.Number!=2
                ? progress.Before(packet) : false, packet=>{
                if(progress.Accept(packet)) submit.PrefillAccepted();
                if(variant=="duplicate") progress.Accept(packet);
                if(packet.Final && variant=="lost-after-final") f.InFocus=false;
                if(packet.Final && variant=="other-focus") focus=false;
            }));
            var outcome=submit.Finish(issue==null && progress.DispatchComplete,()=>focus);
            bool success=variant is "image" or "mixed";
            Need((outcome==WeChatArrowOutcome.Requested)==success && submitCalls==(success ? 1 : 0));
            Need(submit.Finish(true,()=>true)==WeChatArrowOutcome.NoPrefill);
        }
        var wrong=new MediaSendProgress();
        Need(!wrong.Before(new(MediaPasteKind.Image,2,2)) &&
            !wrong.Before(new(MediaPasteKind.Image,1,1)) && !wrong.DispatchComplete);
    }
}