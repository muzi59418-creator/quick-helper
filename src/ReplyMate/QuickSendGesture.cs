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
    Func<TestChatWindow,bool> focused, Func<long> clock, IFileHelperEndpoint? helper=null)
{
    sealed record Press(object Arrow, Entry Row, string Id, string Text, TargetWindow Target,
        TestChatWindow Chat, long Revision, long Time);
    sealed record SelfPress(object Arrow, Entry Row,string Id,string Text,TargetWindow Target,
        FileHelperProof Proof,long Time);
    sealed record DraftPress(object Arrow, Entry Row, string Id, string Text, TargetWindow Target,
        IListDraftGuard Guard, long Epoch, long Time);
    Press? pending;
    SelfPress? pendingSelf;
    DraftPress? pendingDraft;
    internal string LastDestination { get; private set; } = "";

    static string? SendableText(Entry row)
    {
        if (row.DeletedAt != null || row.Parts.Any(p => p.Kind != "text")) return null;
        var text = row.PlainText;
        return WeChatQaSamples.CanUsePreviewText(text) ? text : null;
    }

    // Visual hint only. Hover must never arm a press, query a live recipient or alter a draft.
    internal (bool Available, string Hint) ArrowHint(Entry? row)
    {
        var target = binding();
        if (target == null) return (false, "请先吸附微信，再点输入框。左箭头只填入草稿，直发仅限本地测试会话。");
        if (DesktopLink.LocalChat(target) is not { } chat)
            return (false, $"当前版本不支持{target.AppName}直发。\n请核对收件人和输入框内容后手动发送。");
        if (!library().Settings.DirectSend) return (false, "本地直发未开启，可在设置 → 常用设置中开启。");
        if (row == null || SendableText(row) == null) return (false, "本地直发仅支持有效的纯文字话术。");
        if (!focused(chat)) return (false, "请先点击本地测试会话的消息输入框。");
        if (!chat.EmptyComposer) return (false, "测试输入框已有草稿或附件，直发不可用。");
        return (true, "单击发送本条纯文字到本地测试会话。");
    }

    internal void Cancel() { pending = null; pendingSelf = null; pendingDraft = null; }

    // Unlike Begin/Release, a draft can only return the original text for the
    // normal guarded fill route. It never creates a send intent, even on failure.
    internal void BeginDraft(object arrow, Entry row, string text, TargetWindow target, IListDraftGuard guard)
    {
        Cancel();
        pendingDraft = new(arrow,row,row.Id,text,target,guard,guard.GestureEpoch,clock());
    }

    internal bool HasDraft => pendingDraft != null;
    internal string? TakeDraft(object arrow, Entry? row, string? text, TargetWindow? target, IListDraftGuard? guard)
    {
        var press = pendingDraft;
        Cancel();
        if (press == null || !ReferenceEquals(arrow,press.Arrow) || !ReferenceEquals(row,press.Row) ||
            row.Id != press.Id || text != press.Text || clock()-press.Time is <0 or >1200 ||
            !ReferenceEquals(target,press.Target) || !ReferenceEquals(guard,press.Guard) ||
            !guard.QaListGestureAllowed() || guard.GestureEpoch != press.Epoch) return null;
        return press.Text;
    }

    internal string? Begin(object arrow, Entry? row, int clicks)
    {
        Cancel();
        if (clicks != 1) return null;
        var target = binding();
        var chat = target == null ? null : DesktopLink.LocalChat(target);
        var data = library();
        if (target == null) return "请先吸附微信并点击输入框，或选择本地测试会话。未填入、未发送。";
        if (target != null && chat == null)
        {
            if (target.AppName!="微信")
                return $"无法核对{target.AppName}的收件人和完整草稿，未发送。可先点输入框，再双击话术填入。";
            if (helper==null) return FileHelperGuard.Unavailable;
            if (!data.Settings.SendToWeChatSelf)
                return "文件传输助手直发未开启。可先点输入框，再双击话术填入。";
            if (!DockOptions.Enabled(data.Settings,target) || row==null || !data.Entries.Contains(row) ||
                SendableText(row) is not string payload) return "只可发送已核对的纯文字话术，未发送。";
            var stamp=clock();
            try
            {
                if (helper.Inspect(target) is not FileHelperProof proof || !proof.Valid(target))
                    return FileHelperGuard.Unavailable;
                pendingSelf=new SelfPress(arrow,row,row.Id,payload,target,proof,stamp);
                return null;
            }
            catch { return FileHelperGuard.Unavailable; }
        }
        if (!data.Settings.DirectSend) return "请先到设置 → 常用设置开启直接发送（仅限本地测试会话）。";
        if (row == null || !data.Entries.Contains(row) || row.DeletedAt != null) return "话术已变化，未发送。";
        if (SendableText(row) is not string text)
            return "左箭头只发送纯文字。图文和附件请分段核对，未发送。";
        if (target == null || chat == null)
            return "请先选择本地测试会话，未发送。";
        if (!focused(chat)) return "请先点击本地测试会话的消息输入框，未发送。";
        if (!chat.EmptyComposer) return "输入框已有草稿或附件，未改动、未发送。";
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
                library().Settings.SendToWeChatSelf && DockOptions.Enabled(library().Settings,self.Target) &&
                library().Entries.Contains(self.Row) && self.Id==self.Row.Id && SendableText(self.Row)==self.Text;
            bool verified;
            try { verified=Valid() && helper.Inspect(self.Target)==self.Proof && Valid(); }
            catch { verified=false; }
            if (!verified) throw new InvalidOperationException(FileHelperGuard.Changed);
            bool sent;
            try { sent=await helper.CommitIfUnchanged(self.Target,self.Proof,self.Text,Valid); }
            catch { throw new InvalidOperationException(FileHelperGuard.Uncertain); }
            if (!sent) throw new InvalidOperationException(FileHelperGuard.Changed);
            LastDestination="微信文件传输助手";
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
        await intent.Chat.SendLocalText(intent.Text,Current,() => focused(intent.Chat));
        LastDestination="本地测试会话";
        return intent.Id;
    }
}

public partial class MainWindow
{
    readonly QuickSendGesture quickSend;
    internal static bool IsQuickSendArrow(object? hit) => hit is Border { Name: "QuickSendArrow" };

    bool PreserveQuickSendFocus()
    {
        var gestureList = ActiveEntryList;
        return gestureList.IsVisible && target != null && DesktopLink.GetForegroundWindow() == target.Handle &&
            DesktopLink.TryCursorPoint(out var point) && IsQuickSendArrow(gestureList.InputHitTest(gestureList.PointFromScreen(point)));
    }

    bool ExternalArrow => target != null && DesktopLink.LocalChat(target) == null;

    // Only static capabilities on hover. In particular, never consume focus
    // evidence here. Use exactly the same pure-text gate as the double click.
    (string? Text, string Hint) DraftArrow(Entry? row)
    {
        if (!portableWechatText || target?.AppName != "微信" || !WeChatDraftQa.Supported(target) || listDraft == null)
            return (null, "当前窗口不支持左箭头填入。请复制内容并手动核对。");
        if (!DockOptions.Enabled(store.Data.Settings,target))
            return (null, "请开启微信吸附并点击微信输入框。");
        if (store.Data.Settings.DoubleClickAction != "fill")
            return (null, "请在常用设置中将双击话术设为“填入聊天框（不发送）”。");
        if (row == null || row.DeletedAt != null || !store.Data.Entries.Contains(row))
            return (null, "当前话术不可用。");
        if (composer != null) return (null, "当前输入框请使用双击填入，并手动核对。");
        if (GuardedRowText(row) is not string text) return (null, "左箭头仅支持纯文字，请分段处理图文和附件。");
        return (text, "先点微信输入框，再单击左箭头填入草稿，不发送。");
    }

    // Leave a separate hit area even when unavailable: no fall-through to the row.
    void RefreshQuickSendArrow(Border arrow)
    {
        var row = arrow.DataContext as Entry;
        bool external = ExternalArrow;
        var draft = external ? DraftArrow(row) : default;
        var (available, hint) = external ? (draft.Text != null, draft.Hint) : quickSend.ArrowHint(row);
        arrow.Cursor = available ? Cursors.Hand : Cursors.No;
        arrow.Opacity = available ? 1 : 0.5;
        arrow.ToolTip = hint;
        AutomationProperties.SetName(arrow, external
            ? (available ? "填入微信草稿，不发送" : "填入不可用")
            : (available ? "直发到本地测试会话" : "直发不可用"));
        AutomationProperties.SetHelpText(arrow, hint);
    }
    void QuickSendArrow_Changed(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is Border { IsVisible: true } arrow) RefreshQuickSendArrow(arrow);
    }
    void QuickSendArrow_Enter(object sender, MouseEventArgs e) => RefreshQuickSendArrow((Border)sender);
    void QuickSendArrow_Leave(object sender, MouseEventArgs e) => quickSend.Cancel();

    bool QuickSendAllowed() => !busy && !modal && !dragInProgress && !showPreview &&
        !dockWidth.IsUserMovingOrSizing && ActiveEntryList.ContextMenu?.IsOpen != true &&
        SearchHistoryOverlay.Visibility != Visibility.Visible;

    void QuickSendArrow_Down(object sender, MouseButtonEventArgs e)
    {
        quickSend.Cancel();
        if (!IsQuickSendArrow(e.OriginalSource)) return;
        e.Handled = true;
        StopHover();
        dragItem = null;
        qaGesture.Reset();
        if (!QuickSendAllowed() || !ReferenceEquals(sender,ActiveEntryList)) return;
        var arrow = (Border)e.OriginalSource;
        RefreshQuickSendArrow(arrow);
        var row = RoutedRow(ActiveEntryList,arrow)?.Content as Entry;
        if (ExternalArrow)
        {
            if (e.ClickCount != 1) return;
            var (text,hint) = DraftArrow(row);
            if (text == null || row == null || target == null || listDraft == null)
            { Status(hint + " 未填入、未发送。"); return; }
            if (!listDraft.QaListGestureAllowed())
            { Status("请先点击微信消息输入框，再单击左箭头。未填入、未发送。"); return; }
            quickSend.BeginDraft(arrow,row,text,target,listDraft);
            return;
        }
        var issue = quickSend.Begin(arrow,row,e.ClickCount);
        if (issue != null) Status(issue);
    }

    async void QuickSendArrow_Up(object sender, MouseButtonEventArgs e)
    {
        if (!IsQuickSendArrow(e.OriginalSource)) { quickSend.Cancel(); return; }
        e.Handled = true;
        dragItem = null;
        if (!QuickSendAllowed() || !ReferenceEquals(sender,ActiveEntryList)) { quickSend.Cancel(); return; }
        var arrow = e.OriginalSource;
        var row = RoutedRow(ActiveEntryList,arrow as DependencyObject)?.Content as Entry;
        if (quickSend.HasDraft || ExternalArrow)
        {
            if (!quickSend.HasDraft) { quickSend.Cancel(); return; }
            if (quickSend.TakeDraft(arrow,row,DraftArrow(row).Text,target,listDraft) is not string text)
            { Status("话术或输入框状态已变化，请重新点击微信输入框。未填入、未发送。"); return; }
            ClearActionNotice();
            await QaFill(text,fromListGesture:true);
            return;
        }
        busy = true;
        try
        {
            if (await quickSend.Release(arrow,row) is string id)
                Status(RecordCompletedUse(store,id,"已发送到" + quickSend.LastDestination + "。"));
        }
        catch (Exception ex) { Status(ex.Message); }
        finally { busy = false; }
    }
}
