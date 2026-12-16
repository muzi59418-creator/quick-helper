using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace ReplyMate;

// Only generated files and the in-memory clipboard fixture. No desktop input.
internal static class PdfDraftChecks
{
    static void Check(bool ok) { if(!ok) throw new InvalidOperationException("PDF 草稿保护未通过"); }
    static ContentPart Make(LibraryStore library,string data) =>
        library.WriteAssetCopy(new MemoryStream(Encoding.ASCII.GetBytes(data)),"file","年会 资料（测试）.PDF");

    internal static void Files(string root)
    {
        var library=new LibraryStore(root);
        var first=Make(library,"%PDF-1.4\nA\n%%EOF");
        var second=Make(library,"%PDF-1.4\nB\n%%EOF");
        var row=new Entry { Parts=new(){first} };
        Check(PdfDraft.IsCandidate(row));
        row.DeletedAt=DateTime.Now;
        Check(!PdfDraft.IsCandidate(row));
        row.DeletedAt=null;
        row.Parts.Add(second);
        Check(!PdfDraft.IsCandidate(row));
        row.Parts[1]=new ContentPart {Text="前缀"};
        Check(!PdfDraft.IsCandidate(row));
        row.Parts.RemoveAt(1);
        var original=first.Name;
        foreach(var name in new[]{"", "other.txt","foo.pdf.exe","..\\bad.pdf", "a:b.pdf","CON.pdf","safe\u202e.pdf","a\0b.pdf"})
        {
            first.Name=name;
            Check(!PdfDraft.IsCandidate(row));
        }
        first.Name=original;
        var asset=first.Asset;
        first.Asset="..\\escape.pdf";
        Check(!PdfDraft.IsCandidate(row));
        first.Asset=asset;
        using var a=PdfDraft.Prepare(library,first);
        using var b=PdfDraft.Prepare(library,second);
        Check(a.Location!=b.Location && Path.GetFileName(a.Location)==original);
        Check(File.ReadAllBytes(library.AssetPath(first)).SequenceEqual(File.ReadAllBytes(a.Location)));
        Check(File.ReadAllBytes(library.AssetPath(second)).SequenceEqual(File.ReadAllBytes(b.Location)));
        foreach(var document in new[]{"","not a PDF","%PDF-1.4\ntruncated"})
        {
            try { using var bad=PdfDraft.Prepare(library,Make(library,document)); }
            catch (InvalidDataException) { continue; }
            Check(false);
        }
    }

    internal static void Paste(string root)
    {
        var library=new LibraryStore(root);
        using var pdf=PdfDraft.Prepare(library,Make(library,"%PDF-1.4\nHello\n%%EOF"));
        foreach(var scene in new[]{"ok","blank","focus","cancel","late","private","file","busy","unknown","after","changed"})
        {
            var f=new PreviewClipboardChecks.Fake();
            if(scene=="private") f.Values[0xc123]=new byte[]{1};
            if(scene=="file") f.Values[15]=new byte[]{1};
            if(scene=="busy") f.Reject=id=>id==15;
            var original=f.Snapshot();
            f.AfterClose=()=>{
                if(scene=="focus") f.InFocus=false;
                if(scene=="cancel") f.Stop=true;
                if(scene=="late") f.Time=1601;
            };
            var issue=PreviewClipboard.PastePdf(pdf,f,()=>f.InFocus,()=>scene!="blank",()=>f.Stop,
                () =>
                {
                    ++f.Pasted;
                    Check(!f.Locked && f.Values.Count==4 && !f.Values.ContainsKey(13));
                    var raw=f.Values[15];
                    Check(BitConverter.ToInt32(raw)==20 && raw.Skip(4).Take(12).All(b=>b==0) &&
                        BitConverter.ToInt32(raw,16)==1);
                    var paths=Encoding.Unicode.GetString(raw.AsSpan(20)).Split('\0');
                    Check(paths.Length>=3 && paths[0]==pdf.Location && paths.Skip(1).All(string.IsNullOrEmpty));
                    if(scene=="unknown") throw new InvalidOperationException();
                    if(scene=="after") f.InFocus=false;
                    if(scene=="changed") f.ExternalCopy(false);
                },
                ms=>{f.Time+=ms;return Task.CompletedTask;},()=>f.Time).GetAwaiter().GetResult();
            Check((issue==null)==(scene=="ok") && !f.Locked && !PreviewClipboard.Active(f.Window));
            Check(f.Pasted==(scene is "ok" or "unknown" or "after" or "changed" ? 1 : 0));
            Check(f.Same(original)==(scene!="changed"));
            if(scene is "private" or "file") Check(f.Reads==0 && f.Clears==0);
            if(scene is "unknown" or "after" or "changed")
                Check(!PdfDraft.Notice(false,issue).Contains("未填入"));
        }
    }
}
