using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace ReplyMate;

// Paste-only path for line breaks, tabs and emoji. A single input gesture may
// publish one UTF-16 packet; it may never emit an Enter key or retry a paste.
internal sealed partial class PreviewClipboard : IDisposable
{
    internal const string Unsupported = "无法安全备份原剪贴板，已保留原内容";
    internal const string RestoreIssue = "未能完整还原原剪贴板，请核对剪贴板和微信草稿";
    internal const string CleanupIssue = "临时内容可能仍在剪贴板，请核对剪贴板和微信草稿";
    internal const string CleanupIssueNotDispatched = "临时内容可能仍在剪贴板，请核对剪贴板";
    internal const string ChangedAfterPaste = "剪贴板已更新，已保留新内容，请核对微信草稿";
    const string Changed = "剪贴板已变化，已保留新内容";
    const string Busy = "剪贴板暂时不可用";
    const string Cancel = "已取消或聊天输入框已变化";
    // Internal deferral, never interpreted as a dispatch or returned to UI.
    const string WaitForOpaquePulse = "await-opaque-caret-pulse";
    const string NoOpaquePulse = "未能及时核对消息输入框光标，已保留原剪贴板";
    const uint Unicode = 13;
    const int MaxBytes = 4 * 1024 * 1024;
    const string Exclude = "ExcludeClipboardContentFromMonitorProcessing";
    const string History = "CanIncludeInClipboardHistory";
    const string Cloud = "CanUploadToCloudClipboard";
    static nint active;
    internal static bool Active(nint window) => window != 0 && Interlocked.CompareExchange(ref active,0,0) == window;

    readonly IDraftClipboard bus;
    readonly Packet original = new(), temporary = new();
    readonly HashSet<uint> allowed = new() { 1, 7, Unicode, 16 }; // ANSI, OEM, Unicode, locale
    uint staged,restored;
    bool published, rollbackFailed;

    PreviewClipboard(IDraftClipboard bus) => this.bus = bus;
    public void Dispose() { original.Dispose(); temporary.Dispose(); }

    sealed class Packet : IDisposable
    {
        readonly List<(uint Format, byte[] Bytes, IDisposable Block)> parts = new();

        internal bool Prepare(uint id, byte[] bytes, bool exact = true)
        {
            var block = DraftBlock.Create(bytes, exact);
            if (block == null) { CryptographicOperations.ZeroMemory(bytes); return false; }
            parts.Add((id, bytes, block));
            return true;
        }

        internal bool PrepareBitmap()
        {
            var bitmap=WinDraftClipboard.CopyClipboardBitmap();
            if(bitmap==null) return false;
            try
            {
                var expected=WinDraftClipboard.FingerprintClipboardBitmap();
                var cloned=bitmap.Fingerprint();
                if(expected==null || cloned==null || !expected.SequenceEqual(cloned)) {bitmap.Dispose();return false;}
                parts.Add((2,expected,bitmap));
                return true;
            }
            catch {bitmap.Dispose();throw;}
        }

        internal bool Write(IDraftClipboard bus, bool restoring)
        {
            bool ok = true;
            foreach (var (id, _, block) in parts)
            {
                bool Put() => block is DraftBitmap image ? image.Transfer(bus) : ((DraftBlock)block).Transfer(bus,id);
                if (Put()) continue;
                if (!restoring) return false;
                // Only a failed transfer retains the handle. Make one last
                // recovery attempt without dropping any remaining formats.
                if (!Put()) ok = false;
            }
            return ok;
        }

        internal bool Matches(IDraftClipboard bus, bool exact)
        {
            if (bus.Formats() is not { } ids) return false;
            if (exact && !ids.SequenceEqual(parts.Select(p => p.Format))) return false;
            // The OS can synthesize only these text companions here. Never
            // overwrite unrecognized additions even if the marker survived.
            if (!exact && ids.Any(id => id is not (1 or 7 or 16) && !parts.Any(p => p.Format == id))) return false;
            foreach (var (id, bytes, _) in parts)
            {
                var read = id==2 ? WinDraftClipboard.FingerprintClipboardBitmap() : bus.Read(id, bytes.Length + (exact ? 0 : 32));
                if (read == null) return false;
                try
                {
                    if (read.Length < bytes.Length || !read.AsSpan(0,bytes.Length).SequenceEqual(bytes) ||
                        read.AsSpan(bytes.Length).IndexOfAnyExcept((byte)0) >= 0) return false;
                }
                finally { CryptographicOperations.ZeroMemory(read); }
            }
            return true;
        }

        public void Dispose()
        {
            foreach (var (_, bytes, block) in parts)
            {
                block.Dispose();
                CryptographicOperations.ZeroMemory(bytes);
            }
            parts.Clear();
        }
    }

    bool PrepareText(string text,bool allowImageBoundary=false)
    {
        if ((!WeChatQaSamples.CanUsePreviewText(text) &&
            !(allowImageBoundary && WechatMixedDraft.CanUseImageBoundary(text))) ||
            text.IndexOfAny(['\ufffe','\uffff']) >= 0) return false;
        byte[] bytes;
        try { bytes = new UnicodeEncoding(false,false,true).GetBytes(text.ReplaceLineEndings("\r\n") + "\0"); }
        catch (EncoderFallbackException) { return false; }
        return PreparePayload(Unicode,bytes);
    }

    bool PreparePayload(uint format, byte[] bytes)
    {
        uint exclude = bus.Register(Exclude), history = bus.Register(History), cloud = bus.Register(Cloud);
        foreach (var id in new[] { exclude, history, cloud, bus.Register("HTML Format"),
            bus.Register("Rich Text Format"), bus.Register("UniformResourceLocatorW"), bus.Register("UniformResourceLocator") })
            if (id is < 0xc000 or > 0xffff || !allowed.Add(id)) return false;
        if (!allowed.Contains(format) || bytes.Length > (allowed.Contains(2u) ? 32 * 1024 * 1024 : MaxBytes)) return false;
        return temporary.Prepare(exclude, Guid.NewGuid().ToByteArray(), false) &&
            temporary.Prepare(history, new byte[4], false) && temporary.Prepare(cloud, new byte[4], false) &&
            temporary.Prepare(format, bytes, false);
    }

    static bool PermitImageSnapshot(PreviewClipboard lease,IDraftClipboard bus)
    {
        foreach(var f in new uint[]{2,8,17}) lease.allowed.Add(f);
        var png=bus.Register("PNG");
        return png>=0xc000 && lease.allowed.Add(png);
    }

    internal static Task<string?> PasteMixedPart(string? text, byte[]? png, IDraftClipboard bus,
        Func<bool> safe, Func<bool> caret, Func<bool> interrupted, Action paste, Func<int,Task> delay,
        Func<long> clock, DraftClipboardPermit? permit=null, uint? expectedSequence=null,
        Action<uint>? rememberRestored=null,Func<bool>? beforeDispatch=null,Action? accepted=null) =>
        PasteCore(lease => PermitImageSnapshot(lease,bus) &&
            (png==null ? text!=null && lease.PrepareText(text,allowImageBoundary:true) :
                lease.PreparePayload(bus.Register("PNG"), (byte[])png.Clone())),
            bus,safe,caret,interrupted,paste,delay,clock, recheckBlinkWhileStaged:true,
            permit:permit?.ScopedWeChat==true ? null : permit,
            expectedSequence:expectedSequence,rememberRestored:rememberRestored,
            beforeDispatch:beforeDispatch,accepted:accepted);

    bool StillOurs => staged != 0 && bus.Owner == bus.Window && bus.Sequence == staged;

    // A screenshot immediately before a multiline draft should not require a
    // second copy. Reuse the existing mixed-draft snapshot only for an isolated
    // Windows DIB packet, never a rich text/object with ancillary picture data.
    bool PermitStandaloneDib(uint[] formats, out uint pngFormat)
    {
        var png=pngFormat=bus.Register("PNG");
        uint[] markers=[bus.Register(Exclude),bus.Register(History),bus.Register(Cloud)];
        return formats.All(f=>f is 2 or 8 or 17 || f==png || markers.Contains(f)) &&
            PermitImageSnapshot(this,bus);
    }

    static bool RasterHeader(uint id, uint pngFormat, byte[] bytes)
    {
        if (id==pngFormat)
            return bytes.Length>=33 && bytes.AsSpan(0,16).SequenceEqual(
                (ReadOnlySpan<byte>)[137,80,78,71,13,10,26,10,0,0,0,13,73,72,68,82]);
        if (id is not (8 or 17)) return true;
        if (bytes.Length<40) return false;
        int size=BitConverter.ToInt32(bytes,0), width=BitConverter.ToInt32(bytes,4);
        long height=Math.Abs((long)BitConverter.ToInt32(bytes,8));
        int bpp=BitConverter.ToUInt16(bytes,14);
        // Only bounded raw 24/32-bit pixels, no linked profiles or palettes.
        return size is 40 or 108 or 124 && (id!=17 || size==124) &&
            bytes.Length>=size && width>0 && height>0 && width*height<=12_000_000 &&
            BitConverter.ToUInt16(bytes,12)==1 && bpp is 24 or 32 &&
            (BitConverter.ToUInt32(bytes,16)==0 || size>=108 && BitConverter.ToUInt32(bytes,16)==3) &&
            BitConverter.ToUInt32(bytes,32)==0 && (size<124 || BitConverter.ToUInt32(bytes,116)==0) &&
            ((width*(long)bpp+31)/32)*4*height<=bytes.Length-size;
    }

    // Unrestorable clipboard changes need a recent rising edge with two
    // visible samples, not a possibly trailing sample of a caret about to
    // disappear. Reserve time for the final clipboard/focus/caret checks.
    sealed class OpaqueCaretPulse(long budget,bool sameWeChatSource)
    {
        const int MinVisibleMs=25, MaxVisibleAgeMs=135, MaxOffAgeMs=110, ReserveMs=180;
        const int ScopedMaxGapMs=190,ScopedMaxOnPhaseMs=440,ScopedMaxSampleAgeMs=120;
        long off=-1, on=-1, lastVisible=-1;
        bool paired;
        internal void Observe(bool visible,long time)
        {
            if (!visible) { off=time; on=-1; lastVisible=-1; paired=false; return; }
            if (off>=0 && on<0 && time>=off && time-off<=(sameWeChatSource ? 170 : MaxOffAgeMs))
            { on=time; lastVisible=time; return; }
            if (!sameWeChatSource || on<0) return;
            // A full UI witness may take ~70–100 ms. Two distinct positive
            // samples within the same recent observed bright phase are more
            // useful than pretending its first sample is still current.
            if (time<lastVisible || time-lastVisible>ScopedMaxGapMs || time-on>ScopedMaxOnPhaseMs)
            { off=-1; on=-1; lastVisible=-1; paired=false; return; }
            if (time-on>=MinVisibleMs) paired=true;
            lastVisible=time;
        }
        internal bool HasTime(long time) => time>=0 && time<=budget-(sameWeChatSource ? 230 : ReserveMs);
        internal bool Ready(long time,bool beforeSwap=false)
        {
            if (!sameWeChatSource) return HasTime(time) && on>=0 && time-on is >=MinVisibleMs and <=MaxVisibleAgeMs;
            var deadline=beforeSwap ? budget-100 : budget-230;
            return time>=0 && time<=deadline && on>=0 && paired && time-on<=ScopedMaxOnPhaseMs &&
                time-lastVisible is >=0 and <=ScopedMaxSampleAgeMs;
        }
    }

    string? Stage(uint before, nint owner, Func<bool> ready, DraftClipboardPermit? permit,
        Func<bool>? irreversibleReady,Func<bool>? irreversibleFresh,Func<bool>? irreversibleDeadline,
        Func<bool>? personalDiscardReady)
    {
        if (!bus.Open()) return Busy;
        bool cleared = false, closed;
        try
        {
            if (bus.Owner != owner || bus.Sequence != before) return Changed;
            // Reject the whole packet before requesting data from private,
            // file, opaque object or unrecognized clipboard providers.
            bool personal=permit?.PersonalReplacement==true;
            int metadataLimit=personal ? IDraftClipboard.PersonalFormatLimit : IDraftClipboard.NormalFormatLimit;
            var formats = bus.Formats(metadataLimit);
            if (formats == null || formats.Length>metadataLimit) return Unsupported;
            bool textDraft=!allowed.Contains(2u);
            bool hasDib=formats.Contains(8u) || formats.Contains(17u);
            uint pngFormat=0;
            bool ownerless=owner==0 && formats.Length!=0;
            bool ownerlessReplacement=ownerless && permit?.OwnerlessReplacement==true;
            if (ownerlessReplacement && !permit!.Allows(bus,formats)) return Cancel;
            if (textDraft && ownerless && !ownerlessReplacement) return Unsupported;
            bool cannotSnapshot=ownerlessReplacement || formats.Length>IDraftClipboard.NormalFormatLimit ||
                textDraft && hasDib && !PermitStandaloneDib(formats,out pngFormat) ||
                formats.Length!=0 && !formats.Contains(Unicode) && !hasDib;
            if (cannotSnapshot && !personal) return Unsupported;
            bool opaque=cannotSnapshot || formats.Any(id=>!allowed.Contains(id));
            if (opaque && permit?.Allows(bus,formats)!=true) return Unsupported;
            bool Snapshot()
            {
                int left = allowed.Contains(2u) ? 32 * 1024 * 1024 : MaxBytes;
                foreach (var id in formats)
                {
                    if(id==2)
                    {
                        if(bus is not WinDraftClipboard || !original.PrepareBitmap()) return false;
                        continue;
                    }
                    var bytes = bus.Read(id, left);
                    if (bytes==null) return false;
                    if (bytes.Length==0 || bytes.Length>left || pngFormat!=0 && !RasterHeader(id,pngFormat,bytes))
                    {
                        CryptographicOperations.ZeroMemory(bytes);
                        return false;
                    }
                    if (!original.Prepare(id,bytes)) return false;
                    left -= bytes.Length;
                }
                return true;
            }
            // Prefer lossless restoration. If a known format turns out too
            // large/unavailable, the same explicit personal permission can
            // replace that exact packet, never a newer one and never a partly
            // reconstructed old clipboard. Unknown formats are not read.
            if (!opaque && !Snapshot())
            {
                original.Dispose();
                if (bus.Owner!=owner || bus.Sequence!=before) return Changed;
                if (!personal || permit?.Allows(bus,formats)!=true) return Unsupported;
                DraftTrace.Mark(DraftEvent.ClipboardPersonalSnapshotFallback);
                opaque = true;
            }
            // Delayed rendering can itself advance the sequence. Still
            // require the original contents/policy and a fresh input proof.
            if (bus.Formats(metadataLimit) is not { } current || !current.SequenceEqual(formats) ||
                !ready() || bus.Owner != owner || bus.Sequence != before) return Cancel;
            // Restorable paths can observe the next blink outside the lock.
            // Irreversible personal replacement requires a live caret first.
            if (opaque && personal && personalDiscardReady?.Invoke()!=true) return Cancel;
            if (opaque && permit?.Allows(bus,formats)!=true) return Cancel;
            // No file or test clipboard can grant itself this permission. If
            // the measured pulse is not ready, release the lock and let the
            // original attempt wait without touching the old payload.
            if (opaque && irreversibleReady!=null)
            {
                if (!irreversibleReady()) return WaitForOpaquePulse;
                // A setting change can occur while measuring the new caret.
                // Recheck the exact original permit, then ensure its lookup
                // didn't outlive the same caret pulse's remaining budget.
                if (permit?.Allows(bus,formats)!=true || irreversibleFresh?.Invoke()!=true) return Cancel;
            }
            if (opaque && permit?.ScopedWeChat==true &&
                (bus.Formats() is not { } finalFormats || !finalFormats.SequenceEqual(formats) ||
                 !permit.Allows(bus,finalFormats) || irreversibleDeadline?.Invoke()!=true))
            { DraftTrace.Mark(DraftEvent.ClipboardScopedRecheckDenied); return Cancel; }
            if (ownerlessReplacement &&
                (bus.Formats(metadataLimit) is not { } lastFormats || !lastFormats.SequenceEqual(formats) ||
                 !permit!.Allows(bus,lastFormats))) return Cancel;
            if (bus.Owner != owner || bus.Sequence != before) return Cancel;
            if (!bus.Empty()) return Busy;
            cleared = true;
            if (opaque) permit!.MarkDiscarded();
            if (opaque && permit?.ScopedWeChat==true) DraftTrace.Mark(DraftEvent.ClipboardScopedSwap);
            if (bus.Owner != bus.Window || !temporary.Write(bus, false) ||
                !temporary.Matches(bus, false) || bus.Sequence == 0 || bus.Sequence == before) return Busy;
            published = true;
        }
        finally
        {
            // A partial publication must be rolled back before unlocking.
            try { if (cleared && !published) { rollbackFailed = true; rollbackFailed = !RestoreLocked(); } }
            finally { closed = bus.Close(); if (published) staged = bus.Sequence; }
        }
        // CloseClipboard may synthesize text variants. Pin the final sequence
        // and independently check our nonce and payload under a fresh lock.
        if (!closed || !StillOurs || !bus.Open()) return Busy;
        bool verified;
        try { verified = StillOurs && temporary.Matches(bus, false) && StillOurs; }
        finally { closed = bus.Close(); }
        return verified && closed ? null : Busy;
    }

    bool RestoreLocked() => bus.Owner == bus.Window && (bus.Empty() || bus.Empty()) &&
        original.Write(bus, true) && original.Matches(bus, true);

    async Task<string?> Restore(bool dispatched, Func<int,Task> delay)
    {
        if (rollbackFailed) return RestoreIssue;
        if (!published) return null;
        string changed = dispatched ? ChangedAfterPaste : Changed;
        // Wait only to restore, never to dispatch. An intervening copy wins,
        // even one from the same process, including while waiting for the lock.
        for (int i = 0; i < 12; ++i)
        {
            if (staged == 0 || bus.Sequence == 0) return RestoreIssue;
            if (!StillOurs) return changed;
            if (bus.Open())
            {
                bool closed;
                string? result;
                try
                {
                    if (!StillOurs) return changed;
                    if (!temporary.Matches(bus, false) || !StillOurs) return RestoreIssue;
                    result = RestoreLocked() ? null : RestoreIssue;
                    // Capture the sequence while still locked. Never let a new
                    // copy arriving at CloseClipboard authorize the next part.
                    if (result==null) restored=bus.Sequence;
                }
                finally { closed = bus.Close(); }
                return closed ? result : RestoreIssue;
            }
            if (i < 11) await delay(40 + i*30);
        }
        return RestoreIssue;
    }

    internal static async Task<string?> Paste(string text, IDraftClipboard bus, Func<bool> safe, Func<bool> caret,
        Func<bool> interrupted, Action paste, Func<int,Task> delay, Func<long> clock, DraftClipboardPermit? permit=null,
        Action<string>? diagnostic=null,bool reacquiredCaret=false,bool freshTextEditor=false) =>
        await PasteCore(lease=>lease.PrepareText(text),bus,safe,caret,interrupted,paste,delay,clock,permit:permit,
            recheckRestorableTextBlink:true,diagnostic:diagnostic,reacquiredCaret:reacquiredCaret,freshTextEditor:freshTextEditor);

    static async Task<string?> PasteCore(Func<PreviewClipboard,bool> prepare, IDraftClipboard bus, Func<bool> safe, Func<bool> caret,
        Func<bool> interrupted, Action paste, Func<int,Task> delay, Func<long> clock, bool recheckBlinkWhileStaged=false,
        DraftClipboardPermit? permit=null, uint? expectedSequence=null,Action<uint>? rememberRestored=null,
        bool recheckRestorableTextBlink=false,Action<string>? diagnostic=null,
        Func<bool>? beforeDispatch=null,Action? accepted=null,bool reacquiredCaret=false,bool freshTextEditor=false)
    {
        nint window = bus.Window;
        if (window == 0 || Interlocked.CompareExchange(ref active, window, 0) != 0) return Busy;
        using var lease = new PreviewClipboard(bus);
        bool dispatched = false;
        string? issue = null;
        try
        {
            long start = clock();
            bool sameWeChatSource=permit?.ScopedWeChat==true;
            long irreversibleBudget=recheckBlinkWhileStaged || sameWeChatSource ? 1600 : 850;
            // Only an arrow that returned to its verified existing editor
            // gets two blink windows for a fully restorable text transfer.
            // Timing begins here, not at UI activation, release or native
            // focus restoration. This does not change the opaque deadline.
            long budget=reacquiredCaret && recheckRestorableTextBlink ? 1600 : irreversibleBudget;
            if (reacquiredCaret && recheckRestorableTextBlink)
                WeChatArrowTrace.Mark(sameWeChatSource ? ArrowStage.ClipReacquiredScopedBudget : ArrowStage.ClipReacquiredRestorableBudget);
            bool awaitCaret=recheckBlinkWhileStaged || recheckRestorableTextBlink;
            // The independently confirmed personal WeChat option authorizes losing the
            // unbackable packet even on a steady insertion caret. Require a
            // live caret at swap and paste, not an artificial blink/wait.
            var pulse=permit!=null && !permit.PersonalReplacement && (recheckRestorableTextBlink || sameWeChatSource) ?
                new OpaqueCaretPulse(irreversibleBudget,sameWeChatSource) : null;
#if DRAFT_QA_TRACE
            bool? lastSample=null;
#endif
            string dispatchDenial=Cancel;
            bool Current()
            {
                if (interrupted()) { DraftTrace.Mark(DraftEvent.ClipboardInterrupted); diagnostic?.Invoke("ClipInputHeldBefore"); return false; }
                if (!safe()) { DraftTrace.Mark(DraftEvent.ClipboardSessionLost); diagnostic?.Invoke("ClipSessionLost"); return false; }
                if (interrupted()) { DraftTrace.Mark(DraftEvent.ClipboardInterrupted); diagnostic?.Invoke("ClipInputHeldAfter"); return false; }
                var elapsed=clock()-start;
                if (elapsed>=0 && elapsed<=budget) return true;
                DraftTrace.Mark(DraftEvent.ClipboardBudgetExceeded);
                diagnostic?.Invoke("ClipBudgetExceeded");
                if (freshTextEditor) dispatchDenial="核对当前输入框超时";
                return false;
            }
            bool SampleCaret()
            {
                bool visible=caret();
                pulse?.Observe(visible,clock()-start);
#if DRAFT_QA_TRACE
                if(sameWeChatSource && lastSample!=visible)
                {
                    DraftTrace.Mark(visible ? DraftEvent.ClipboardScopedActiveSample : DraftEvent.ClipboardScopedInactiveSample);
                    lastSample=visible;
                }
#endif
                return visible;
            }
            bool Ready()
            {
                if (!Current()) return false;
                if (caret()) return Current();
                DraftTrace.Mark(DraftEvent.ClipboardCaretMissing);
                return false;
            }
            bool SamePacket()
            {
                if (lease.StillOurs) return true;
                DraftTrace.Mark(DraftEvent.ClipboardStagedChanged);
                diagnostic?.Invoke("ClipStagedPacketChanged");
                return false;
            }
            if (!Current()) { DraftTrace.Mark(DraftEvent.ClipboardPreflightLost); return Cancel; }
            if (!prepare(lease)) return "无法安全准备这段文字，已保留剪贴板";
            uint before = bus.Sequence;
            nint owner = bus.Owner;
            if (before == 0) return Busy;
            if (expectedSequence.HasValue && expectedSequence!=before || permit!=null && !permit.Current(bus))
                return Changed;
            for (int i = 0; i < 14; ++i)
            {
                if (!Current()) { DraftTrace.Mark(DraftEvent.ClipboardPreflightLost); return Cancel; }
                if (bus.Sequence != before || bus.Owner != owner) { DraftTrace.Mark(DraftEvent.ClipboardOwnerChanged); diagnostic?.Invoke("ClipOwnerChanged"); return Cancel; }
                if (SampleCaret()) break;
                if (i == 13) { DraftTrace.Mark(DraftEvent.ClipboardCaretMissing); return "未看到微信消息输入框光标"; }
                await delay(45);
            }
            bool pulseAborted=false;
            bool IrreversibleReady()
            {
                // Stage already checked Current() while locked immediately
                // before this scoped sample, and IrreversibleFresh rechecks it
                // afterwards. Avoid an extra capture that can eat the pulse.
                if (sameWeChatSource)
                {
                    if(interrupted()) { pulseAborted=true; return false; }
                    return SampleCaret() && pulse!.Ready(clock()-start,beforeSwap:true);
                }
                if (!Current()) { pulseAborted=true; return false; }
                if (!SampleCaret() || !pulse!.Ready(clock()-start)) return false;
                if (!Current()) { pulseAborted=true; return false; }
                return pulse.Ready(clock()-start);
            }
            bool IrreversibleFresh()=>Current() && pulse!.Ready(clock()-start,beforeSwap:true);
            bool IrreversibleDeadline()=>!interrupted() && pulse!.Ready(clock()-start,beforeSwap:true);
            string? StageSamePacket()=>lease.Stage(before,owner,awaitCaret ? Current : Ready,permit,
                pulse==null ? null : IrreversibleReady,pulse==null ? null : IrreversibleFresh,
                pulse==null ? null : IrreversibleDeadline,permit?.PersonalReplacement==true ? Ready : null);
            issue=StageSamePacket();
            if (issue==WaitForOpaquePulse && pulse!=null)
            {
                if(sameWeChatSource) DraftTrace.Mark(DraftEvent.ClipboardScopedWaitingForPulse);
                // Nothing was cleared. Wait outside the clipboard lock, on
                // the existing deadline and original sequence/source only.
                issue=NoOpaquePulse;
                const int interval=35;
                int samples=(int)(irreversibleBudget/interval)+1;
                for(int i=0;i<samples;i++)
                {
                    if (pulseAborted || !Current() || !permit!.Current(bus)) { issue=Cancel; break; }
                    if (!pulse.HasTime(clock()-start)) break;
                    if (SampleCaret() && pulse.Ready(clock()-start))
                    {
                        var result=StageSamePacket();
                        if (result!=WaitForOpaquePulse) { issue=result; break; }
                        if (pulseAborted) { issue=Cancel; break; }
                    }
                    if (i+1<samples) await delay(interval);
                }
                if(sameWeChatSource && issue==NoOpaquePulse) DraftTrace.Mark(DraftEvent.ClipboardScopedPulseTimedOut);
            }
            if (issue==Cancel) diagnostic?.Invoke("ClipStageDenied");
            DraftTrace.Mark(issue==null ? DraftEvent.ClipboardStaged : issue==Unsupported ? DraftEvent.ClipboardUnsupported : DraftEvent.ClipboardStageDenied);
            if (issue == null)
            {
                // After publication, the original permission is consumed and
                // the packet/sequence is pinned. A first text gesture can hit
                // a normal dark blink after the sidebar returns focus. Give it
                // the same bounded, total observation time as a returned arrow.
                // Never extend the pre-swap or opaque pulse deadline, re-stage,
                // grant focus, sleep on a good sample, or retry a paste.
                if (freshTextEditor && recheckRestorableTextBlink &&
                    (permit?.Discarded!=true || permit.PersonalReplacement))
                    budget=1600;
                bool visible=false;
                if (awaitCaret)
                {
                    // An insertion point can blink off between the first
                    // witness and the clipboard swap. Wait on the same staged
                    // packet and deadline; a focus change or new clipboard
                    // owner still stops immediately, with no dispatch.
                    for(int i=0;i<14 && Current() && SamePacket();i++)
                    {
                        if(caret()){visible=true;break;}
                        if(i==13)
                        {
                            DraftTrace.Mark(DraftEvent.ClipboardCaretMissing);
                            diagnostic?.Invoke("ClipStagedCaretMissing");
                            if (freshTextEditor) dispatchDenial="未能确认当前输入框光标";
                            break;
                        }
                        await delay(45);
                    }
                }
                bool ready=awaitCaret ? visible && Current() : Ready();
                // An onset authorizes the swap, not the paste. Immediately
                // before dispatch, require a new visible caret on the same
                // focused editor; no cached pulse or fallback injection.
                if (ready && pulse!=null && permit?.Discarded==true)
                    ready=caret() && Current() && clock()-start<=irreversibleBudget;
                // A synchronous observer may only narrow the existing route.
                // It cannot grant dispatch or replace the clipboard/owner check.
                if (ready && beforeDispatch!=null)
                    ready=beforeDispatch() && Current();
                if (!ready || !SamePacket())
                { DraftTrace.Mark(DraftEvent.ClipboardDispatchDenied); issue = dispatchDenial; }
                else
                {
                    DraftTrace.Mark(DraftEvent.ClipboardDispatch);
                    dispatched = true;
                    try
                    {
                        paste();
                        accepted?.Invoke();
                    }
                    finally { await delay(450); } // also allow a partial OS batch to settle
                    if (!safe()) issue = WeChatQaClipboard.UnknownInput;
                }
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or ExternalException or System.Security.SecurityException)
        { issue = dispatched ? WeChatQaClipboard.UnknownInput : Busy; }
        finally
        {
            try { issue = await lease.Restore(dispatched, delay) ?? issue; }
            catch (Exception ex) when (ex is InvalidOperationException or ExternalException or System.Security.SecurityException)
            { issue = RestoreIssue; }
            finally { Interlocked.Exchange(ref active, 0); }
        }
        if (issue==null && rememberRestored!=null)
        {
            if (lease.restored==0 || bus.Owner!=window || bus.Sequence!=lease.restored)
                return ChangedAfterPaste;
            rememberRestored(lease.restored);
        }
        return issue==RestoreIssue && permit?.Discarded==true
            ? (permit.ScopedWeChat && !dispatched ? CleanupIssueNotDispatched : CleanupIssue)
            : issue;
    }
}
