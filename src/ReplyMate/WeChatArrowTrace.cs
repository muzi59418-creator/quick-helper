using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security;
using System.Text;
using System.Threading.Tasks;

namespace ReplyMate;

internal enum ArrowStage
{
    Started, Arm, ArmBusy, ArmClient, ArmOtherForeground, ArmSharedProof, ArmBinding, ArmWideCaretPending, Armed,
    ArmOnOwnPanel, ArmOnBoundChat, ArmWidePendingConflict, ArmWideOtherInput, ArmWideWrongBinding,
    ArmWideGeometry, ArmWideHeader, ArmWideNativeOwner, ArmWideCurrentPhysicalPress, ArrowForegroundReanchored,
    PhysicalPressOwned, PhysicalPressReady, PhysicalPressCaretPending, PhysicalPressRefused,
    ArrowWitnessPointer, ArrowWitnessNativeOwnerDenied, ArrowWitnessHeaderDenied,
    ArrowWitnessCaretNotVisible, ArrowWitnessReady, ArrowWitnessPassiveReady, ArrowWitnessRevoked, ArrowWitnessConsumed,
    ArrowWitnessParked, ArrowWitnessNoEligiblePark, ArrowWitnessParkExpired,
    ArrowWitnessPendingOwnPanel, ArrowWitnessPanelArrival, ArrowWitnessOtherPress, ArrowWitnessNoSample,
    ArrowPanelActivated, ArrowPanelDeactivated, ArrowPanelNativeDown, ArrowPanelNativeUp,
    ArrowPanelNotAffordance, ArrowPanelWpfDown, ArrowPanelWpfGuardBlocked,
    ArrowWitnessAgedOut, ArrowWitnessWrongForeground, ArrowWitnessBindingMismatch,
    ArrowWitnessWindowUnavailable, ArrowWitnessGeometryChanged,
    FillWaitingOwnPanel, FillOwnPanelReturnStarted, FillOwnPanelReturnRefused, FillOwnPanelCaretConfirmed,
    FillAwaitingForegroundCaret, FillAwaitingEditorRefused, FillCurrentConsentRefused, FillCurrentForegroundRefused,
    FillInputCaretTimeout,
    WideCaretWitnessed, WideCaretLost, WideCaretExpired, ArrowMouseKeptForeground,
    DoubleClickFirstReady, DoubleClickFirstBlocked, DoubleClickSecondReady, DoubleClickSecondBlocked,
    DoubleClickFillStarted, DoubleClickFillReturned, DoubleClickFillBlocked, DoubleClickClipboardUnsupported,
    Release, ReleaseInvalid, ReleaseSharedProof, FillEntered, BeforeFill, BeforeCueReady,
    ArrowNoNativeEditorBefore, ArrowNoOpticalCueBefore, DispatchAccepted, PasteReturned,
    PasteReturnedBlock, MediaDispatchReady, MediaDispatchDenied, MediaStepAccepted, MediaLastDispatchAccepted,
    PdfProbePacketReady, PdfProbePacketAccepted, PdfProbeUnconfirmed, PdfProbeStagedOnly,
    ArrowGestureChanged, ArrowBindingChanged, ArrowNativeBindingLost,
    ArrowInputHeld, ArrowNativeFocusChanged, ArrowNoInputClock, ArrowInputClockChanged,
    ArrowOwnInputSettled, ArrowPointerMoved, ArrowImageReused, ArrowImageMismatch,
    ArrowImageExpired, ArrowImageEditorChanged, ArrowImageNoBlankBefore, ArrowImageNoCardAfter, ArrowImageHashChanged,
    ArrowImageNoLiveFrame, ArrowImageInitialShapeUnknown, ArrowImageLiveShapeUnknown, ArrowImageCardMoved,
    FillBindingChanged, FillForegroundChanged, FillNativeEditorChanged, FillHeaderChanged,
    ClipInputHeldBefore, ClipSessionLost, ClipInputHeldAfter, ClipBudgetExceeded,
    ClipReacquiredRestorableBudget, ClipReacquiredScopedBudget,
    ClipOwnerChanged, ClipStageDenied, ClipStagedCaretMissing, ClipStagedPacketChanged,
    Complete, MissingFillFeedback, PostCueRead, PostInkChanged, PostCaretOwned, PostCueTimeout,
    PostGuardLost, NativeSubmitEntered, NativeSubmitBlocked, NativeSubmitRequested,
    NativeSubmitUncertain, EndNoPrefill, EndDraftOnly, EndRequested, EndUncertain
}

internal static class WeChatArrowTrace
{
#if WECHAT_ARROW_QA
    static StreamWriter? stream;
    static Task tail=Task.CompletedTask;
    static int sequence;
    internal static bool Enabled=>stream!=null;

    internal static bool EligibleDirectory(DirectoryInfo app,DirectoryInfo data,string[] args)
    {
        if (args.Count(a=>a=="--wechat-arrow-trace")!=1 ||
            app.Name!="app" || app.Parent is not {} package ||
            !package.Name.StartsWith("qa23-arrow-",StringComparison.Ordinal) ||
            data.Name!="PreviewData" || data.Parent?.FullName!=package.FullName ||
            !app.Exists || !data.Exists) return false;
        bool EmptyMarker(DirectoryInfo dir,string name)
        {
            var marker=new FileInfo(Path.Combine(dir.FullName,name));
            return marker.Exists && marker.Length==0 && !marker.Attributes.HasFlag(FileAttributes.ReparsePoint);
        }
        foreach (var side in new[]{app,data})
            for (DirectoryInfo? d=side;d!=null;d=d.Parent)
                if (d.Attributes.HasFlag(FileAttributes.ReparsePoint)) return false;
        return EmptyMarker(app,".quick-helper-portable-preview") &&
            EmptyMarker(data,".wechat-arrow-trial") && EmptyMarker(data,".wechat-arrow-trace");
    }

    internal static void Start(string root,string[] args)
    {
        if (stream!=null) return;
        try
        {
            var data=new DirectoryInfo(root);
            if (!EligibleDirectory(new DirectoryInfo(AppContext.BaseDirectory),data,args)) return;
            // Only fixed stage names and an event count. No times, content,
            // dimensions, handles, device identifiers, paths or image data.
            var path=Path.Combine(data.FullName,"wechat-arrow-trace-"+Guid.NewGuid().ToString("N")+".txt");
            stream=new StreamWriter(new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.Read),
                new UTF8Encoding(false)){AutoFlush=true};
            Mark(ArrowStage.Started);
        }
        catch (Exception e) when(e is IOException or UnauthorizedAccessException or ArgumentException or SecurityException) {}
    }
#endif

    [Conditional("WECHAT_ARROW_QA")]
    internal static void Mark(ArrowStage stage)
    {
#if WECHAT_ARROW_QA
        if (stream is not {} output || sequence>=256) return;
        var row=FormattableString.Invariant($"{++sequence}\t{stage}");
        tail=tail.ContinueWith(_=>{
            try { output.WriteLine(row); }
            catch (Exception e) when(e is IOException or ObjectDisposedException or UnauthorizedAccessException) {}
        },TaskScheduler.Default);
#endif
    }

    [Conditional("WECHAT_ARROW_QA")]
    internal static void Diagnostic(string? fixedCode)
    {
#if WECHAT_ARROW_QA
        if (fixedCode!=null && Enum.TryParse<ArrowStage>(fixedCode,out var code) &&
            string.Equals(fixedCode,code.ToString(),StringComparison.Ordinal))
            Mark(code);
#endif
    }
}