using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;

namespace ReplyMate;

// Only the native, single local PDF case has been verified to leave a
// removable file card. This never grants the general attachment/send path.
internal sealed class PdfDraft : IDisposable
{
    readonly FileStream file;
    PdfDraft(FileStream file) => this.file=file;
    internal string Location => file.Name;
    public void Dispose() => file.Dispose();

    // A possible arrow route keeps the prepared PDF open for read, with
    // writes and deletion denied, until its one native request has returned.
    // The path is given to CF_HDROP; compare the path's file object with our
    // retained handle. No new read/hash of PDF contents or of the chat.
    internal bool LeaseOpen
    {
        get
        {
            try { return !file.SafeFileHandle.IsClosed && !file.SafeFileHandle.IsInvalid; }
            catch (ObjectDisposedException) { return false; }
        }
    }

    internal bool LockedPathMatches()
    {
        try
        {
            if (!LeaseOpen) return false;
            Local(Location);
            using var byPath=File.OpenHandle(Location,FileMode.Open,FileAccess.Read,FileShare.Read);
            return SameFile(file.SafeFileHandle,byPath) && LeaseOpen;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or
            ArgumentException or NotSupportedException or InvalidOperationException or System.Security.SecurityException)
        { return false; }
    }

    [StructLayout(LayoutKind.Sequential)]
    readonly record struct FileIdentity(ulong VolumeSerial,ulong LowFileId,ulong HighFileId);

    [DllImport("kernel32.dll",SetLastError=true)]
    [return:MarshalAs(UnmanagedType.Bool)]
    static extern bool GetFileInformationByHandleEx(SafeFileHandle handle,int type,out FileIdentity id,uint size);

    internal static bool SameFile(SafeFileHandle a,SafeFileHandle b)
    {
        // Win32 FILE_ID_INFO = an unsigned volume serial and 16 opaque bytes.
        // A provider without usable FILE_ID_INFO does not get native submit.
        const int fileIdInfo=18;
        uint size=(uint)Marshal.SizeOf<FileIdentity>();
        return size==24 && !a.IsClosed && !a.IsInvalid && !b.IsClosed && !b.IsInvalid &&
            GetFileInformationByHandleEx(a,fileIdInfo,out var first,size) &&
            GetFileInformationByHandleEx(b,fileIdInfo,out var second,size) &&
            (first.LowFileId!=0 || first.HighFileId!=0) && first==second;
    }

    internal static bool IsCandidate(Entry row) =>
        row.DeletedAt==null && row.Parts.Count==1 && row.Parts[0] is {Kind:"file"} part &&
        ValidName(part.Name) && ValidName(part.Asset);

    static bool ValidName(string? name) =>
        !string.IsNullOrWhiteSpace(name) && name.EndsWith(".pdf",StringComparison.OrdinalIgnoreCase) &&
        name==AttachmentTransfer.SafeName(name,".pdf") && name==name.Trim() &&
        !string.IsNullOrWhiteSpace(Path.GetFileNameWithoutExtension(name)) &&
        !name.Any(c=>char.GetUnicodeCategory(c)==System.Globalization.UnicodeCategory.Format);

    // Do not redirect a library attachment to a share, a device or a symlink.
    static void Local(string path)
    {
        if (path.Length>=260 || !Path.IsPathFullyQualified(path) || !char.IsAsciiLetter(path[0]) ||
            path[1]!=':' || new DriveInfo(path[..3]).DriveType is not (DriveType.Fixed or DriveType.Removable))
            throw new InvalidDataException("文件不在受支持的本地路径。");
        for (string? item=path; item!=null; item=Path.GetDirectoryName(item))
        {
            try
            {
                if (File.GetAttributes(item).HasFlag(FileAttributes.ReparsePoint))
                    throw new InvalidDataException("请使用本地 PDF，不支持链接文件。");
            }
            catch (FileNotFoundException) { } // The cache may not exist yet.
            catch (DirectoryNotFoundException) { }
        }
    }

    internal static PdfDraft Prepare(LibraryStore store, ContentPart part)
    {
        if (part.Kind!="file" || !ValidName(part.Asset) || !ValidName(part.Name))
            throw new InvalidDataException("文件名不符合单个 PDF 要求。");
        Local(store.Assets);
        var source=store.AssetPath(part);
        Local(source);
        using var input=new FileStream(source,FileMode.Open,FileAccess.Read,FileShare.Read);
        if (input.Length is <10 or >256L*1024*1024)
            throw new InvalidDataException("PDF 为空或超过 256 MB。");
        Span<byte> head=stackalloc byte[5];
        input.ReadExactly(head);
        Span<byte> tail=stackalloc byte[(int)Math.Min(1024,input.Length)];
        input.Position=input.Length-tail.Length;
        input.ReadExactly(tail);
        if (!head.SequenceEqual("%PDF-"u8) || tail.IndexOf("%%EOF"u8)<0)
            throw new InvalidDataException("文件不是可识别的 PDF，请检查附件。");

        // Keep the library asset locked for the entire copy. The cache uses a
        // SHA-256 directory, so same-name revisions cannot change an older card.
        var path=AttachmentTransfer.Prepare(store.Root,source,part.Name,Local);
        Local(path);
        var copy=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        try
        {
            if (!string.Equals(Path.GetFileName(path),part.Name,StringComparison.Ordinal) ||
                input.Length!=copy.Length ||
                Convert.ToHexString(SHA256.HashData(copy))!=Path.GetFileName(Path.GetDirectoryName(path)))
                throw new InvalidDataException("PDF 副本核对失败。");
            return new PdfDraft(copy);
        }
        catch { copy.Dispose(); throw; }
    }

    // DROPFILES: 20-byte header, pFiles=20, fWide=TRUE. One fully qualified
    // Unicode filename, then two NULs. No path-as-text or alternate attachment.
    internal byte[] Packet()
    {
        if (file.SafeFileHandle.IsClosed) throw new ObjectDisposedException(nameof(PdfDraft));
        var utf16=new UnicodeEncoding(false,false,true);
        var bytes=new byte[20+utf16.GetByteCount(Location)+4];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes,20);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(16),1);
        utf16.GetBytes(Location,bytes.AsSpan(20));
        return bytes;
    }

    internal static string Notice(bool attempted,string? issue) =>
        attempted ? "请在微信输入框核对 PDF 文件卡片，未发送。" :
        WeChatQaClipboard.Unconfirmed(issue) ? issue+"。请勿重复粘贴。" :
        (issue ?? "当前微信版本未验证单个 PDF 草稿")+"，未填入、未发送。";
}

internal sealed partial class PreviewClipboard
{
    internal static Task<string?> PastePdf(PdfDraft draft, IDraftClipboard bus,
        Func<bool> safe, Func<bool> blankCaret, Func<bool> interrupted, Action paste,
        Func<int,Task> delay, Func<long> clock,MediaPasteObserver? observer=null)
    {
        var packet=new MediaPastePacket(MediaPasteKind.Pdf,1,1);
        return PasteCore(lease =>
        {
            // Permit CF_HDROP for our outgoing packet only. Never snapshot an
            // existing file or opaque shell object as if it were ordinary text.
            const uint fileDrop=15;
            if (!lease.allowed.Add(fileDrop)) return false;
            try { return lease.PreparePayload(fileDrop,draft.Packet()); }
            finally { lease.allowed.Remove(fileDrop); }
        }, bus,safe,blankCaret,interrupted,paste,delay,clock,recheckBlinkWhileStaged:true,
            beforeDispatch:observer==null ? null : ()=>observer.BeforeDispatch(packet),
            accepted:observer==null ? null : ()=>observer.Accepted(packet));
    }
}
