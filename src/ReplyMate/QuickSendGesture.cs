using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;

namespace ReplyMate;

// The real WeChat sidecar has a draft-only path. Only the isolated local
// test or recipient-proof fixture ever uses the send path below.
// Keep the actual row, not SelectedItem (which can refer to an unrelated phrase).
internal sealed class QuickSendGesture(Func<TargetWindow?> binding, Func<Library> library,
    Func<TestChatWindow,bool> focused, Func<long> clock, IComposePort? helper=null)
{
    sealed record Press(object Arrow, Entry Row, string Id, string Text, TargetWindow Target,
        TestChatWindow Chat, long Revision, long Time);
    sealed record SelfPress(object Arrow, Entry Row,string Id,string Text,TargetWindow Target,
        ComposeSnapshot Proof,long Time);
    Press? pending;
    SelfPress? pendingSelf;
    internal string LastDestination { get; private set; } = "";

    static string? SendableText(Entry row)
    {
        if (row.DeletedAt != null || row.Parts.Any(p => p.Kind != "text")) return null;
        var text = row.PlainText;
        return WeChatQaSamples.CanUsePreviewText(text) ? text : null;
    }

    internal bool HasVerifiedCompose(TargetWindow? target) => helper!=null &&
        target?.AppName=="微信" && target.ProcessName.Equals("Weixin",StringComparison.OrdinalIgnoreCase);

    internal async Task<bool> PrefillCurrent(TargetWindow target,Entry row,string text,Func<bool> gestureCurrent)
    {
        if (helper==null || !HasVerifiedCompose(target)) return false;
        bool Current() => gestureCurrent() && ReferenceEquals(binding(),target) &&
            DockOptions.Enabled(library().Settings,target) && library().Entries.Contains(row) &&
            SendableText(row)==text;
        try
        {
            if (!Current() || helper.Inspect(target) is not ComposeSnapshot initial) return false;
            return await ComposeTransactions.Prefill(helper,target,initial,text,Current,emptyOnly:false)!=null;
        }
        catch { return false; }
    }

    // The same preflight drives the icon, tooltip and mouse-down message. No desktop
    // probe, staging, clipboard action or recipient lookup is permitted on hover.
    string? Unavailable(TargetWindow? target, TestChatWindow? chat, Entry? row, Library data, out string? text)
    {
        text = null;
        if (target == null) return "未选择发送目标。左箭头直发仅限本地测试会话。";
        if (chat == null)
        {
            if (target.AppName != "微信")
                return $"{target.AppName}直发不可用：无法核验收件人和完整草稿（含附件）。\n请核对内容后手动发送。";
            if (!HasVerifiedCompose(target)) return FileHelperGuard.Unavailable;
            if (!data.Settings.AllowVerifiedWeChatDirectSend) return "微信直发未开启，未发送。";
            if (!DockOptions.Enabled(data.Settings,target)) return "微信吸附未开启，未发送。";
        }
        else if (!data.Settings.DirectSend)
            return "本地直发未开启。可在设置 → 常用设置中开启直接发送。";
        if (row == null || row.DeletedAt != null || !data.Entries.Contains(row)) return "话术已变化，未发送。";
        text = SendableText(row);
        if (text == null) return "左箭头只支持纯文字话术，未发送。";
        if (chat != null && !focused(chat)) return "请先点击本地测试会话的消息输入框，未发送。";
        if (chat != null && !chat.EmptyComposer) return "输入框已有草稿或附件，未改动、未发送。";
        return null;
    }

    internal (string? ActionName, string Hint) ArrowHint(Entry? row)
    {
        var target = binding();
        var chat = target == null ? null : DesktopLink.LocalChat(target);
        if (Unavailable(target,chat,row,library(),out _) is string reason) return (null,reason);
        return chat != null
            ? ("直发到本地测试会话", "单击发送本条纯文字到本地测试会话。")
            : ("核验后直发到当前微信会话", "单击核验当前会话和空草稿，通过后发送本条纯文字。");
    }

    internal void Cancel() { pending = null; pendingSelf = null; }

    internal string? Begin(object arrow, Entry? row, int clicks)
    {
        Cancel();
        if (clicks != 1) return null;
        var target = binding();
        var chat = target == null ? null : DesktopLink.LocalChat(target);
        if (Unavailable(target,chat,row,library(),out var text) is string reason) return reason;
        if (target == null || row == null || text == null) return "话术或窗口已变化，未发送。";
        if (chat == null)
        {
            if (helper==null) return FileHelperGuard.Unavailable;
            var stamp=clock();
            try
            {
                if (!target.ProcessName.Equals("Weixin",StringComparison.OrdinalIgnoreCase) ||
                    helper.Inspect(target) is not ComposeSnapshot proof || !proof.Ready(target) || proof.Draft!=string.Empty)
                    return FileHelperGuard.Unavailable;
                pendingSelf=new SelfPress(arrow,row,row.Id,text,target,proof,stamp);
                return null;
            }
            catch { return FileHelperGuard.Unavailable; }
        }
        pending = new Press(arrow,row,row.Id,text,target,chat,chat.InputRevision,clock());
        return null;
    }

    internal async Task<string?> Release(object arrow, Entry? row)
    {
        var intent = pending;
        var self = pendingSelf;
        Cancel(); // Never replay an up-event or retry after an uncertain dispatch.
        LastDestination="";
        if (self!=null && helper!=null)
        {
            if (!ReferenceEquals(self.Arrow,arrow) || !ReferenceEquals(self.Row,row)) return null;
            bool Valid() => clock()-self.Time is >=0 and <=1200 && ReferenceEquals(binding(),self.Target) &&
                library().Settings.AllowVerifiedWeChatDirectSend && DockOptions.Enabled(library().Settings,self.Target) &&
                library().Entries.Contains(self.Row) && self.Id==self.Row.Id && SendableText(self.Row)==self.Text;
            var sent=await ComposeTransactions.Send(helper,self.Target,self.Proof,self.Text,Valid);
            if (sent==ComposeDispatch.NotSent) throw new InvalidOperationException(FileHelperGuard.Changed);
            if (sent!=ComposeDispatch.Accepted) throw new InvalidOperationException(FileHelperGuard.Uncertain);
            LastDestination="当前微信会话";
            return self.Id;
        }
        if (intent == null || !ReferenceEquals(intent.Arrow,arrow) || !ReferenceEquals(intent.Row,row)) return null;

        bool Current() => (clock() - intent.Time) is >= 0 and <= 1200 &&
            library().Settings.DirectSend && ReferenceEquals(binding(),intent.Target) &&
            ReferenceEquals(DesktopLink.LocalChat(intent.Target),intent.Chat) &&
            library().Entries.Contains(intent.Row) && intent.Row.Id == intent.Id &&
            SendableText(intent.Row) == intent.Text;
        if (!Current() || intent.Revision != intent.Chat.InputRevision || !focused(intent.Chat))
            throw new InvalidOperationException("话术、窗口或输入框已变化，未发送。");
        await intent.Chat.SendLocalText(intent.Target,intent.Text,Current,() => focused(intent.Chat));
        LastDestination="本地测试会话";
        return intent.Id;
    }
}

public partial class MainWindow
{
    readonly QuickSendGesture quickSend;
    readonly OrdinaryWeChatArrowGesture? ordinaryArrow;
    readonly bool retainArrowTrialNotice;
    static Border? QuickSendBorder(object? hit)
    {
        for (var item=hit as DependencyObject;item is System.Windows.Media.Visual;
            item=System.Windows.Media.VisualTreeHelper.GetParent(item))
            if (item is Border { Name:"QuickSendArrow" } arrow) return arrow;
        return null;
    }

    internal static bool IsQuickSendArrow(object? hit)=>QuickSendBorder(hit)!=null;
    bool IsOrdinaryArrow => ordinaryArrow?.Applicable(target)==true;

    bool PreserveQuickSendFocus()
    {
        var gestureList = ActiveEntryList;
        if (!gestureList.IsVisible || target==null || DesktopLink.GetForegroundWindow()!=target.Handle ||
            !DesktopLink.TryCursorPoint(out var screen)) return false;
        var hit=gestureList.InputHitTest(gestureList.PointFromScreen(screen));
        // Hidden hover controls can resolve after WM_MOUSEACTIVATE. Keep
        // foreground on the real WeChat window for the eligible phrase row.
        // This only prevents sidecar activation; only a landed arrow gesture
        // can actually fill and request a send.
        bool keep=IsQuickSendArrow(hit) || IsOrdinaryArrow && QuickSendAllowed() &&
            RoutedRow(gestureList,hit as DependencyObject)?.Content is Entry row &&
            ordinaryArrow!.Hint(row).Action!=null;
        if (keep) WeChatArrowTrace.Mark(ArrowStage.ArrowMouseKeptForeground);
        return keep;
    }

    // Leave a separate hit area even when unavailable: no fall-through to the row.
    void RefreshQuickSendArrow(Border arrow)
    {
        var row = arrow.DataContext as Entry;
        var (action,hint)=IsOrdinaryArrow ? ordinaryArrow!.Hint(row) : quickSend.ArrowHint(row);
        bool available = action != null;
        arrow.Cursor = available ? Cursors.Hand : Cursors.No;
        if (arrow.Child is System.Windows.Shapes.Path glyph) glyph.IsEnabled = available;
        arrow.ToolTip = hint;
        AutomationProperties.SetName(arrow, action ?? "直发不可用");
        AutomationProperties.SetHelpText(arrow, hint);
    }
    void QuickSendArrow_Changed(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is Border { IsVisible: true } arrow) RefreshQuickSendArrow(arrow);
    }
    void QuickSendArrow_Enter(object sender, MouseEventArgs e) => RefreshQuickSendArrow((Border)sender);
    void QuickSendArrow_Leave(object sender, MouseEventArgs e)
    {
        quickSend.Cancel();
        ordinaryArrow?.CancelIfPressed();
        ToolTipService.SetIsEnabled((Border)sender,true);
    }

    bool QuickSendAllowed() => !busy && !modal && !dragInProgress && !showPreview &&
        !dockWidth.IsUserMovingOrSizing && ActiveEntryList.ContextMenu?.IsOpen != true &&
        SearchHistoryOverlay.Visibility != Visibility.Visible;

    void QuickSendArrow_Down(object sender, MouseButtonEventArgs e)
    {
        quickSend.Cancel();
        ordinaryArrow?.Cancel();
        if (QuickSendBorder(e.OriginalSource) is not {} arrow)
        {
            if(IsOrdinaryArrow) WeChatArrowTrace.Mark(ArrowStage.ArrowPanelNotAffordance);
            return;
        }
        if(IsOrdinaryArrow) WeChatArrowTrace.Mark(ArrowStage.ArrowPanelWpfDown);
        e.Handled = true;
        StopHover();
        dragItem = null;
        qaGesture.Reset();
        if (!QuickSendAllowed() || !ReferenceEquals(sender,ActiveEntryList))
        {
            if(IsOrdinaryArrow) WeChatArrowTrace.Mark(ArrowStage.ArrowPanelWpfGuardBlocked);
            return;
        }

        RefreshQuickSendArrow(arrow);
        var row = RoutedRow(ActiveEntryList,arrow)?.Content as Entry;

        bool realArrow=IsOrdinaryArrow;
        var issue = realArrow ? ordinaryArrow!.Down(arrow,row,e.ClickCount) : quickSend.Begin(arrow,row,e.ClickCount);
        if (realArrow && issue==null && row!=null && e.ClickCount==1 && ordinaryArrow!.IsArmed)
            listDraft?.RowPress(row.Id,e.Timestamp);
        if (issue != null)
        {
            // Do not stack a tooltip and a second, conflicting toast over the row.
            ToolTipService.SetIsEnabled(arrow,false);
            Status(issue);
        }
    }

    async void QuickSendArrow_Up(object sender, MouseButtonEventArgs e)
    {
        if (QuickSendBorder(e.OriginalSource) is not {} arrow) { quickSend.Cancel(); ordinaryArrow?.Cancel(); return; }
        e.Handled = true;
        dragItem = null;
        if (!QuickSendAllowed() || !ReferenceEquals(sender,ActiveEntryList))
        { quickSend.Cancel(); ordinaryArrow?.Cancel(); return; }
        var row = RoutedRow(ActiveEntryList,arrow)?.Content as Entry;

        try
        {
            if (ordinaryArrow?.IsArmed==true)
            {
                var outcome=await ordinaryArrow.Up(arrow,row,()=>{
                    ClearActionNotice();
                    busy=true;
                });
                string? message=outcome switch {
                    WeChatArrowOutcome.Requested=>"已请求微信发送。请核对当前会话，勿重复点击。",
                    WeChatArrowOutcome.Uncertain=>"系统未能确认发送请求，请先检查微信，勿重复点击。",
                    WeChatArrowOutcome.DraftOnly=>weChatQa?.ArrowNotice ??
                        "已尝试填入，但未重新核对到同一个输入框或填入反馈，未请求发送。",
                    WeChatArrowOutcome.NoPrefill=>weChatQa?.ArrowNotice ??
                        "填入未完成或当前输入框已变化，未请求发送。",
                    _=>null
                };
                if (message!=null) ShowActionNotice(DraftClipboardPermit.Notice(message,weChatQa?.ClipboardBlock,
                    weChatQa?.LastClipboardPermit),retainTrialResult:retainArrowTrialNotice);
                return;
            }
            busy=true;
            if (await quickSend.Release(arrow,row) is string id)
                Status(RecordCompletedUse(store,id,"已发送到" + quickSend.LastDestination + "。"));
        }
        catch (Exception ex) { Status(ex.Message); }
        finally { busy=false; }
    }
}
