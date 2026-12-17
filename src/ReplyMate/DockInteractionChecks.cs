using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ShapePath = System.Windows.Shapes.Path;

namespace ReplyMate;

public partial class MainWindow
{
    // Creates no HWND and has no live click observation or clipboard path.
    internal MainWindow(LibraryStore library,TargetWindow synthetic,IListDraftGuard guard)
        : this(library,portableWechatText:true)
    {
        target=synthetic;
        listDraft=guard;
    }
    internal MainWindow(LibraryStore library,TargetWindow synthetic,IListDraftGuard guard,QuickSendGesture composeFixture)
        : this(library,synthetic,guard) => quickSend=composeFixture;
    internal MainWindow(LibraryStore library,TargetWindow synthetic,IListDraftGuard guard,IOrdinaryWeChatArrow nativeFixture)
        : this(library,synthetic,guard) =>
        ordinaryArrow=new(()=>WeChatArrowTrial.Configured(store.Data.Settings.WeChatArrowShortcut),
            ()=>target,()=>store.Data,()=>100,()=>nativeFixture);
}

internal static class DockInteractionChecks
{
    static readonly TargetWindow Personal = new((IntPtr)12,32,"Weixin","微信","微信");

    internal static void ReopenedWeChatFrame()
    {
        var lifecycle=new WeChatFrameCycle();
        var replacement=Personal with {Handle=17};
        Check(lifecycle.Observe(Personal,true)==WeChatFrameTransition.Unchanged &&
            lifecycle.Observe(Personal,false)==WeChatFrameTransition.Suspended &&
            lifecycle.Observe(Personal,false)==WeChatFrameTransition.Unchanged &&
            lifecycle.Observe(Personal,true)==WeChatFrameTransition.Reopened &&
            lifecycle.Observe(Personal,true)==WeChatFrameTransition.Unchanged,
            "同 HWND 最小化/隐藏后重开须只撤销旧绑定一次，并要求新的手势。");
        lifecycle.Observe(Personal,false);
        Check(lifecycle.Observe(replacement,true)==WeChatFrameTransition.Unchanged &&
            lifecycle.Observe(Personal,true)==WeChatFrameTransition.Unchanged,
            "新 HWND 走正常重绑定，不携带同进程旧窗口的恢复状态。");
        Check(!DesktopLink.EligibleWeChatMainFrame(false,false) && !DesktopLink.EligibleWeChatMainFrame(true,true) &&
            DesktopLink.EligibleWeChatMainFrame(true,false) &&
            DesktopLink.KeepWeChatMain(Personal,replacement.Handle,(uint)replacement.ProcessId,true) &&
            !DesktopLink.KeepWeChatMain(Personal,replacement.Handle,(uint)replacement.ProcessId,false),
            "前台候选仅可顶替不可见旧窗；旧主框仍可用时不要吸附到图片预览。");
    }
    static readonly TargetWindow Enterprise = new((IntPtr)13,33,"WXWork","企业微信","企业微信");
    static readonly TargetWindow Ding = new((IntPtr)14,34,"DingTalk","钉钉","钉钉");

    static IEnumerable<T> Walk<T>(DependencyObject root)
    {
        for (int i=0; i<VisualTreeHelper.GetChildrenCount(root); i++) {
            var child=VisualTreeHelper.GetChild(root,i);
            if (child is T result) yield return result;
            foreach (var nested in Walk<T>(child)) yield return nested;
        }
    }
    static void Check(bool ok,string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }
    static void Render(FrameworkElement view,string path,int width=390,int height=710)
    {
        view.Measure(new Size(width,height));
        view.Arrange(new Rect(0,0,width,height));
        view.UpdateLayout();
        var image=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);
        image.Render(view);
        var png=new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(image));
        using var output=File.Create(path); png.Save(output);
    }
    static void Click(ButtonBase control) => control.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
    static bool Pointer(FrameworkContentElement? text,UIElement surface,RoutedEvent evt,int count=1)
    {
        var args=new MouseButtonEventArgs(Mouse.PrimaryDevice,100,MouseButton.Left) { RoutedEvent=evt };
        if (count!=1) typeof(MouseButtonEventArgs).GetProperty("ClickCount")!.SetValue(args,count);
        if (text!=null) text.RaiseEvent(args); else surface.RaiseEvent(args);
        return args.Handled;
    }
    internal static void WeChatFrames()
    {
        // Profile measured on a 4.x main frame. No contact titles, chat text,
        // live HWNDs or targets are needed for these tests.
        const string qt="Qt51514QWindowIcon";
        const uint frame=0x96C70000, ex=0x00000100;
        static bool Main(string title,string cls=qt,uint style=frame,uint extended=ex,bool owned=false) =>
            DesktopLink.WeChatMainFrame(cls,title,style,extended,owned);
        Check(Main("微信") && Main("Weixin") && Main("WeChat (99+)","Qt670QWindowIcon") &&
            Main("微信（2）",style:frame|0x20000000) && Main("WeChat","WeChatMainWndForPC"),
            "支持语言、Qt 版本或最小化状态变化的主窗。");
        foreach (string title in new[]{"","图片查看器","图片和视频","Image Viewer","微信图片预览",
            "WeChat - Preview","微信(图片)","微信 (3).jpg","微信 (","WeChat(+)","聊天窗口"})
            Check(!Main(title),"不能将同类名和尺寸的图片、独立会话或未知窗口当作微信主窗。");
        Check(!Main("微信","ImagePreviewWnd") && !Main("WeChat","Qt51514QWindowToolSaveBits") &&
            !Main("Weixin","QtPreviewQWindowIcon") && !Main("微信",style:frame&~0x40000u) &&
            !Main("微信",extended:ex|0x80) && !Main("微信",extended:ex|0x08000000) &&
            !Main("微信",owned:true),"仅凭应用标题不应接受看图、工具、禁用激活或附属窗口。");
    }
    internal static void StickyWeChatMain()
    {
        var viewer=Personal with { Handle=(IntPtr)99 };
        static bool Keep(TargetWindow? bound,TargetWindow next,bool live=true) =>
            DesktopLink.KeepWeChatMain(bound,next.Handle,(uint)next.ProcessId,live);
        Check(Keep(Personal,viewer) && !Keep(Personal,Personal),
            "同进程的第二扇同标题窗口不能抢占已吸附主窗，切回原主窗应恢复跟随。");
        Check(!Keep(Personal,viewer,false) && !Keep(null,viewer) && !Keep(Personal,Enterprise)
            && !Keep(Personal,Ding) && !Keep(Personal,viewer with { ProcessId=60 })
            && !Keep(Enterprise,Enterprise with { Handle=(IntPtr)98 }),
            "原主窗关闭或切到别的软件／进程时不应锁死。");
    }

    internal static void Follow()
    {
        var old=JsonSerializer.Deserialize<Preferences>("{\"AutoAttach\":true,\"DirectSend\":true}")!;
        bool multi=!AppEdition.WeChatOnly;
        Check(DockOptions.Enabled(old,Personal) && DockOptions.Enabled(old,Enterprise)==multi && DockOptions.Enabled(old,Ding)==multi
            && !old.SendToWeChatSelf,"旧设置不能自行赋予外发许可。");
        Check(WeChatDraftQa.Supported(Personal) && WeChatDraftQa.Supported(Enterprise)==multi &&
            !WeChatDraftQa.Supported(Ding),"专用版不应接受其他软件作为填入目标。");
        Check(!DockOptions.Enabled(old,Personal with { ProcessName="Other" }),"不应接受同名窗口。");
        Check(!DockOptions.ShouldFollow(false,false,false,false,old) && DockOptions.ShouldFollow(false,true,false,false,old) &&
            !DockOptions.ShouldFollow(true,false,true,false,old) && !DockOptions.ShouldFollow(true,false,false,true,old),
            "主动隐藏、对话框或最小化不应拉起助手。");
        Check(DesktopLink.DockFlags(false,true,true,false,false)==0x213 &&
            DesktopLink.DockFlags(false,false,true,false,false)==null &&
            DesktopLink.DockFlags(false,true,true,true,false)==null &&
            DesktopLink.DockFlags(false,true,true,false,true)==null &&
            DesktopLink.DockFlags(true,false,true,false,false)==0x214 &&
            DesktopLink.DockFlags(true,true,true,false,false)==0x210,
            "仅目标聊天在前台时应无激活恢复层级，不能修改置顶。");
        for(int mask=0; mask<16; mask++)
        {
            bool Bit(int n) => (mask & n)!=0;
            old.AutoAttach=Bit(1); old.AttachWeChat=Bit(2); old.AttachWeCom=Bit(4); old.AttachDingTalk=Bit(8);
            Check(DockOptions.Enabled(old,Personal)==(Bit(1)&&Bit(2)) &&
                DockOptions.Enabled(old,Enterprise)==(multi&&Bit(1)&&Bit(4)) &&
                DockOptions.Enabled(old,Ding)==(multi&&Bit(1)&&Bit(8)),"吸附开关交叉影响。");
        }
    }

    internal static void Controls(string root)
    {
        var store=new LibraryStore(Path.Combine(root,"qa15-dock"));
        var old=Application.Current.ShutdownMode;
        Application.Current.ShutdownMode=ShutdownMode.OnExplicitShutdown;
        var window=new MainWindow(store);
        var settings=new SettingsDialog(store,initialPage:"吸附设置");
        try
        {
            var toolbar=window.AttachToggleButton;
            Render(window.RootLayout,Path.Combine(root,"dock-off.png"));
            var off=((ShapePath)toolbar.Content).Data.ToString();
            Click(toolbar);
            Render(window.RootLayout,Path.Combine(root,"dock-on.png"));
            Check(store.Data.Settings.AutoAttach && Equals(toolbar.ToolTip,"关闭吸附") &&
                ((ShapePath)toolbar.Content).Data.ToString()!=off && window.TargetBar.Visibility==Visibility.Collapsed &&
                window.FindName("TargetLabel")==null && new LibraryStore(store.Root).Data.Settings.AutoAttach,
                "工具栏未切换、图形未变化或仍显示吸附状态。");
            var body=(FrameworkElement)settings.Content;
            Render(body,Path.Combine(root,"dock-settings.png"),520,440);
            var opts=Walk<CheckBox>(body).Where(c=>c.Content is string).ToDictionary(c=>(string)c.Content);
            var master=opts["自动跟随聊天软件"];
            master.IsChecked=true;
            if (AppEdition.WeChatOnly)
            {
                Check(!opts.ContainsKey("企业微信") && !opts.ContainsKey("钉钉"),"专用版仍展示其他软件选项。");
                store.Change(d=>DockOptions.Save(d.Settings,master,opts["微信"],new CheckBox{ IsChecked=true },new CheckBox{ IsChecked=true }));
            }
            else
            {
                opts["企业微信"].IsChecked=false;
                store.Change(d=>DockOptions.Save(d.Settings,master,opts["微信"],opts["企业微信"],opts["钉钉"]));
            }
            var saved=new LibraryStore(store.Root).Data.Settings;
            Check(DockOptions.Enabled(saved,Personal) && !DockOptions.Enabled(saved,Enterprise) &&
                DockOptions.Enabled(saved,Ding)==!AppEdition.WeChatOnly &&
                saved.AttachDingTalk==!AppEdition.WeChatOnly,"软件选择未持久化。");
            Click(toolbar);
            Check(!store.Data.Settings.AutoAttach && !store.Data.Settings.AttachWeCom &&
                Equals(toolbar.ToolTip,"开启吸附") && ((ShapePath)toolbar.Content).Data.ToString()==off,
                "关闭吸附时应保留软件选择。");
        }
        finally { settings.Close(); window.Close(); Application.Current.ShutdownMode=old; }
    }

    sealed class Draft : IListDraftGuard
    {
        public bool Focus=true;
        public readonly List<string> Received=new();
        public bool ProtectMouseActivation() => Focus;
        public bool QaListGestureAllowed() => Focus;
        public string? GestureBlock => "请点击消息输入框";
        public string? ClipboardBlock => null;
        public string AppLabel => "合成草稿";
        public bool UsedDirectInput => false;
        public Task<bool> TryFill(string text,bool fromListGesture)
        {
            Check(Focus && fromListGesture,"未验证光标或不是真实列表入口。");
            Received.Add(text); return Task.FromResult(true);
        }
    }

    internal static void Nested(string root)
    {
        var store=new LibraryStore(Path.Combine(root,"qa15-nested"));
        var parent=store.Data.Categories[0];
        var category=new Category { Name="年会相关",ParentId=parent.Id };
        const string phrase="纯合成话术🙂\r\nhttps://example.invalid/";
        var entry=store.SaveEntry(new Entry { Title="年会案例测试", CategoryId=category.Id, Parts=new(){new() { Text=phrase }} },new[]{category},null);
        var draft=new Draft();
        var old=Application.Current.ShutdownMode;
        Application.Current.ShutdownMode=ShutdownMode.OnExplicitShutdown;
        var window=new MainWindow(store,Personal,draft);
        try
        {
            var tab=window.CategoryRail.Children.OfType<ToggleButton>().Single(t=>Equals(t.Tag,parent.Id));
            Click(tab);
            Render(window.RootLayout,Path.Combine(root,"qa15-closed.png"));
            var list=window.EntryList;
            var header=(ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(0);
            Check(!tab.Focusable && header.Content is SpeechGroupHeader { Expanded:false },
                "不是折叠状态的二级分类。");
            Check(Pointer(null,header,Mouse.PreviewMouseDownEvent),"标题按下会抢走微信焦点。");
            Pointer(null,header,Mouse.PreviewMouseUpEvent);
            Render(window.RootLayout,Path.Combine(root,"qa15-expanded.png"));
            var row=(ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(1);
            Check(row.Content is Entry { IsNestedInList:true } current && current.Id==entry.Id,"二级分类未展开。");
            var run=Walk<TextBlock>(row).SelectMany(t=>t.Inlines.OfType<Run>()).First(r=>r.Text==entry.Title);
            Check(ReferenceEquals(MainWindow.RoutedRow(list,run),row),"无法从标题回溯至子话术。");
            list.SelectedIndex=0;
            void Double()
            {
                Check(Pointer(run,row,Mouse.PreviewMouseDownEvent),"首次按下未保留输入框焦点。");
                Pointer(run,row,Mouse.PreviewMouseUpEvent);
                Check(Pointer(run,row,Mouse.PreviewMouseDownEvent,2),"第二次按下未由话术处理。");
                Pointer(run,row,Mouse.PreviewMouseUpEvent,2);
            }
            Double();
            Check(draft.Received.SequenceEqual(new[] { phrase }) && list.SelectedIndex==0,
                "应按实际双击的二级话术单次填入，而不是已选行。");
            draft.Focus=false;
            Double();
            Check(draft.Received.Count==1 && window.NoticeText.Text.Contains("未发送"),"失焦时不应填入。");
        }
        finally { window.Close(); Application.Current.ShutdownMode=old; }
    }

    sealed class Helper : IComposePort
    {
        public ComposeSnapshot? State=new(new("synthetic","current-session","editor"),
            Personal.Handle,Personal.ProcessId,1,true,true,true,string.Empty,0,ComposeEvidence.AuthoritativeEditor);
        public List<string> Sent=new();
        public ComposeSnapshot? Inspect(TargetWindow target) => State;
        public Task<ComposeSnapshot?> PrefillIfCurrent(TargetWindow target,ComposeSnapshot initial,string text,Func<bool> valid)
        {
            return Task.FromResult(valid() && initial==State && initial.Ready(target)
                ? State=initial with { Revision=initial.Revision+1,Draft=initial.Draft+text } : null);
        }
        public Task<ComposeReceipt> SubmitIfCurrent(TargetWindow target,ComposeSnapshot staged,Guid operation,Func<bool> valid)
        {
            bool sent=valid() && staged==State && staged.Ready(target);
            if (sent)
            {
                Sent.Add(staged.Draft!);
                State=staged with { Revision=staged.Revision+1,Draft="" };
            }
            return Task.FromResult(new ComposeReceipt(operation,staged.Identity,sent ? ComposeDispatch.Accepted : ComposeDispatch.NotSent));
        }
    }

    internal static void SelfArrow(string root)
    {
        var store=new LibraryStore(Path.Combine(root,"qa15-self"));
        store.Change(d=>{ d.Settings.AutoAttach=true; d.Settings.DirectSend=true; });
        var helper=new Helper();
        var gesture=new QuickSendGesture(()=>Personal,()=>store.Data,_=>false,()=>200,helper);
        var old=Application.Current.ShutdownMode;
        Application.Current.ShutdownMode=ShutdownMode.OnExplicitShutdown;
        var window=new MainWindow(store,gesture);
        try
        {
            Render(window.RootLayout,Path.Combine(root,"qa15-arrow.png"));
            var list=window.EntryList; list.SelectedIndex=0;
            var row=(ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(1);
            var arrow=Walk<Border>(row).Single(b=>b.Name=="QuickSendArrow");
            var entry=(Entry)row.Content;
            void Down()=>Pointer(null,arrow,Mouse.PreviewMouseDownEvent);
            void Up()=>Pointer(null,arrow,Mouse.PreviewMouseUpEvent);
            store.Data.Settings.SendToWeChatSelf=true; // obsolete test flag must not opt into external delivery
            Down(); Up();
            Check(helper.Sent.Count==0 && window.NoticeText.Text.Contains("未开启"),"本地开关不应授权外发。");
            store.Data.Settings.AllowVerifiedWeChatDirectSend=true;
            var unavailable=new QuickSendGesture(()=>Personal,()=>store.Data,_=>false,()=>200);
            Check(unavailable.Begin(arrow,entry,1)==FileHelperGuard.Unavailable,"无独立身份渠道不应发送。");
            var initial=helper.State!;
            foreach (var unsafePeer in new ComposeSnapshot?[]{ null, initial with { Identity=initial.Identity with { AccountSession="" } },
                initial with { Identity=initial.Identity with { ConversationSession="" } },initial with { Allowed=false },
                initial with { PendingAttachments=null },initial with { PendingAttachments=1 },
                initial with { Draft=null }, initial with { Draft=" " },initial with { Current=false },
                initial with { Focused=false },initial with { Window=(IntPtr)123 },initial with { ProcessId=541 },
                initial with { Identity=initial.Identity with { Editor="" } },
                initial with { Evidence=ComposeEvidence.WindowOnly },initial with { Evidence=ComposeEvidence.Unknown } })
            {
                helper.State=unsafePeer; Down(); Up();
                helper.State=initial; Down(); helper.State=unsafePeer; Up();
                Check(helper.Sent.Count==0,"收件人、草稿或附件不可核验时未阻断。");
            }
            helper.State=initial; Down(); helper.State=initial with { Revision=2 }; Up();
            Check(helper.Sent.Count==0,"外部输入变化后清空仍不应发送。");
            Down(); Up(); Up();
            Check(helper.Sent.SequenceEqual(new[] { entry.PlainText }) && list.SelectedIndex==0 &&
                window.NoticeText.Text.Contains("当前微信会话"),"合成身份验证通过后应仅发送所点行一次。");
        }
        finally { window.Close(); Application.Current.ShutdownMode=old; }
    }

    // Models a cooperating client, not Windows WeChat: complete draft revision,
    // peer binding, guarded stage, and an attributable receipt are in-process.
    sealed class StagedHelper : IComposePort
    {
        public ComposeSnapshot State = new(new("synthetic-account","owner-session","editor"),
            Personal.Handle,Personal.ProcessId,0,true,true,true,"",0,ComposeEvidence.AuthoritativeEditor);
        public Action? AfterStaging, BeforeSubmit;
        public bool LoseReceipt, WrongReceipt;
        public int Stages, Dispatches;
        public string? LastPayload;

        public ComposeSnapshot? Inspect(TargetWindow target) => State;

        public Task<ComposeSnapshot?> PrefillIfCurrent(TargetWindow target,ComposeSnapshot initial,string text,Func<bool> current)
        {
            if (!current() || State!=initial || !State.Ready(target)) return Task.FromResult<ComposeSnapshot?>(null);
            var staged=State=initial with { Revision=initial.Revision+1, Draft=initial.Draft+text };
            Stages++;
            AfterStaging?.Invoke();
            return Task.FromResult<ComposeSnapshot?>(staged);
        }

        public Task<ComposeReceipt> SubmitIfCurrent(TargetWindow target,ComposeSnapshot staged,Guid operation,Func<bool> current)
        {
            BeforeSubmit?.Invoke();
            if (!current() || State!=staged || !State.Ready(target))
                return Task.FromResult(new ComposeReceipt(operation,staged.Identity,ComposeDispatch.NotSent));
            // In this fixture only, validation and posting use the same snapshot.
            Dispatches++;
            LastPayload=State.Draft;
            State=State with { Revision=State.Revision+1, Draft="" };
            if (LoseReceipt) throw new TimeoutException("synthetic receipt lost after exactly one send");
            return Task.FromResult(new ComposeReceipt(WrongReceipt ? Guid.Empty : operation,staged.Identity,ComposeDispatch.Accepted));
        }
    }

    internal static void SelfArrowStages(string root)
    {
        var shutdown=Application.Current.ShutdownMode;
        Application.Current.ShutdownMode=ShutdownMode.OnExplicitShutdown;
        try
        {
            foreach (var variant in new[]{"positive-main","positive-nested","positive-search","draft","attachment-only",
                "switch-before-up","focus-before-up","body-after-stage","draft-roundtrip-after-stage","peer-after-stage",
                "attachment-after-stage","lost-focus-after-stage","old-click-after-new-row","receipt-lost",
                "wrong-receipt","peer-at-submit","outer-window-only","outer-window-after-stage"})
            {
                var store=new LibraryStore(Path.Combine(root,"self-arrow-stage-"+variant));
                var parent=store.Data.Categories.First(c=>c.ParentId==null);
                var category=new Category { Name="合成二级分类",ParentId=parent.Id,GroupId=parent.GroupId };
                bool nested=variant is "positive-nested" or "positive-search";
                var entry=store.SaveEntry(new Entry { Title="两阶段合成话术",CategoryId=nested?category.Id:parent.Id,
                    Parts=new(){new(){ Text="第一段🙂" },new(){ Text="第二段  " }} },
                    nested?new[]{category}:Array.Empty<Category>(),null);
                store.Data.Settings.AllowVerifiedWeChatDirectSend=true;
                store.Data.Settings.AutoAttach=true;
                store.Data.Settings.DoubleClickAction="fill";
                var helper=new StagedHelper();
                // The real shared staging transaction is used for fill-only and may append.
                helper.State=helper.State with { Draft="原草稿\n" };
                Check(ComposeTransactions.Prefill(helper,Personal,helper.State,entry.PlainText,()=>true,emptyOnly:false)
                    .GetAwaiter().GetResult()!=null && helper.Dispatches==0 && helper.State.Draft=="原草稿\n"+entry.PlainText,
                    "草稿阶段不能外发，也不能改文字。");
                helper=new StagedHelper();
                TargetWindow? current=Personal;
                var gesture=new QuickSendGesture(()=>current,()=>store.Data,_=>false,()=>120,helper);
                var nativeDraft=new Draft();
                var window=new MainWindow(store,Personal,nativeDraft,gesture);
                try
                {
                    window.ShowSavedEntry(entry.Id);
                    if (variant=="positive-search") window.SearchBox.Text=entry.Title;
                    window.RootLayout.Measure(new Size(390,710));
                    window.RootLayout.Arrange(new Rect(0,0,390,710));
                    window.RootLayout.UpdateLayout();
                    var list=window.ActiveEntryList;
                    var row=(ListBoxItem)list.ItemContainerGenerator.ContainerFromItem(entry);
                    var arrow=Walk<Border>(row).Single(b=>b.Name=="QuickSendArrow");
                    void Down(Border button)=>Pointer(null,button,Mouse.PreviewMouseDownEvent);
                    void Up(Border button)=>Pointer(null,button,Mouse.PreviewMouseUpEvent);
                    if (variant.StartsWith("positive-",StringComparison.Ordinal))
                    {
                        var fill=Walk<Border>(row).Single(b=>b.Name=="EntryFillZone");
                        Check(Pointer(null,fill,Mouse.PreviewMouseDownEvent),"双击的第一次按下未进入填入路由。");
                        Pointer(null,fill,Mouse.PreviewMouseUpEvent);
                        Check(Pointer(null,fill,Mouse.PreviewMouseDownEvent,2),"双击的第二次按下未进入填入路由。");
                        Pointer(null,fill,Mouse.PreviewMouseUpEvent,2);
                        Check(helper.Stages==1 && helper.Dispatches==0 && helper.State.Draft==entry.PlainText &&
                            nativeDraft.Received.Count==0,"双击应通过同一预填事务，只填入，不发送或重复填入。");
                        // Clear the simulated draft without exercise of any desktop input.
                        helper.State=helper.State with { Revision=helper.State.Revision+1,Draft="" };
                        helper.Stages=0;
                    }
                    if (variant=="draft") helper.State=helper.State with { Draft="纯原稿  " };
                    if (variant=="attachment-only") helper.State=helper.State with { PendingAttachments=1 };
                    if (variant=="outer-window-only") helper.State=helper.State with { Evidence=ComposeEvidence.WindowOnly };
                    helper.AfterStaging = ()=> {
                        helper.State=variant switch {
                            "body-after-stage"=>helper.State with { Draft="另外的草稿",Revision=helper.State.Revision+1 },
                            "draft-roundtrip-after-stage"=>helper.State with { Revision=helper.State.Revision+2 },
                            "peer-after-stage"=>helper.State with { Identity=helper.State.Identity with { ConversationSession="different-session-with-same-label" } },
                            "attachment-after-stage"=>helper.State with { PendingAttachments=1 },
                            "lost-focus-after-stage"=>helper.State with { Current=false, Focused=false },
                            "outer-window-after-stage"=>helper.State with { Evidence=ComposeEvidence.WindowOnly },
                            _=>helper.State
                        };
                    };
                    if (variant=="peer-at-submit") helper.BeforeSubmit=()=>
                        helper.State=helper.State with { Identity=helper.State.Identity with { ConversationSession="different-at-commit" } };
                    helper.LoseReceipt=variant=="receipt-lost";
                    helper.WrongReceipt=variant=="wrong-receipt";
                    var before=helper.State;
                    Down(arrow);
                    Check(helper.Dispatches==0 && helper.Stages==0,"鼠标按下不能提前填入或发送。");
                    if (variant=="switch-before-up")
                        current=Personal with { Handle=(IntPtr)18,Title=Personal.Title };
                    if (variant=="focus-before-up")
                        helper.State=helper.State with { Focused=false, Current=false };
                    if (variant=="old-click-after-new-row")
                    {
                        var other=list.Items.OfType<Entry>().First(x=>x.Id!=entry.Id);
                        var otherRow=(ListBoxItem)list.ItemContainerGenerator.ContainerFromItem(other);
                        Down(Walk<Border>(otherRow).Single(b=>b.Name=="QuickSendArrow"));
                    }
                    Up(arrow);
                    Up(arrow); // No repeat even if the external receipt was lost.
                    bool accepted=variant.StartsWith("positive-",StringComparison.Ordinal);
                    bool posted=accepted || variant is "receipt-lost" or "wrong-receipt";
                    Check(helper.Dispatches==(posted?1:0),$"{variant}: 意外发送或重复发送。");
                    if (posted)
                        Check(helper.LastPayload==entry.PlainText && helper.State.Draft=="" &&
                            (entry.UsedAt!=null)==accepted,$"{variant}: 正文或回执状态错误。");
                    if (variant is "draft" or "attachment-only" or "outer-window-only")
                        Check(helper.State==before && helper.Stages==0,$"{variant}: 原草稿被改动。");
                    if (variant is "switch-before-up" or "focus-before-up" or "old-click-after-new-row")
                        Check(helper.Stages==0 && entry.UsedAt==null,$"{variant}: 已过期的操作填入了草稿。");
                    if (variant=="body-after-stage")
                        Check(helper.State.Draft=="另外的草稿" && entry.UsedAt==null,"用户编辑的草稿被回写。");
                    if (variant is "receipt-lost" or "wrong-receipt")
                        Check(window.NoticeText.Text==FileHelperGuard.Uncertain,"已送出但没有回执时不能显示成功。");
                }
                finally { window.Close(); }
            }
        }
        finally { Application.Current.ShutdownMode=shutdown; }
    }

    sealed class OrdinaryArrowFixture : IOrdinaryWeChatArrow
    {
        public bool RefusePrefill, LoseFocus, NoCue, ThrowDuringSubmit;
        public int Staged, Submissions;
        public Action? DuringPrefill;
        public string Draft="已有文字；";
        public bool HasExistingAttachment=true;
        public WeChatSendShortcut? Requested;
        public Func<WeChatArrowPayload,Func<bool>,Action,Task<WeChatArrowOutcome>>? Arm(TargetWindow target,WeChatSendShortcut shortcut)
        {
            if (target!=Personal) return null;
            return (payload,current,beginWork) =>
            {
                if (!current() || payload.Text is not {} text) return Task.FromResult(WeChatArrowOutcome.NoPrefill);
                beginWork();
                WeChatArrowTrial.Pending? pending=null;
                pending=new(current,()=>{
                    Submissions++;
                    Requested=shortcut;
                    Check(pending!.Finish(true,()=>true)==WeChatArrowOutcome.NoPrefill,
                        "发送过程中重入不得成为新的提交。");
                    if (ThrowDuringSubmit) throw new InvalidOperationException("提交结果不确定");
                    return WeChatArrowOutcome.Requested;
                });
                if (!RefusePrefill)
                {
                    Draft+=text;
                    Staged++;
                    DuringPrefill?.Invoke();
                    pending.PrefillAccepted();
                }
                return Task.FromResult(pending.Finish(!RefusePrefill,()=>!LoseFocus && !NoCue));
            };
        }
    }

    internal static void OrdinaryArrow(string root)
    {
#if WECHAT_ARROW_QA
        var tracePackage=Directory.CreateDirectory(Path.Combine(root,"qa23-arrow-synthetic-trace"));
        var traceApp=tracePackage.CreateSubdirectory("app");
        var traceData=tracePackage.CreateSubdirectory("PreviewData");
        var flags=new[]{"--wechat-arrow-trace"};
        File.WriteAllText(Path.Combine(traceApp.FullName,".quick-helper-portable-preview"),"");
        File.WriteAllText(Path.Combine(traceData.FullName,".wechat-arrow-trial"),"");
        var marker=Path.Combine(traceData.FullName,".wechat-arrow-trace");
        Check(!WeChatArrowTrace.EligibleDirectory(traceApp,traceData,flags),"缺少跟踪标记时不得记录。");
        File.WriteAllText(marker,"");
        Check(WeChatArrowTrace.EligibleDirectory(traceApp,traceData,flags) &&
            !WeChatArrowTrace.EligibleDirectory(traceApp,traceData,Array.Empty<string>()) &&
            !WeChatArrowTrace.EligibleDirectory(traceApp,traceData,flags.Concat(flags).ToArray()) &&
            !WeChatArrowTrace.EligibleDirectory(traceApp,tracePackage,flags),"跟踪必须限定在独立验收数据目录和单一显式旗标。");
        File.WriteAllText(marker,"occupied");
        Check(!WeChatArrowTrace.EligibleDirectory(traceApp,traceData,flags),"非空标识文件不能开启跟踪。");
#endif
        var oldSettings=JsonSerializer.Deserialize<Preferences>("{}")!;
        Check(WeChatArrowTrial.Configured(oldSettings.WeChatArrowShortcut)==null &&
            WeChatArrowTrial.Configured("made-up")==null &&
            DraftClipboardConsent.ValueName(root,true)!=DraftClipboardConsent.ValueName(root,true,explicitArrow:true),
            "旧资料不能自行打开左箭头，也不能复用双击的剪贴板弃用许可。");
        var configStore=new LibraryStore(Path.Combine(root,"wechat-arrow-settings"));
        configStore.Change(data=>data.Settings.WeChatArrowShortcut="ctrl-enter");
        Check(new LibraryStore(configStore.Root).Data.Settings.WeChatArrowShortcut=="ctrl-enter",
            "正常资料库的发送快捷键必须持久保存。");
        configStore.Change(data=>data.Settings.WeChatArrowShortcut="unknown");
        Check(new LibraryStore(configStore.Root).Data.Settings.WeChatArrowShortcut=="off",
            "未知且不可映射的设置必须关掉直发。");
        var args=new[]{"--wechat-arrow-qa","--wechat-send-shortcut","enter"};
        Check(WeChatArrowTrial.Read(true,true,args,()=>true)==WeChatSendShortcut.Enter &&
            WeChatArrowTrial.Read(true,true,new[]{"--wechat-arrow-qa","--wechat-send-shortcut","ctrl-enter"},()=>true)==WeChatSendShortcut.CtrlEnter &&
            WeChatArrowTrial.Read(false,true,args,()=>true)==null &&
            WeChatArrowTrial.Read(true,false,args,()=>true)==null &&
            WeChatArrowTrial.Read(true,true,args,()=>false)==null &&
            WeChatArrowTrial.Read(true,true,args.Append("--wechat-send-shortcut").ToArray(),()=>true)==null &&
            WeChatArrowTrial.Read(true,true,new[]{"--wechat-arrow-qa","--wechat-send-shortcut","default"},()=>true)==null,
            "箭头要有隔离验收和用户核对的确切快捷键，不能猜测默认。");
        var shutdown=Application.Current.ShutdownMode;
        Application.Current.ShutdownMode=ShutdownMode.OnExplicitShutdown;
        try
        {
            foreach (var shortcut in new[]{WeChatSendShortcut.Enter,WeChatSendShortcut.CtrlEnter})
            foreach (var variant in new[]{"success","blocked","no-cue","focus","changed-row","swapped-row","unknown","settings-off","settings-change","leave-down","leave-up"})
            {
                var fixture=new OrdinaryArrowFixture { RefusePrefill=variant=="blocked",LoseFocus=variant=="focus",
                    NoCue=variant=="no-cue",ThrowDuringSubmit=variant=="unknown" };
                var store=new LibraryStore(Path.Combine(root,$"ordinary-arrow-{shortcut}-{variant}"));
                store.Data.Settings.AutoAttach=true;
                store.Data.Settings.DoubleClickAction="fill";
                var draftOnly=new Draft();
                store.Data.Settings.WeChatArrowShortcut=variant=="settings-off" ? "off" :
                    shortcut==WeChatSendShortcut.Enter ? "enter" : "ctrl-enter";
                var window=new MainWindow(store,Personal,draftOnly,fixture);
                try
                {
                    window.RootLayout.Measure(new Size(390,710));
                    window.RootLayout.Arrange(new Rect(0,0,390,710));
                    window.RootLayout.UpdateLayout();
                    var list=window.ActiveEntryList;
                    var row=(ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(1);
                    var entry=(Entry)row.Content;
                    var phrase=entry.PlainText;
                    Border Hit(ListBoxItem item,string name)=>Walk<Border>(item).Single(b=>b.Name==name);
                    void Down(Border border,int count=1)=>Pointer(null,border,Mouse.PreviewMouseDownEvent,count);
                    void Up(Border border,int count=1)=>Pointer(null,border,Mouse.PreviewMouseUpEvent,count);
                    var fill=Hit(row,"EntryFillZone"); var arrow=Hit(row,"QuickSendArrow");
                    Down(fill); Up(fill); Down(fill,2); Up(fill,2);
                    Check(draftOnly.Received.SequenceEqual(new[]{phrase}) && fixture.Staged==0 && fixture.Submissions==0,
                        "双击仍只填草稿，不能进入直发。");
                    Down(arrow);
                    Check(fixture.Staged==0 && fixture.Submissions==0,"按下不可直接动作。");
                    void Leave()=>arrow.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice,1) { RoutedEvent=Mouse.MouseLeaveEvent });
                    if (variant=="leave-down") Leave();
                    if (variant=="leave-up") fixture.DuringPrefill=Leave;
                    if (variant=="changed-row") entry.Parts[0].Text="在抬起前编辑了这条话术";
                    if (variant=="settings-change") store.Data.Settings.WeChatArrowShortcut=
                        shortcut==WeChatSendShortcut.Enter ? "ctrl-enter" : "enter";
                    if (variant=="swapped-row") Down(Hit((ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(0),"QuickSendArrow"));
                    Up(arrow); Up(arrow);
                    if (variant=="settings-off") Check(window.NoticeText.Text.Contains("常用设置"),
                        "未设置时应提示具体位置，不能静默尝试快捷键。");
                    bool staged=variant is "success" or "no-cue" or "focus" or "unknown" or "leave-up";
                    bool attempted=variant is "success" or "unknown" or "leave-up";
                    Check(fixture.Staged==(staged?1:0) && fixture.Submissions==(attempted?1:0) &&
                        fixture.Requested==(attempted ? shortcut : null) && fixture.HasExistingAttachment &&
                        fixture.Draft=="已有文字；"+(staged?phrase:""),
                        $"{variant}: 旧草稿、附件、快捷键或一次操作的顺序不正确。");
                    Check(!attempted || window.NoticeText.Text.Contains(variant=="unknown" ? "未能确认" : "已请求"),
                        "只验证了系统动作时不能报已发送。");
                }
                finally { window.Close(); }
            }
        }
        finally { Application.Current.ShutdownMode=shutdown; }
    }
}
