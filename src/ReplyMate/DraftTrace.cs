using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;

namespace ReplyMate;

// No string/event payloads. Do not persist client/window IDs, hashes, coordinates,
// row IDs, titles, clipboard state or contents. Absolute time is never written.
internal enum DraftEvent
{
    Started, ComposerDown, ActivationPending, ActivationHeld, UnconfirmedTapHint, OutsidePress, LostPress, MovedOrExpired,
    ReleaseDenied, TitleChanged, BlinkPending, Ready, BlinkExpired, LostFocus, SidebarExpired,
    SearchBlocked, ProtectEligible, ProtectIneligible, Protected, UnprotectedHit,
    FirstDirect, FirstNested, Second, FallbackRoute, PairChanged, NoBinding,
    Foreground, RecentSidebar, NoSidebarProof, OldSidebarProof, OtherForeground,
    Filling, Attempted, Blocked, Unconfirmed,
    BlinkSidebar, BlinkReturn, BlinkDenied,
    ReturnInvalid, ReturnNotSidebar, ReturnRequested, ReturnApiYes, ReturnApiNo,
    ReturnExpired, ReturnTransientZero, ReturnNoForeground, ReturnOther, ReturnTimeout, ReturnArrived,
    ReturnDeadline, ReturnNewPress,
    FillNoConsent, FillBindingChanged, FillForegroundLost, FillSearch, FillTitleChanged,
    AppendSeed, AppendInk, AppendClaim, AppendRejected, AppendCancelled, AppendNoSeed,
    AppendOwner, AppendAnchor, AppendNotEmpty, AppendAmbiguous, AppendInput, AppendMismatch,
    AppendLost, AppendExpired, AppendConfirmed,
    FillCaretTimeout, FillPreflightOk, RecheckBinding, RecheckForeground, RecheckSearch, RecheckTitle, ForegroundCaretReady, ForegroundCaretNotArmed, ForegroundCaretPaneDenied, ClipboardPreflightLost, ClipboardOwnerChanged,
    ClipboardStaged, ClipboardUnsupported, ClipboardStageDenied, ClipboardDispatchDenied, ClipboardDispatch,
    ClipboardInterrupted, ClipboardSessionLost, ClipboardBudgetExceeded, ClipboardCaretMissing, ClipboardStagedChanged,
    RecheckInputOwner, RecheckCurrentRow, RecheckGroupDeadline, BlinkHandoff,
    AppendOutside, AppendPendingUp, AppendUnpairedUp, AppendPairedUp,
    AppendSampleFailed, AppendStationaryOutside, AppendHeldTick, AppendAfterUpTick,
    AppendRoutedTick, AppendSidebarPulse, AppendPanelLost, AppendRowDown, AppendRowUp,
    AppendAwaitSecond, AppendPairedSecond, AppendUnpairedSecond, AppendPendingExpired,
    ForegroundPairPending, ForegroundPairLost
}

internal static class DraftTrace
{
    [Conditional("DRAFT_QA_TRACE")]
    internal static void Start(bool portable)
    {
#if DRAFT_QA_TRACE
        if (!portable || output!=null) return;
        output=TryOpen(new DirectoryInfo(AppContext.BaseDirectory));
        if (output==null) return;
        started=Environment.TickCount64;
        Mark(DraftEvent.Started);
#endif
    }

    [Conditional("DRAFT_QA_TRACE")]
    internal static void Mark(DraftEvent reason,long caretAt=-1)
    {
#if DRAFT_QA_TRACE
        if (output is not { } stream || sequence>=512) return;
        var now=Environment.TickCount64;
        if (reason==DraftEvent.ComposerDown) downAt=now;
        long Age(long stamp)=>stamp<0 || now<stamp ? -1 : now-stamp;
        string line=FormattableString.Invariant($"{++sequence}\t{reason}\t{Age(started)}\t{Age(downAt)}\t{Age(caretAt)}");
        // Only the sanitized counters enter this queue. Keep file I/O off the
        // WPF thread so tests don't change the timing of a short click.
        tail=tail.ContinueWith(_ => {
            try { stream.WriteLine(line); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ObjectDisposedException) { }
        },TaskScheduler.Default);
#endif
    }

#if DRAFT_QA_TRACE
    static StreamWriter? output;
    static int sequence;
    static long started,downAt=-1;
    static Task tail=Task.CompletedTask;
    internal static bool Enabled=>output!=null && sequence<512;

    // The build switch alone is not opt-in. Only an explicitly marked and
    // isolated, extracted test package is eligible. Never create directories.
    static StreamWriter? TryOpen(DirectoryInfo app)
    {
        try
        {
            const string prefix="quick-helper-0.2.6-preview.",suffix="-win-x64";
            if (app.Name!="app" || app.Parent is not { } package ||
                !package.Name.StartsWith(prefix,StringComparison.Ordinal) ||
                !package.Name.EndsWith(suffix,StringComparison.Ordinal) ||
                !int.TryParse(package.Name[prefix.Length..^suffix.Length],out int version) ||
                version<10 || package.Parent is not { } live ||
                !live.Name.StartsWith("extracted-live-qa",StringComparison.Ordinal) ||
                live.Parent is not { } home || !home.Name.StartsWith("QuickHelper-QA",StringComparison.Ordinal))
                return null;
            var data=new DirectoryInfo(Path.Combine(package.FullName,"PreviewData"));
            var marker=new FileInfo(Path.Combine(app.FullName,".qa-draft-trace"));
            if (!data.Exists || !marker.Exists || marker.Length!=0 ||
                marker.Attributes.HasFlag(FileAttributes.ReparsePoint) ||
                !File.Exists(Path.Combine(app.FullName,".quick-helper-portable-preview"))) return null;
            foreach (var item in new[]{app,data})
                for (DirectoryInfo? part=item; part!=null; part=part.Parent)
                    if (part.Attributes.HasFlag(FileAttributes.ReparsePoint)) return null;
            var path=Path.Combine(data.FullName,"draft-qa-"+Guid.NewGuid().ToString("N")+".tsv");
            return new StreamWriter(new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.ReadWrite))
                {AutoFlush=true};
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or System.Security.SecurityException)
        { return null; }
    }

    internal static void CheckIsolation(string root)
    {
        DirectoryInfo Package(string holder,int version)
        {
            string home=Path.Combine(root,holder,"extracted-live-qa","quick-helper-0.2.6-preview."+version+"-win-x64");
            Directory.CreateDirectory(Path.Combine(home,"PreviewData"));
            var app=Directory.CreateDirectory(Path.Combine(home,"app"));
            File.WriteAllText(Path.Combine(app.FullName,".quick-helper-portable-preview"),"");
            return app;
        }
        var approved=Package("QuickHelper-QATest",11);
        var old=Package("QuickHelper-QATest",8);
        var other=Package("ordinary",11);
        if (TryOpen(approved)!=null) throw new InvalidOperationException("未标记不应启用。");
        foreach (var app in new[]{approved,old,other}) File.WriteAllText(Path.Combine(app.FullName,".qa-draft-trace"),"");
        if (TryOpen(old)!=null || TryOpen(other)!=null) throw new InvalidOperationException("旧包和日常目录不得写入。");
        using var log=TryOpen(approved) ?? throw new InvalidOperationException("未启用隔离诊断。");
        output=log;
        try
        {
            Mark(DraftEvent.FirstDirect);
            Mark(DraftEvent.Blocked);
            // No gap lease here: an unknown foreground is an immediate rejection.
            var panel=(IntPtr)12;
            var chat=(IntPtr)23;
            foreach (var next in new[]{IntPtr.Zero,(IntPtr)34,chat})
            {
                var foreground=panel;
                bool ok=WeChatDraftQa.ReturnFromSidebar(panel,chat,()=>true,()=>foreground,
                    _=>{ foreground=next; return true; },_=>throw new InvalidOperationException("意外重试。")).GetAwaiter().GetResult();
                if (ok!=(next==chat)) throw new InvalidOperationException("回到前台校验异常。");
            }
            if (!tail.Wait(2000)) throw new InvalidOperationException("诊断写入超时。");
            var path=((FileStream)log.BaseStream).Name;
            log.Dispose();
            var rows=File.ReadAllLines(path);
            var expected=new[]{DraftEvent.FirstDirect,DraftEvent.Blocked,
                DraftEvent.ReturnRequested,DraftEvent.ReturnNoForeground,
                DraftEvent.ReturnRequested,DraftEvent.ReturnOther,
                DraftEvent.ReturnRequested,DraftEvent.ReturnArrived};
            if (rows.Length!=expected.Length) throw new InvalidOperationException("未按序输出。");
            for (var i=0;i<rows.Length;i++)
            {
                var fields=rows[i].Split('\t');
                if (fields.Length!=5 || !int.TryParse(fields[0],out _) || fields[1]!=expected[i].ToString() ||
                    !long.TryParse(fields[2],out _) || !long.TryParse(fields[3],out _) || !long.TryParse(fields[4],out _))
                    throw new InvalidOperationException("只允许原因枚举及计数、时长。");
            }
        }
        finally { output=null; }
    }
#endif
}
