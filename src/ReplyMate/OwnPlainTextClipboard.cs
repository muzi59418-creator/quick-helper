using System;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;

namespace ReplyMate;

// Explicit user Copy on one of our own pure-text rows. This is not a paste
// permit. Publish only standard, materialized text; never inspect old data.
internal static class OwnPlainTextClipboard
{
    internal const uint Unicode = 13; // CF_UNICODETEXT
    // Leaves space in the existing 4 MiB snapshot budget for Windows'
    // synthesized ANSI/OEM text and locale, even with 4-byte code pages.
    internal const int MaxCodeUnits=256*1024;
    internal const string Invalid="文字过长或含有无法完整复制的字符，剪贴板未改动。";
    internal const string Busy="剪贴板暂时无法写入，请稍后再试。";
    internal const string Changed="剪贴板已更新，已保留新内容，未复制。";
    internal const string Cancelled="话术或窗口已变化，未复制。";
    internal const string TransferFailed="写入文字失败，剪贴板可能已清空。";
    internal const string CloseFailed="未能确认剪贴板已关闭，请核对是否已复制。";

    internal static bool SourceStillMatches(Entry entry,string captured) =>
        entry.DeletedAt==null && entry.Parts.All(p=>p.Kind=="text") &&
        string.Equals(entry.PlainText,captured,StringComparison.Ordinal);

    internal static async Task<string?> Write(string text,IDraftClipboard bus,Func<bool> stillWanted,Func<int,Task>? delay=null,
        Func<byte[],DraftBlock?>? prepare=null)
    {
        if (bus.Window==0 || !stillWanted()) return Cancelled;
        var startingSequence=bus.Sequence;
        if (startingSequence==0) return Busy;
        if (text.Length==0 || text.Length>MaxCodeUnits || text.Contains('\0')) return Invalid;
        // Same native clipboard text contract as the paste path: normalize
        // CRLF and store terminated, strict UTF-16LE, never truncating.
        var normalized=text.ReplaceLineEndings("\r\n");
        if (normalized.Length>MaxCodeUnits) return Invalid;
        byte[] bytes;
        try { bytes=new UnicodeEncoding(false,false,true).GetBytes(normalized+"\0"); }
        catch (EncoderFallbackException) { return Invalid; }
        DraftBlock? owned;
        try { owned=prepare==null ? DraftBlock.Create(bytes,false) : prepare(bytes); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
        using var block=owned;
        if (block==null) return Busy; // Preflight before any open or clear.

        delay ??= Task.Delay;
        for (int attempt=0;attempt<8;attempt++)
        {
            if (!stillWanted()) return Cancelled;
            if (bus.Sequence!=startingSequence) return Changed;
            if (bus.Open())
            {
                string? issue;
                bool closed;
                try
                {
                    // Under the lock, don't suppress another app's newer
                    // explicit copy when our open was busy or racing.
                    if (!stillWanted()) issue=Cancelled;
                    else if (bus.Sequence!=startingSequence) issue=Changed;
                    else if (!bus.Empty()) issue=Busy;
                    else if (bus.Owner!=bus.Window || !block.Transfer(bus,Unicode)) issue=TransferFailed;
                    else issue=null;
                }
                finally { closed=bus.Close(); }
                // Never repeat a write after EmptyClipboard, even on error.
                return closed ? issue : issue==null ? CloseFailed : issue+" "+CloseFailed;
            }
            if (attempt<7) await delay(40+attempt*30);
        }
        return Busy;
    }
}
